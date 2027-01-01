using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Net;

namespace Tmlauncher.Core.Mods;

/// <summary>Клиент Modrinth API v2 (поиск, версии, скачивание).</summary>
public sealed class ModrinthClient : IDisposable
{
    private const string BaseUrl = "https://api.modrinth.com/v2";
    private readonly HttpClient _http;
    private readonly LauncherLog _log;

    public ModrinthClient(LauncherLog log)
    {
        _log = log;
        _http = HttpClients.Create(TimeSpan.FromSeconds(30));
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("TihomiryeLauncher/1.0 (mc.tihomirye.rf)");
    }

    public async Task<IReadOnlyList<ModrinthProject>> SearchAsync(
        string query,
        string gameVersion,
        string loader = "fabric",
        int limit = 20,
        CancellationToken ct = default)
    {
        var facets = Uri.EscapeDataString(
            $"[[\"categories:{loader}\"],[\"versions:{gameVersion}\"],[\"project_type:mod\"]]");
        var url = $"{BaseUrl}/search?query={Uri.EscapeDataString(query)}&limit={limit}&facets={facets}";

        try
        {
            var response = await _http.GetFromJsonAsync<ModrinthSearchResponse>(url, ct);
            return response?.Hits ?? new List<ModrinthProject>();
        }
        catch (Exception ex)
        {
            _log.Warn($"Поиск Modrinth не удался: {ex.Message}");
            return Array.Empty<ModrinthProject>();
        }
    }

    public async Task<ModrinthProject?> GetProjectAsync(string slugOrId, CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<ModrinthProject>($"{BaseUrl}/project/{Uri.EscapeDataString(slugOrId)}", ct);
        }
        catch (Exception ex)
        {
            _log.Warn($"Проект {slugOrId} не найден: {ex.Message}");
            return null;
        }
    }

    /// <summary>Версии проекта под конкретную игру и загрузчик, новые сверху.</summary>
    public async Task<IReadOnlyList<ModrinthVersion>> GetVersionsAsync(
        string slugOrId,
        string gameVersion,
        string loader = "fabric",
        CancellationToken ct = default)
    {
        var gv = Uri.EscapeDataString($"[\"{gameVersion}\"]");
        var ld = Uri.EscapeDataString($"[\"{loader}\"]");
        var url = $"{BaseUrl}/project/{Uri.EscapeDataString(slugOrId)}/version?game_versions={gv}&loaders={ld}";

        // Ошибку сети не глотаем: пустой список должен означать «версий нет»,
        // иначе сбой API тихо оставит набор модов неполным.
        var list = await _http.GetFromJsonAsync<List<ModrinthVersion>>(url, ct);
        return list ?? new List<ModrinthVersion>();
    }

    /// <summary>
    /// Лучшая версия под игру/загрузчик. По умолчанию сначала стабильные релизы,
    /// затем beta, затем alpha — чтобы не тянуть несовместимые беты без нужды.
    /// </summary>
    public async Task<ModrinthVersion?> GetLatestVersionAsync(
        string slugOrId,
        string gameVersion,
        string loader = "fabric",
        bool preferStable = true,
        CancellationToken ct = default)
    {
        IReadOnlyList<ModrinthVersion> versions;
        try
        {
            versions = await GetVersionsAsync(slugOrId, gameVersion, loader, ct);
        }
        catch (Exception ex)
        {
            _log.Warn($"Версии {slugOrId} не получены: {ex.Message}");
            return null;
        }

        if (versions.Count == 0)
            return null;

        if (!preferStable)
            return versions.OrderByDescending(v => v.DatePublished).First();

        return versions.Where(v => v.VersionType == "release").OrderByDescending(v => v.DatePublished).FirstOrDefault()
               ?? versions.Where(v => v.VersionType == "beta").OrderByDescending(v => v.DatePublished).FirstOrDefault()
               ?? versions.Where(v => v.VersionType == "alpha").OrderByDescending(v => v.DatePublished).FirstOrDefault();
    }

    /// <summary>Конкретная версия по id (нужна для разрешения зависимостей).</summary>
    public async Task<ModrinthVersion?> GetVersionByIdAsync(string versionId, CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<ModrinthVersion>(
                $"{BaseUrl}/version/{Uri.EscapeDataString(versionId)}", ct);
        }
        catch (Exception ex)
        {
            _log.Warn($"Версия {versionId} не получена: {ex.Message}");
            return null;
        }
    }

    /// <summary>Скачивает основной файл версии, проверяя SHA-512.</summary>
    public async Task<string> DownloadAsync(
        ModrinthVersion version,
        string destinationDirectory,
        CancellationToken ct = default)
    {
        var file = version.Files.FirstOrDefault(f => f.Primary) ?? version.Files.FirstOrDefault()
                   ?? throw new InvalidOperationException($"У версии {version.VersionNumber} нет файлов.");

        Directory.CreateDirectory(destinationDirectory);
        var destination = Path.Combine(destinationDirectory, file.Filename);

        await using var source = await _http.GetStreamAsync(file.Url, ct);
        var tmp = destination + ".part";
        await using (var target = File.Create(tmp))
            await source.CopyToAsync(target, ct);

        var hash = await Integrity.Hashing.Sha512FileAsync(tmp, ct);
        if (!string.IsNullOrEmpty(file.Hashes.Sha512) &&
            !string.Equals(hash, file.Hashes.Sha512, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(tmp);
            throw new InvalidDataException($"SHA-512 не совпал для {file.Filename}.");
        }

        if (File.Exists(destination))
            File.Delete(destination);
        File.Move(tmp, destination);
        _log.Info($"Скачан мод: {file.Filename}");
        return destination;
    }

    public void Dispose() => _http.Dispose();
}

public sealed class ModrinthSearchResponse
{
    [JsonPropertyName("hits")] public List<ModrinthProject> Hits { get; set; } = new();
}

public sealed class ModrinthProject
{
    [JsonPropertyName("project_id")] public string ProjectId { get; set; } = "";
    [JsonPropertyName("slug")] public string Slug { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    [JsonPropertyName("icon_url")] public string? IconUrl { get; set; }
    [JsonPropertyName("downloads")] public long Downloads { get; set; }
    [JsonPropertyName("author")] public string Author { get; set; } = "";
    [JsonPropertyName("categories")] public List<string> Categories { get; set; } = new();
}

public sealed class ModrinthVersion
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("project_id")] public string ProjectId { get; set; } = "";
    [JsonPropertyName("version_number")] public string VersionNumber { get; set; } = "";
    [JsonPropertyName("version_type")] public string VersionType { get; set; } = "release";
    [JsonPropertyName("date_published")] public DateTimeOffset DatePublished { get; set; }
    [JsonPropertyName("game_versions")] public List<string> GameVersions { get; set; } = new();
    [JsonPropertyName("loaders")] public List<string> Loaders { get; set; } = new();
    [JsonPropertyName("files")] public List<ModrinthFile> Files { get; set; } = new();

    /// <summary>Зависимости версии (обязательные, опциональные, несовместимые).</summary>
    [JsonPropertyName("dependencies")] public List<ModrinthDependency> Dependencies { get; set; } = new();
}

public sealed class ModrinthDependency
{
    [JsonPropertyName("version_id")] public string? VersionId { get; set; }
    [JsonPropertyName("project_id")] public string? ProjectId { get; set; }
    [JsonPropertyName("filename")] public string? FileName { get; set; }

    /// <summary>required | optional | incompatible | embedded</summary>
    [JsonPropertyName("dependency_type")] public string DependencyType { get; set; } = "";
}

public sealed class ModrinthFile
{
    [JsonPropertyName("filename")] public string Filename { get; set; } = "";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("primary")] public bool Primary { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("hashes")] public ModrinthHashes Hashes { get; set; } = new();
}

public sealed class ModrinthHashes
{
    [JsonPropertyName("sha512")] public string Sha512 { get; set; } = "";
    [JsonPropertyName("sha1")] public string Sha1 { get; set; } = "";
}
