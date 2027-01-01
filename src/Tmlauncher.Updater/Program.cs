using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

// Tmlauncher.Updater <installDir> <updateDir> <version> [--exe <name>] [--restart]
//
// Устанавливает подготовленное обновление:
//   1. ждёт закрытия лаунчера;
//   2. сверяет SHA-256 каждого файла с manifest.json в updateDir;
//   3. копирует файлы в installDir (не трогая пользовательские данные и .old),
//      при ошибке откатывает уже заменённые файлы из .old;
//   4. перезапускает лаунчер (если передан --restart).
//
// Код самодостаточный: не зависит от Tmlauncher.Core, чтобы exe можно было
// скачать из манифеста и запустить в любое время.

if (args.Length < 3)
{
    Console.Error.WriteLine("Использование: Tmlauncher.Updater <installDir> <updateDir> <version> [--exe <name>] [--restart]");
    return 2;
}

var installDir = Path.GetFullPath(args[0]);
var updateDir = Path.GetFullPath(args[1]);
var version = args[2];
var exeName = "Tmlauncher.exe";
var restart = false;

for (var i = 3; i < args.Length; i++)
{
    if (args[i] == "--exe" && i + 1 < args.Length)
    {
        exeName = args[++i];
    }
    else if (args[i] == "--restart")
    {
        restart = true;
    }
}

var logFile = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
    "Tihomirye", "logs", $"updater-{DateTime.Now:yyyyMMdd}.log");

void Log(string message)
{
    var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
    Console.WriteLine(line);
    try
    {
        Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
        File.AppendAllText(logFile, line + Environment.NewLine);
    }
    catch
    {
        // лог не должен ронять обновление
    }
}

try
{
    Log($"Обновление {version}: установка из {updateDir} в {installDir}");

    var manifestPath = Path.Combine(updateDir, "manifest.json");
    if (!File.Exists(manifestPath))
        throw new FileNotFoundException("В папке обновления нет manifest.json.", manifestPath);

    var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    var manifest = JsonSerializer.Deserialize<UpdaterManifest>(File.ReadAllText(manifestPath), jsonOptions)
                   ?? throw new InvalidDataException("manifest.json пуст или повреждён.");

    if (!string.Equals(manifest.Version, version, StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException($"Версия манифеста {manifest.Version} не совпадает с ожидаемой {version}.");

    if (manifest.Files.Count == 0)
        throw new InvalidDataException("В манифесте нет файлов.");

    // 1. Проверяем все файлы до того, как что-то трогать.
    var plan = new List<(string source, string target, string sha256)>();
    foreach (var file in manifest.Files)
    {
        if (!SafePath.TryNormalizeRelative(file.Path, out var relative))
            throw new InvalidDataException($"Недопустимый путь в манифесте: {file.Path}");

        var source = Path.Combine(updateDir, relative.Replace('/', Path.DirectorySeparatorChar));
        if (!SafePath.IsWithin(updateDir, source))
            throw new InvalidDataException($"Файл выходит за папку обновления: {file.Path}");

        if (!File.Exists(source))
            throw new FileNotFoundException($"Нет файла обновления: {relative}", source);

        var actual = await Sha256Async(source);
        if (!string.Equals(actual, file.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SHA-256 не совпал: {relative}");

        var target = Path.Combine(installDir, relative.Replace('/', Path.DirectorySeparatorChar));
        if (!SafePath.IsWithin(installDir, target))
            throw new InvalidDataException($"Файл выходит за папку установки: {file.Path}");

        plan.Add((source, target, actual.ToLowerInvariant()));
    }

    // 2. Ждём, пока лаунчер закроется.
    Log("Ожидание закрытия лаунчера…");
    if (!await WaitForExitAsync(TimeSpan.FromSeconds(60)))
        throw new TimeoutException("Лаунчер не закрылся за 60 секунд — обновление отложено.");

    // 3. Ставим файлы с откатом при ошибке.
    var replaced = new List<(string target, string backup)>();
    try
    {
        foreach (var (source, target, _) in plan)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var backup = target + ".old";

            if (File.Exists(backup))
                File.Delete(backup);

            if (File.Exists(target))
            {
                File.Move(target, backup);
                replaced.Add((target, backup));
            }

            File.Copy(source, target, overwrite: true);
            Log($"  установлен {Path.GetRelativePath(installDir, target)}");
        }
    }
    catch (Exception ex)
    {
        Log($"Ошибка копирования: {ex.Message}. Откатываю изменения…");
        foreach (var (target, backup) in replaced)
        {
            try
            {
                if (File.Exists(target))
                    File.Delete(target);
                if (File.Exists(backup))
                    File.Move(backup, target);
            }
            catch (Exception rollbackEx)
            {
                Log($"  не удалось откатить {Path.GetFileName(target)}: {rollbackEx.Message}");
            }
        }

        throw;
    }

    Log($"Обновление {version} установлено.");

    if (restart)
    {
        var exe = Path.Combine(installDir, exeName);
        if (File.Exists(exe))
        {
            Log($"Перезапуск {exeName}…");
            Process.Start(new ProcessStartInfo(exe)
            {
                WorkingDirectory = installDir,
                UseShellExecute = true,
            });
        }
        else
        {
            Log($"Не найден {exe} — перезапуск пропущен.");
        }
    }

    return 0;
}
catch (Exception ex)
{
    Log($"Ошибка обновления: {ex.Message}");
    return 1;
}

static async Task<string> Sha256Async(string path)
{
    await using var stream = File.OpenRead(path);
    var hash = await SHA256.HashDataAsync(stream);
    return Convert.ToHexString(hash);
}

static async Task<bool> WaitForExitAsync(TimeSpan timeout)
{
    var deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline)
    {
        if (Process.GetProcessesByName("Tmlauncher").Length == 0)
            return true;
        await Task.Delay(500);
    }

    return Process.GetProcessesByName("Tmlauncher").Length == 0;
}

/// <summary>Манифест, который лаунчер кладёт в папку обновления для апдейтера.</summary>
public sealed class UpdaterManifest
{
    public string Version { get; set; } = "";
    public string Notes { get; set; } = "";
    public string Channel { get; set; } = "stable";
    public List<UpdaterFile> Files { get; set; } = new();
}

public sealed class UpdaterFile
{
    public string Path { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
}

/// <summary>
/// Проверка путей из манифеста (самодостаточная копия Tmlauncher.Core.Updates.UpdatePath:
/// апдейтер не ссылается на Core, чтобы exe можно было скачать и запустить отдельно).
/// </summary>
internal static class SafePath
{
    public static bool TryNormalizeRelative(string? relativePath, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(relativePath))
            return false;

        var path = relativePath.Trim().Replace('\\', '/');
        if (path.StartsWith('/') || path.StartsWith('~'))
            return false;
        if (path.Length >= 2 && path[1] == ':')
            return false;

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return false;

        foreach (var part in parts)
        {
            if (part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return false;
        }

        normalized = string.Join('/', parts);
        return true;
    }

    public static bool IsWithin(string root, string candidate)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidateFull = Path.GetFullPath(candidate);

        if (string.Equals(rootFull, candidateFull, StringComparison.OrdinalIgnoreCase))
            return true;

        return candidateFull.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
