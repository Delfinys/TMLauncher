using System.Reflection;
using System.Text;
using System.Text.Json;
using Tmlauncher.Core.Config;
using Tmlauncher.Core.Integrity;
using Tmlauncher.Core.Json;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Models;
using Tmlauncher.Core.Net;

namespace Tmlauncher.Core.Updates;

/// <summary>Результат подготовки обновления к установке.</summary>
public sealed record PreparedUpdate(
    string UpdaterPath,
    string Arguments,
    string Version,
    string CacheDirectory,
    string UpdaterSha256);

/// <summary>
/// Автообновление лаунчера. Пока updates.manifestUrl пуст — режим выключен.
///
/// Схема:
///   1. Манифест (updates.json) и подпись (updates.json.sig) скачиваются по HTTPS
///      только с официального хоста (или localhost — для локальной проверки).
///   2. Подпись проверяется публичным RSA-ключом из launcher.json; неверная или
///      отсутствующая подпись — обновление отклоняется.
///   3. Файлы качаются в кэш %APPDATA%\Tihomirye\updates\{version}\ с проверкой
///      SHA-256, пишутся через .part и атомарно переименовываются.
///   4. Апдейтер (Tmlauncher.Updater.exe) берётся из манифеста (в его списке
///      файлов) либо из кэша; проверяет хеши ещё раз, заменяет файлы с откатом
///      и перезапускает лаунчер. Пользовательский %APPDATA% и launcher.json
///      обновление не трогает.
/// </summary>
public sealed class UpdateService
{
    private const int SupportedManifestFormat = 1;

    private readonly ConfigService _config;
    private readonly PathService _paths;
    private readonly LauncherLog _log;
    private readonly HttpClient _http = HttpClients.Create(TimeSpan.FromMinutes(2));

    public UpdateService(ConfigService config, PathService paths, LauncherLog log)
    {
        _config = config;
        _paths = paths;
        _log = log;
    }

    public static string CurrentVersion
    {
        get
        {
            var assembly = Assembly.GetEntryAssembly() ?? typeof(UpdateService).Assembly;
            return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
                   ?? assembly.GetName().Version?.ToString(3)
                   ?? "1.0.0";
        }
    }

    /// <summary>Имя исполняемого файла лаунчера (для перезапуска после обновления).</summary>
    public static string ExecutableName
    {
        get
        {
            var name = Assembly.GetEntryAssembly()?.GetName().Name;
            return string.IsNullOrWhiteSpace(name) ? "Tmlauncher" : name;
        }
    }

    public bool IsEnabled => !string.IsNullOrWhiteSpace(_config.Config.Updates.ManifestUrl);

    /// <summary>
    /// Проверка выполняется только из релизной сборки: dev-сборка из bin\Debug
    /// не должна затирать себя релизом с сайта.
    /// </summary>
    public bool CanRunInThisBuild
    {
        get
        {
#if DEBUG
            return false;
#else
            return true;
#endif
        }
    }

    /// <summary>Скачивает и проверяет манифест. Пустой Error — всё в порядке.</summary>
    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        var result = new UpdateCheckResult { CurrentVersion = CurrentVersion };
        if (!IsEnabled)
        {
            result.Error = "Автообновление не настроено (updates.manifestUrl пуст).";
            return result;
        }

        var manifestUrl = _config.Config.Updates.ManifestUrl.Trim();
        if (!Uri.TryCreate(manifestUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            result.Error = "Некорректный адрес манифеста обновлений.";
            _log.Error(result.Error);
            return result;
        }

        if (!IsOfficialHost(uri))
        {
            result.Error = $"Недопустимый хост манифеста обновлений: {uri.Host}";
            _log.Error(result.Error);
            return result;
        }

        var publicKey = _config.Config.Updates.PublicKey;
        if (string.IsNullOrWhiteSpace(publicKey))
        {
            result.Error = "Автообновление отключено: не задан публичный ключ подписи (updates.publicKey).";
            _log.Error(result.Error);
            return result;
        }

        try
        {
            using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            requestCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(3, _config.Config.Updates.RequestTimeoutSeconds)));

            // Сырые байты манифеста: подписываются именно они, без пересборки JSON.
            var manifestBytes = await _http.GetByteArrayAsync(uri, requestCts.Token).ConfigureAwait(false);

            var sigUri = new Uri(uri.AbsoluteUri + UpdateSignature.SignatureFileSuffix);
            var sigText = await _http.GetStringAsync(sigUri, requestCts.Token).ConfigureAwait(false);

            if (!UpdateSignature.Verify(manifestBytes, sigText, publicKey))
            {
                result.Error = "Подпись манифеста неверна — обновление отклонено.";
                _log.Error(result.Error);
                return result;
            }

            var manifest = JsonSerializer.Deserialize<UpdateManifest>(manifestBytes, AppJson.Config);
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Version))
            {
                result.Error = "Пустой манифест обновлений.";
                return result;
            }

            if (manifest.Format > SupportedManifestFormat)
            {
                result.Error = $"Манифест обновлений требует более новую версию лаунчера (format {manifest.Format}).";
                _log.Warn(result.Error);
                return result;
            }

            if (!ValidateFiles(manifest, uri, result))
                return result;

            result.Manifest = manifest;
            result.LatestVersion = manifest.Version;
            result.UpdateAvailable = IsNewer(manifest.Version, CurrentVersion);

            _log.Info(result.UpdateAvailable
                ? $"Доступно обновление {manifest.Version} (сейчас {CurrentVersion})."
                : $"Обновлений нет (сейчас {CurrentVersion}).");
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            result.Error = "Сервер обновлений не ответил вовремя.";
            _log.Warn("Проверка обновлений: таймаут.");
            return result;
        }
        catch (Exception ex)
        {
            _log.Warn($"Проверка обновлений не удалась: {ex.Message}");
            result.Error = ex.Message;
            return result;
        }
    }

    /// <summary>
    /// Скачивает файлы обновления в кэш, проверяет SHA-256 и возвращает
    /// апдейтер с аргументами. null — не удалось (подробности в логе).
    /// </summary>
    public async Task<PreparedUpdate?> PrepareAsync(UpdateManifest manifest, CancellationToken ct = default)
    {
        try
        {
            using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            requestCts.CancelAfter(TimeSpan.FromMinutes(10));
            return await PrepareCoreAsync(manifest, restart: true, requestCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Error("Подготовка обновления не удалась", ex);
            return null;
        }
    }

    private async Task<PreparedUpdate> PrepareCoreAsync(UpdateManifest manifest, bool restart, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(manifest.Version) || manifest.Version.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            manifest.Version is "." or "..")
            throw new InvalidDataException("Некорректная версия в манифесте.");

        if (manifest.Files.Count == 0)
            throw new InvalidDataException("В манифесте нет файлов.");

        var cache = Path.Combine(_paths.UpdateCacheDirectory, manifest.Version);
        Directory.CreateDirectory(cache);

        string? downloadedUpdater = null;
        string updaterHash = "";

        foreach (var file in manifest.Files)
        {
            var destination = await DownloadFileAsync(file, cache, ct).ConfigureAwait(false);
            UpdatePath.TryNormalizeRelative(file.Path, out var relative);

            if (string.Equals(Path.GetFileName(relative), "Tmlauncher.Updater.exe", StringComparison.OrdinalIgnoreCase))
            {
                downloadedUpdater = destination;
                updaterHash = file.Sha256;
            }
        }

        // Манифест для апдейтера: он ещё раз проверит хеши и получит список путей.
        var updaterManifest = new
        {
            version = manifest.Version,
            notes = manifest.Notes,
            channel = manifest.Channel,
            files = manifest.Files
                .Select(f =>
                {
                    UpdatePath.TryNormalizeRelative(f.Path, out var rel);
                    return new { path = rel, sha256 = f.Sha256, size = f.Size };
                })
                .ToList(),
        };
        await File.WriteAllTextAsync(
            Path.Combine(cache, "manifest.json"),
            JsonSerializer.Serialize(updaterManifest, AppJson.Config),
            ct).ConfigureAwait(false);

        var updater = downloadedUpdater ?? FindUpdater();
        if (updater is null)
            throw new FileNotFoundException("Не найден Tmlauncher.Updater.exe в кэше обновлений.");

        if (string.IsNullOrEmpty(updaterHash) && File.Exists(updater))
            updaterHash = await Hashing.Sha256FileAsync(updater, ct).ConfigureAwait(false);

        // Апдейтер может оказаться в сетевой/временной папке, откуда Windows
        // не даёт запускать exe. Если рядом с ним нет runtimeconfig — кладём
        // копию в кэш (вместе с runtimeconfig, без .pdb) и запускаем оттуда.
        if (!File.Exists(Path.ChangeExtension(updater, ".runtimeconfig.json")))
        {
            var cachedUpdater = Path.Combine(_paths.UpdateCacheDirectory, "Tmlauncher.Updater.exe");
            if (!string.Equals(Path.GetFullPath(updater), Path.GetFullPath(cachedUpdater), StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(_paths.UpdateCacheDirectory);
                File.Copy(updater, cachedUpdater, overwrite: true);
                updater = cachedUpdater;
            }
        }

        var args = BuildUpdaterArguments(cache, manifest.Version, restart);
        _log.Info($"Обновление {manifest.Version} подготовлено в {cache}; апдейтер {updater} (SHA-256 {updaterHash}).");
        return new PreparedUpdate(updater, args, manifest.Version, cache, updaterHash);
    }

    /// <summary>Скачать один файл в папку с проверкой размера и SHA-256.</summary>
    private async Task<string> DownloadFileAsync(UpdateFile file, string cacheDir, CancellationToken ct)
    {
        if (!UpdatePath.TryNormalizeRelative(file.Path, out var relative))
            throw new InvalidDataException($"Недопустимый путь в манифесте: {file.Path}");

        if (!Uri.TryCreate(file.Url, UriKind.Absolute, out var fileUri) || fileUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException($"Файл {file.Path} должен скачиваться по HTTPS.");

        var manifestUri = new Uri(_config.Config.Updates.ManifestUrl.Trim());
        if (!IsOfficialHost(fileUri) || !IsSameHost(fileUri, manifestUri))
            throw new InvalidDataException($"Недопустимый хост файла {file.Path}: {fileUri.Host}");

        var destination = Path.Combine(cacheDir, relative.Replace('/', Path.DirectorySeparatorChar));
        if (!UpdatePath.IsWithin(cacheDir, destination))
            throw new InvalidDataException($"Файл выходит за папку кэша: {file.Path}");

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

        // Уже скачан и валиден — не качаем заново.
        if (File.Exists(destination) && await MatchesFileAsync(destination, file, ct).ConfigureAwait(false))
            return destination;

        var part = destination + ".part";
        try
        {
            using var response = await _http
                .GetAsync(fileUri, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var target = File.Create(part))
                await source.CopyToAsync(target, ct).ConfigureAwait(false);

            if (file.Size > 0 && new FileInfo(part).Length != file.Size)
                throw new InvalidDataException($"Размер файла {file.Path} не совпал с манифестом.");

            var hash = await Hashing.Sha256FileAsync(part, ct).ConfigureAwait(false);
            if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"SHA-256 не совпал для {file.Path}.");

            File.Move(part, destination, overwrite: true);
            _log.Info($"Скачан файл обновления: {file.Path}");
            return destination;
        }
        finally
        {
            TryDelete(part);
        }
    }

    private static async Task<bool> MatchesFileAsync(string path, UpdateFile file, CancellationToken ct)
    {
        try
        {
            if (file.Size > 0 && new FileInfo(path).Length != file.Size)
                return false;
            if (string.IsNullOrEmpty(file.Sha256))
                return false;
            var hash = await Hashing.Sha256FileAsync(path, ct).ConfigureAwait(false);
            return string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private string? FindUpdater()
    {
        var candidates = new[]
        {
            Path.Combine(_paths.UpdateCacheDirectory, "Tmlauncher.Updater.exe"),
            Path.Combine(_paths.BaseDirectory, "Tmlauncher.Updater.exe"),
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private string BuildUpdaterArguments(string cacheDir, string version, bool restart)
    {
        var exe = ExecutableName + ".exe";
        var install = _paths.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        return $"\"{install}\" \"{cacheDir}\" \"{version}\" --exe \"{exe}\"{(restart ? " --restart" : "")}";
    }

    /// <summary>Путь к Tmlauncher.exe рядом с лаунчером (для перезапуска).</summary>
    public string LauncherExecutablePath => Path.Combine(_paths.BaseDirectory, ExecutableName + ".exe");

    private static bool ValidateFiles(UpdateManifest manifest, Uri manifestUri, UpdateCheckResult result)
    {
        if (manifest.Files.Count == 0)
        {
            result.Error = "Манифест не содержит файлов.";
            return false;
        }

        foreach (var file in manifest.Files)
        {
            if (!UpdatePath.TryNormalizeRelative(file.Path, out var relative))
            {
                result.Error = $"Недопустимый путь в манифесте: {file.Path}";
                return false;
            }

            if (!Uri.TryCreate(file.Url, UriKind.Absolute, out var fileUri) || fileUri.Scheme != Uri.UriSchemeHttps)
            {
                result.Error = $"Файл {relative} должен скачиваться по HTTPS.";
                return false;
            }

            if (!IsOfficialHost(fileUri) || !IsSameHost(fileUri, manifestUri))
            {
                result.Error = $"Недопустимый хост файла {relative}: {fileUri.Host}";
                return false;
            }

            if (string.IsNullOrWhiteSpace(file.Sha256) || file.Sha256.Length != 64)
            {
                result.Error = $"У файла {relative} нет корректного SHA-256.";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Разрешённые хосты раздачи: официальный сайт проекта и localhost
    /// (для локальной проверки обновления).
    /// </summary>
    public static bool IsOfficialHost(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps)
            return false;

        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        return host is "xn--e1afapjojz1e.xn--p1ai" or "localhost" or "127.0.0.1" or "::1";
    }

    private static bool IsSameHost(Uri a, Uri b) =>
        string.Equals(a.IdnHost.TrimEnd('.'), b.IdnHost.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);

    public static bool IsNewer(string remote, string current) =>
        Version.TryParse(remote, out var r) && Version.TryParse(current, out var c) && r > c;

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // файл занят — не критично
        }
    }
}
