namespace Tmlauncher.Core.Models;

/// <summary>
/// Личные настройки игрока (user-settings.json). Не перезаписываются обновлением конфига.
/// </summary>
public sealed class UserSettings
{
    public string Username { get; set; } = "";

    /// <summary>offline | microsoft</summary>
    public string AuthMode { get; set; } = "offline";

    /// <summary>Переопределение ОЗУ. null — берётся из launcher.json.</summary>
    public int? RamMb { get; set; }

    /// <summary>Переопределение Java. null — из launcher.json.</summary>
    public string? JavaPath { get; set; }

    public string? LastVersion { get; set; }

    public bool CloseOnLaunch { get; set; }

    public bool RememberUsername { get; set; } = true;

    /// <summary>Хранить пароль AuthMe в DPAPI-файле.</summary>
    public bool RememberServerPassword { get; set; } = true;
}
