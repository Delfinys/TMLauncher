using System.Text.Json;
using Tmlauncher.Core.Json;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Models;

namespace Tmlauncher.Core.Config;

/// <summary>
/// Загрузка/сохранение launcher.json и user-settings.json, горячая перезагрузка,
/// импорт/экспорт, восстановление после битого файла.
/// </summary>
public sealed class ConfigService
{
    private readonly PathService _paths;
    private readonly LauncherLog _log;
    private readonly object _gate = new();

    public LauncherConfig Config { get; private set; } = new();
    public UserSettings User { get; private set; } = new();

    /// <summary>Срабатывает после успешной перезагрузки конфига с диска.</summary>
    public event EventHandler? ConfigReloaded;

    public string ConfigPath => _paths.ConfigFile;
    public string UserSettingsPath => _paths.UserSettingsFile;

    public ConfigService(PathService paths, LauncherLog log)
    {
        _paths = paths;
        _log = log;
    }

    public void Load()
    {
        _paths.SeedDefaults();

        Config = ReadOrCreate<LauncherConfig>(_paths.ConfigFile, LauncherConfig.CreateDefault);
        User = ReadOrCreate<UserSettings>(_paths.UserSettingsFile, () => new UserSettings());

        Normalize(Config);
        _log.Info($"Конфиг загружен: {_paths.ConfigFile}");

        // Старые конфиги не содержат новых разделов — дописываем их на диск,
        // чтобы владелец проекта видел news и ui.texts и мог их править.
        if (NeedsUpgrade(_paths.ConfigFile))
        {
            WriteAtomic(_paths.ConfigFile, JsonSerializer.Serialize(Config, AppJson.Config));
            _log.Info("В launcher.json добавлены новые разделы (news, ui.texts).");
        }
    }

    /// <summary>Перечитать конфиг с диска (кнопка «Перезагрузить» / hot-reload).</summary>
    public void Reload()
    {
        lock (_gate)
        {
            var fresh = ReadOrCreate<LauncherConfig>(_paths.ConfigFile, LauncherConfig.CreateDefault);
            Normalize(fresh);
            Config = fresh;
        }
        _log.Info("Конфиг перезагружен с диска.");
        ConfigReloaded?.Invoke(this, EventArgs.Empty);
    }

    public void SaveConfig()
    {
        lock (_gate)
        {
            WriteAtomic(_paths.ConfigFile, JsonSerializer.Serialize(Config, AppJson.Config));
        }
        _log.Info("launcher.json сохранён.");
    }

    public void SaveUser()
    {
        lock (_gate)
        {
            WriteAtomic(_paths.UserSettingsFile, JsonSerializer.Serialize(User, AppJson.Config));
        }
    }

    public string ExportConfigJson() => JsonSerializer.Serialize(Config, AppJson.Config);

    public void ImportConfigJson(string json)
    {
        var imported = JsonSerializer.Deserialize<LauncherConfig>(json, AppJson.Config)
                       ?? throw new InvalidOperationException("Пустой конфиг.");
        Normalize(imported);
        lock (_gate)
        {
            Config = imported;
            WriteAtomic(_paths.ConfigFile, JsonSerializer.Serialize(Config, AppJson.Config));
        }
        _log.Info("Конфиг импортирован.");
        ConfigReloaded?.Invoke(this, EventArgs.Empty);
    }

    public void ResetConfig()
    {
        lock (_gate)
        {
            Config = LauncherConfig.CreateDefault();
            WriteAtomic(_paths.ConfigFile, JsonSerializer.Serialize(Config, AppJson.Config));
        }
        _log.Warn("Конфиг сброшен к значениям по умолчанию.");
        ConfigReloaded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Каталог игры: из конфига, иначе стандартный.</summary>
    public string ResolveGameDirectory()
    {
        var configured = Config.Game.GameDirectory;
        if (string.IsNullOrWhiteSpace(configured))
            return _paths.DefaultGameDirectory;

        return Path.IsPathRooted(configured)
            ? configured
            : Path.GetFullPath(Path.Combine(_paths.AppDataDirectory, configured));
    }

    private T ReadOrCreate<T>(string path, Func<T> factory) where T : class
    {
        if (!File.Exists(path))
        {
            var created = factory();
            WriteAtomic(path, JsonSerializer.Serialize(created, AppJson.Config));
            _log.Info($"Создан файл по умолчанию: {path}");
            return created;
        }

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<T>(json, AppJson.Config) ?? factory();
        }
        catch (Exception ex)
        {
            var backup = path + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            try { File.Copy(path, backup, true); } catch { /* ignore */ }
            _log.Error($"Не удалось прочитать {Path.GetFileName(path)}, создан новый. Копия: {backup}", ex);
            var created = factory();
            WriteAtomic(path, JsonSerializer.Serialize(created, AppJson.Config));
            return created;
        }
    }

    private static bool NeedsUpgrade(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            if (!root.TryGetProperty("news", out var news)
                || news.ValueKind != JsonValueKind.Object
                || !news.TryGetProperty("placeholders", out var placeholders)
                || placeholders.ValueKind != JsonValueKind.Array
                || placeholders.GetArrayLength() == 0)
            {
                return true;
            }

            if (root.TryGetProperty("ui", out var ui)
                && ui.ValueKind == JsonValueKind.Object
                && !ui.TryGetProperty("texts", out _))
            {
                return true;
            }

            // Старые конфиги: пустой адрес манифеста и отсутствующие новые поля updates.
            if (root.TryGetProperty("updates", out var updates) && updates.ValueKind == JsonValueKind.Object)
            {
                if (!updates.TryGetProperty("manifestUrl", out var manifestUrl)
                    || manifestUrl.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(manifestUrl.GetString()))
                    return true;

                // Публичный ключ — из дефолтов (старые конфиги его не содержали).
                if (!updates.TryGetProperty("publicKey", out var publicKey)
                    || publicKey.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(publicKey.GetString()))
                    return true;

                if (!updates.TryGetProperty("checkIntervalMinutes", out _)
                    || !updates.TryGetProperty("requestTimeoutSeconds", out _))
                    return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    private static void Normalize(LauncherConfig config)
    {
        config.Brand ??= new BrandConfig();
        config.Social ??= new SocialConfig();
        config.Server ??= new ServerConfig();
        config.Game ??= new GameConfig();
        config.Auth ??= new AuthConfig();
        config.Mods ??= new ModsConfig();
        config.Updates ??= new UpdatesConfig();
        config.News ??= new NewsConfig();
        config.Ui ??= new UiConfig();

                // Пока API не подключён, пустой список — это «нет примеров», а не «скрыть новости».
        var placeholders = config.News.Placeholders;
        if (placeholders is null || placeholders.Count == 0)
            config.News.Placeholders = LauncherConfig.CreateDefaultNews();
        config.Ui.Texts ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Пустой ui.texts — показываем владельцу проекта все ключи с дефолтами.
        if (config.Ui.Texts.Count == 0)
        {
            foreach (var pair in UiTextDefaults.Values)
                config.Ui.Texts[pair.Key] = pair.Value;
        }

        if (config.News.MaxItems <= 0) config.News.MaxItems = 3;
        if (config.News.RefreshMinutes < 0) config.News.RefreshMinutes = 15;
        if (config.News.RequestTimeoutSeconds <= 0) config.News.RequestTimeoutSeconds = 20;

        if (config.Updates.CheckIntervalMinutes < 0) config.Updates.CheckIntervalMinutes = 60;
        if (config.Updates.RequestTimeoutSeconds <= 0) config.Updates.RequestTimeoutSeconds = 20;
        if (config.Updates.Channel is not ("stable" or "beta")) config.Updates.Channel = "stable";
        if (string.IsNullOrWhiteSpace(config.Updates.ManifestUrl))
            config.Updates.ManifestUrl = new UpdatesConfig().ManifestUrl;
        config.Updates.PublicKey = string.IsNullOrWhiteSpace(config.Updates.PublicKey)
            ? UpdatesConfig.DefaultPublicKey
            : config.Updates.PublicKey.Trim();

        if (string.IsNullOrWhiteSpace(config.Brand.Name))
            config.Brand.Name = "Тихомирье.Рф";

        if (config.Server.Port is <= 0 or > 65535)
            config.Server.Port = 25822;

        config.Game.Version = string.IsNullOrWhiteSpace(config.Game.Version) ? "26.2" : config.Game.Version.Trim();
        config.Game.Loader = (config.Game.Loader ?? "fabric").Trim().ToLowerInvariant();
        if (config.Game.Loader is not ("fabric" or "vanilla"))
            config.Game.Loader = "fabric";

        if (config.Game.RamMb < 1024)
            config.Game.RamMb = 2048;

        if (config.Game.Width <= 0) config.Game.Width = 1280;
        if (config.Game.Height <= 0) config.Game.Height = 720;

        config.Game.JvmArgs ??= new List<string>();
        config.Mods.Required ??= new List<ManagedModConfig>();
    }
}
