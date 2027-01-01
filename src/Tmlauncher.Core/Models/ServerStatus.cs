namespace Tmlauncher.Core.Models;

/// <summary>Результат SLP-пинга сервера.</summary>
public sealed class ServerStatus
{
    public bool Online { get; set; }
    public string VersionName { get; set; } = "";
    public int Protocol { get; set; }
    public int PlayersOnline { get; set; }
    public int PlayersMax { get; set; }
    public string Motd { get; set; } = "";
    public int LatencyMs { get; set; }
    public string? IconDataUri { get; set; }
    public string? Error { get; set; }

    public string PlayersText => Online ? $"{PlayersOnline}/{PlayersMax}" : "—";
}
