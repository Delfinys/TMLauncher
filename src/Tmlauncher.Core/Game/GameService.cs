using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.Installers;
using CmlLib.Core.ModLoaders.FabricMC;
using CmlLib.Core.ProcessBuilder;
using Tmlauncher.Core.Config;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Minecraft;
using Tmlauncher.Core.Models;
using Tmlauncher.Core.Net;

namespace Tmlauncher.Core.Game;

/// <summary>Прогресс установки/запуска для UI.</summary>
public sealed class GameProgress
{
    public double Percent { get; init; }
    public string Stage { get; init; } = "";
    public string Detail { get; init; } = "";
    public bool IsIndeterminate { get; init; }
}

public sealed class LaunchResult
{
    public bool Success { get; init; }
    public Process? Process { get; init; }
    public string? Error { get; init; }
    public string? VersionName { get; init; }
}

/// <summary>
/// Установка и запуск Minecraft: ваниль 26.2, Fabric, Java 25, автоподключение к серверу.
/// </summary>
public sealed class GameService
{
    private readonly ConfigService _config;
    private readonly LauncherLog _log;
    private readonly HttpClient _http = HttpClients.Create(TimeSpan.FromMinutes(5));
    private readonly SemaphoreSlim _installLock = new(1, 1);
    private Process? _gameProcess;

    public GameService(ConfigService config, LauncherLog log)
    {
        _config = config;
        _log = log;
    }

    public event EventHandler<GameProgress>? ProgressChanged;
    public event EventHandler<string>? GameOutput;

    /// <summary>Имя переменной окружения, через которую пароль AuthMe попадает в мод.</summary>
    public const string AuthMePasswordEnvironment = "TIHOMIRYE_AUTHME_PASSWORD";

    /// <summary>Имя переменной окружения с путём к одноразовому файлу пароля.</summary>
    public const string AuthMePasswordFileEnvironment = "TIHOMIRYE_AUTHME_PASSWORD_FILE";

    /// <summary>Запущена ли игра (процесс Java ещё жив).</summary>
    public bool IsGameRunning
    {
        get
        {
            try
            {
                return _gameProcess is { HasExited: false };
            }
            catch
            {
                return false;
            }
        }
    }

    public string GameDirectory => _config.ResolveGameDirectory();

    public MinecraftPath CreateMinecraftPath()
    {
        var path = new MinecraftPath(GameDirectory);
        Directory.CreateDirectory(path.BasePath);
        return path;
    }

    public MinecraftLauncher CreateLauncher()
    {
        var launcher = new MinecraftLauncher(MinecraftLauncherParameters.CreateDefault(CreateMinecraftPath(), _http));
        return launcher;
    }

    /// <summary>Имя версии для запуска: ваниль или fabric-loader-X-Y.</summary>
    public string ResolveVersionName()
    {
        var game = _config.Config.Game;
        if (game.Loader == "fabric")
        {
            var loader = string.IsNullOrWhiteSpace(game.LoaderVersion) ? "0.20.1" : game.LoaderVersion;
            return FabricInstaller.GetVersionName(game.Version, loader);
        }
        return game.Version;
    }

    /// <summary>Полная установка: ваниль → Fabric-профиль → файлы/ассеты/Java.</summary>
    public async Task<LaunchResult> InstallAsync(IProgress<GameProgress>? progress = null, CancellationToken ct = default)
    {
        await _installLock.WaitAsync(ct);
        try
        {
            var cfg = _config.Config;
            var path = CreateMinecraftPath();
            var launcher = new MinecraftLauncher(MinecraftLauncherParameters.CreateDefault(path, _http));

            launcher.FileProgressChanged += (_, e) =>
            {
                var percent = e.TotalTasks > 0 ? (double)e.ProgressedTasks / e.TotalTasks * 100 : 0;
                Report(progress, new GameProgress
                {
                    Percent = percent,
                    Stage = "Загрузка файлов игры",
                    Detail = e.Name ?? ""
                });
            };
            launcher.ByteProgressChanged += (_, e) =>
            {
                if (e.TotalBytes <= 0) return;
                var percent = (double)e.ProgressedBytes / e.TotalBytes * 100;
                Report(progress, new GameProgress
                {
                    Percent = percent,
                    Stage = "Загрузка",
                    Detail = $"{e.ProgressedBytes / 1024 / 1024} / {e.TotalBytes / 1024 / 1024} МБ"
                });
            };

            Report(progress, new GameProgress { Stage = "Проверка версии", Detail = cfg.Game.Version, IsIndeterminate = true });
            _log.Info($"Установка {cfg.Game.Version} ({cfg.Game.Loader}) в {path.BasePath}");

            if (cfg.Game.Loader == "fabric")
            {
                Report(progress, new GameProgress { Stage = "Установка Fabric", Detail = cfg.Game.LoaderVersion, IsIndeterminate = true });
                var installer = new FabricInstaller(_http);
                var loaderVersion = string.IsNullOrWhiteSpace(cfg.Game.LoaderVersion)
                    ? (await installer.GetFirstLoader(cfg.Game.Version))?.Version
                    : cfg.Game.LoaderVersion;

                if (string.IsNullOrEmpty(loaderVersion))
                    throw new InvalidOperationException($"Fabric не поддерживает {cfg.Game.Version}.");

                var fabricName = await installer.Install(cfg.Game.Version, loaderVersion, path);
                _log.Info($"Fabric-профиль установлен: {fabricName}");
            }

            var versionName = ResolveVersionName();
            Report(progress, new GameProgress { Stage = "Проверка файлов", Detail = versionName, IsIndeterminate = true });
            await launcher.InstallAsync(versionName, cancellationToken: ct);

            ApplyClientOptions();
            ServerList.EnsureServer(GameDirectory, cfg.Brand.Name, cfg.Server.DisplayAddress, _log);
            Report(progress, new GameProgress { Percent = 100, Stage = "Готово", Detail = versionName });
            _log.Info($"Установка завершена: {versionName}");
            return new LaunchResult { Success = true, VersionName = versionName };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Error("Установка не удалась", ex);
            return new LaunchResult { Success = false, Error = DescribeNetworkError(ex) };
        }
        finally
        {
            _installLock.Release();
        }
    }

    /// <summary>Запуск игры с текущей сессией.</summary>
    public async Task<LaunchResult> LaunchAsync(MSession session, IProgress<GameProgress>? progress = null, CancellationToken ct = default, string? serverPassword = null)
    {
        try
        {
            var cfg = _config.Config;
            var path = CreateMinecraftPath();
            var launcher = new MinecraftLauncher(MinecraftLauncherParameters.CreateDefault(path, _http));
            var versionName = ResolveVersionName();

            ApplyClientOptions();
            ServerList.EnsureServer(GameDirectory, cfg.Brand.Name, cfg.Server.DisplayAddress, _log);

            Report(progress, new GameProgress { Stage = "Подготовка запуска", Detail = versionName, IsIndeterminate = true });

            var option = new MLaunchOption
            {
                Session = session,
                MaximumRamMb = _config.User.RamMb ?? cfg.Game.RamMb,
                MinimumRamMb = cfg.Game.MinRamMb,
                ScreenWidth = cfg.Game.Width,
                ScreenHeight = cfg.Game.Height,
                FullScreen = cfg.Game.FullScreen,
                GameLauncherName = cfg.Brand.Name,
                GameLauncherVersion = string.IsNullOrWhiteSpace(cfg.Brand.Version) ? "1.0" : cfg.Brand.Version,
                VersionType = "release"
            };

            if (cfg.Game.JvmArgs.Count > 0)
                option.ExtraJvmArguments = cfg.Game.JvmArgs.Select(a => new MArgument(a)).ToArray();

            if (cfg.Server.AutoConnect)
            {
                option.ServerIp = cfg.Server.ConnectHost;
                option.ServerPort = cfg.Server.Port;
                _log.Info($"Автоподключение: {cfg.Server.ConnectHost}:{cfg.Server.Port}");
            }

            var javaPath = _config.User.JavaPath ?? cfg.Game.JavaPath;
            if (!string.IsNullOrWhiteSpace(javaPath) && !string.Equals(javaPath, "auto", StringComparison.OrdinalIgnoreCase))
                option.JavaPath = javaPath;

            Report(progress, new GameProgress { Stage = "Сборка аргументов", IsIndeterminate = true });
            var process = await launcher.InstallAndBuildProcessAsync(versionName, option, cancellationToken: ct);

            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.RedirectStandardError = true;
            process.EnableRaisingEvents = true;
            process.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data))
                {
                    GameOutput?.Invoke(this, e.Data);
                    _log.Info($"[game] {e.Data}");
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data))
                {
                    GameOutput?.Invoke(this, e.Data);
                    _log.Warn($"[game] {e.Data}");
                }
            };

            if (cfg.Server.AuthMe.Enabled && !string.IsNullOrWhiteSpace(serverPassword))
            {
                var passwordFile = WriteOwnerOnlyPasswordFile(serverPassword);
                process.StartInfo.Environment[AuthMePasswordFileEnvironment] = passwordFile;
                // Старую переменную больше не используем: пароль не должен быть виден
                // в окружении всех дочерних процессов игры.
                process.StartInfo.Environment.Remove(AuthMePasswordEnvironment);
                _log.Info("AuthMe: пароль передан моду автовхода.");
            }

            if (!process.Start())
                throw new InvalidOperationException("Не удалось запустить процесс Java.");

            _gameProcess = process;

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _log.Info($"Игра запущена: {versionName}, PID {process.Id}, Java: {option.JavaPath ?? "auto"}");

            Report(progress, new GameProgress { Percent = 100, Stage = "Игра запущена", Detail = versionName });
            return new LaunchResult { Success = true, Process = process, VersionName = versionName };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Error("Запуск не удался", ex);
            return new LaunchResult { Success = false, Error = DescribeNetworkError(ex) };
        }
    }

    /// <summary>
    /// Пишет пароль AuthMe в одноразовый файл, доступный только текущему пользователю
    /// (каталог в %LOCALAPPDATA%\Tihomirye\authme, ACL без других пользователей).
    /// Мод удаляет файл сразу после чтения; на случай аварии старые файлы чистятся
    /// перед каждой записью. В окружение и командную строку пароль не попадает.
    /// </summary>
    private string WriteOwnerOnlyPasswordFile(string password)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tihomirye", "authme");
        Directory.CreateDirectory(dir);
        TryDeleteStalePasswordFiles(dir);

        var file = Path.Combine(dir, $"authme-{Guid.NewGuid():N}.txt");
        var bytes = Encoding.UTF8.GetBytes(password);

        if (OperatingSystem.IsWindows())
        {
            try
            {
                var info = new FileInfo(file);
                var security = new FileSecurity();
                var user = WindowsIdentity.GetCurrent().User;
                if (user is not null)
                {
                    security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
                    security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                    info.Create().Close();
                    info.SetAccessControl(security);
                }
            }
            catch (Exception ex)
            {
                _log.Warn($"AuthMe: не удалось ограничить доступ к файлу пароля: {ex.Message}");
            }
        }

        File.WriteAllBytes(file, bytes);
        return file;
    }

    private static void TryDeleteStalePasswordFiles(string dir)
    {
        try
        {
            foreach (var old in Directory.EnumerateFiles(dir, "authme-*.txt"))
            {
                try { File.Delete(old); } catch { /* файл ещё читается модом */ }
            }
        }
        catch
        {
            // не критично
        }
    }

    /// <summary>
    /// Понятное описание сетевой ошибки. В UI не место английским стектрейсам,
    /// а тип исключения часто важнее текста.
    /// </summary>
    private static string DescribeNetworkError(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case HttpRequestException:
                    return "Не удалось соединиться с сервером загрузки. Проверьте интернет и повторите попытку.";
                case TimeoutException:
                case TaskCanceledException:
                    return "Сервер загрузки не ответил вовремя. Попробуйте запустить ещё раз.";
                case System.Security.Authentication.AuthenticationException:
                    return "Не удалось установить защищённое соединение (TLS). Проверьте дату и время в Windows.";
            }
        }

        return ex.Message;
    }

    /// <summary>
    /// Готовим options.txt к первому запуску: без экрана доступности и без
    /// предупреждения о сторонних серверах, иначе quick play не подключается.
    /// </summary>
    private void ApplyClientOptions()
    {
        try
        {
            var file = Path.Combine(GameDirectory, "options.txt");
            var lines = File.Exists(file)
                ? File.ReadAllLines(file).ToList()
                : new List<string>();

            SetOption(lines, "onboardAccessibility", "false");
            SetOption(lines, "skipMultiplayerWarning", "true");

            File.WriteAllLines(file, lines);
        }
        catch (Exception ex)
        {
            _log.Warn($"Не удалось обновить options.txt: {ex.Message}");
        }
    }

    private static void SetOption(List<string> lines, string key, string value)
    {
        var prefix = key + ":";
        var index = lines.FindIndex(l => l.StartsWith(prefix, StringComparison.Ordinal));
        if (index >= 0)
            lines[index] = prefix + value;
        else
            lines.Add(prefix + value);
    }

    /// <summary>Открыть папку игры в проводнике.</summary>
    public void OpenGameFolder()
    {
        Directory.CreateDirectory(GameDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{GameDirectory}\"") { UseShellExecute = true });
    }

    private void Report(IProgress<GameProgress>? progress, GameProgress value)
    {
        progress?.Report(value);
        ProgressChanged?.Invoke(this, value);
    }
}
