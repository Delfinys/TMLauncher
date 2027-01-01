namespace Tmlauncher.Core.Models;

/// <summary>Манифест обновлений лаунчера (updates.json), подписанный RSA-SHA256.</summary>
public sealed class UpdateManifest
{
    public string Version { get; set; } = "";
    public string Notes { get; set; } = "";
    public string Channel { get; set; } = "stable";

    /// <summary>Файлы обновления (пути относительные, sha256 в hex).</summary>
    public List<UpdateFile> Files { get; set; } = new();

    /// <summary>Макет, который умеет устанавливать этот манифест (версия апдейтера).</summary>
    public int Format { get; set; } = 1;
}

public sealed class UpdateFile
{
    public string Path { get; set; } = "";
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
}

public sealed class UpdateCheckResult
{
    public bool UpdateAvailable { get; set; }
    public string CurrentVersion { get; set; } = "";
    public string LatestVersion { get; set; } = "";
    public UpdateManifest? Manifest { get; set; }
    public string? Error { get; set; }
}
