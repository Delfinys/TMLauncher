using System.Text.Json.Serialization;

namespace Tmlauncher.Core.Models;

/// <summary>
/// Манифест управляемых лаунчером модов (mods/.tihomirye-manifest.json).
/// Позволяет обновлять и проверять файлы, не трогая моды игрока.
/// </summary>
public sealed class ModManifest
{
    public int SchemaVersion { get; set; } = 1;
    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.UtcNow;
    public string GameVersion { get; set; } = "";
    public string Loader { get; set; } = "fabric";
    public List<ModManifestEntry> Mods { get; set; } = new();
}

public sealed class ModManifestEntry
{
    public string Slug { get; set; } = "";
    public string Name { get; set; } = "";
    public string VersionId { get; set; } = "";
    public string VersionNumber { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Sha512 { get; set; } = "";
    public long Size { get; set; }
}

/// <summary>Установленный мод для интерфейса.</summary>
public sealed class InstalledMod
{
    public string FileName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool Managed { get; set; }
    public string? Slug { get; set; }
    public string? VersionNumber { get; set; }
    public long Size { get; set; }
    public string FilePath { get; set; } = "";
}

public sealed class SyncResult
{
    public List<string> Installed { get; } = new();
    public List<string> Updated { get; } = new();
    public List<string> Removed { get; } = new();
    public List<string> Skipped { get; } = new();
    public List<string> Errors { get; } = new();
}
