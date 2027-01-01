namespace Tmlauncher.Core.Config;

/// <summary>
/// Все пути лаунчера в одном месте. Данные лежат в %APPDATA%\Tihomirye,
/// если рядом с exe нет portable-маркера.
/// </summary>
public sealed class PathService
{
    public string BaseDirectory { get; }
    public string AppDataDirectory { get; }
    public string ConfigFile => Path.Combine(AppDataDirectory, "launcher.json");
    public string SchemaFile => Path.Combine(AppDataDirectory, "launcher.schema.json");
    public string UserSettingsFile => Path.Combine(AppDataDirectory, "user-settings.json");
    public string LogDirectory => Path.Combine(AppDataDirectory, "logs");
    public string AccountsFile => Path.Combine(AppDataDirectory, "accounts.dat");
    public string UpdateCacheDirectory => Path.Combine(AppDataDirectory, "updates");
    public string DefaultGameDirectory => Path.Combine(AppDataDirectory, "game");
    public string ModsDirectory(string gameDir) => Path.Combine(gameDir, "mods");
    public string ModManifestFile(string gameDir) => Path.Combine(gameDir, "mods", ".tihomirye-manifest.json");
    public string BrandDirectory => Path.Combine(AppDataDirectory, "brand");

    public PathService(string? baseDirectory = null, string? appDataDirectory = null)
    {
        BaseDirectory = baseDirectory ?? AppContext.BaseDirectory;
        AppDataDirectory = appDataDirectory ?? ResolveAppData();
    }

    private string ResolveAppData()
    {
        var portableMarker = Path.Combine(BaseDirectory, "portable.txt");
        if (File.Exists(portableMarker))
            return Path.Combine(BaseDirectory, "data");

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "Tihomirye");
    }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(AppDataDirectory);
        Directory.CreateDirectory(LogDirectory);
        Directory.CreateDirectory(UpdateCacheDirectory);
        Directory.CreateDirectory(BrandDirectory);
    }

    /// <summary>Копирует дефолтные launcher.json / schema / assets рядом с exe в AppData при первом запуске.</summary>
    public void SeedDefaults()
    {
        EnsureCreated();
        CopyIfMissing(Path.Combine(BaseDirectory, "launcher.json"), ConfigFile);
        CopyIfMissing(Path.Combine(BaseDirectory, "launcher.schema.json"), SchemaFile);

        var srcBrand = Path.Combine(BaseDirectory, "Assets", "Brand");
        if (Directory.Exists(srcBrand))
        {
            foreach (var file in Directory.EnumerateFiles(srcBrand))
            {
                var dest = Path.Combine(BrandDirectory, Path.GetFileName(file));
                CopyIfMissing(file, dest);
            }
        }
    }

    private static void CopyIfMissing(string source, string destination)
    {
        if (!File.Exists(source) || File.Exists(destination))
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination);
    }
}
