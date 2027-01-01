using System.Text.Json;
using Tmlauncher.Core.Config;
using Tmlauncher.Core.Json;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Models;

namespace Tmlauncher.Core.Tests;

public class ConfigMigrationTests
{
    private static string MakeTempRoot()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tihomirye-config-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Old_config_with_empty_public_key_is_migrated_to_default_key()
    {
        var root = MakeTempRoot();
        try
        {
            var appData = Path.Combine(root, "appdata");
            var baseDir = Path.Combine(root, "base");
            Directory.CreateDirectory(appData);
            Directory.CreateDirectory(baseDir);

            var configFile = Path.Combine(appData, "launcher.json");
            File.WriteAllText(configFile, """
            {
              "updates": {
                "manifestUrl": "",
                "publicKey": "",
                "checkOnStartup": true
              }
            }
            """);

            var paths = new PathService(baseDir, appData);
            var log = new LauncherLog(paths.LogDirectory);
            var config = new ConfigService(paths, log);
            config.Load();

            Assert.Equal(new UpdatesConfig().ManifestUrl, config.Config.Updates.ManifestUrl);
            Assert.False(string.IsNullOrWhiteSpace(config.Config.Updates.PublicKey));
            Assert.Contains("BEGIN PUBLIC KEY", config.Config.Updates.PublicKey);

            // Миграция переписала файл на диске.
            var onDisk = JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(configFile), AppJson.Config)!;
            Assert.True(onDisk.Updates.PublicKey.Contains("BEGIN PUBLIC KEY"));
            Assert.Equal(new UpdatesConfig().ManifestUrl, onDisk.Updates.ManifestUrl);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void Existing_public_key_is_preserved()
    {
        var root = MakeTempRoot();
        try
        {
            var appData = Path.Combine(root, "appdata");
            var baseDir = Path.Combine(root, "base");
            Directory.CreateDirectory(appData);
            Directory.CreateDirectory(baseDir);

            const string custom = "-----BEGIN PUBLIC KEY-----\nCUSTOM\n-----END PUBLIC KEY-----";
            var configFile = Path.Combine(appData, "launcher.json");
            File.WriteAllText(configFile, """
            {
              "updates": {
                "manifestUrl": "https://xn--e1afapjojz1e.xn--p1ai/updates/launcher.json",
                "publicKey": "-----BEGIN PUBLIC KEY-----\nCUSTOM\n-----END PUBLIC KEY-----",
                "checkIntervalMinutes": 60,
                "requestTimeoutSeconds": 20
              }
            }
            """);

            var paths = new PathService(baseDir, appData);
            var log = new LauncherLog(paths.LogDirectory);
            var config = new ConfigService(paths, log);
            config.Load();

            Assert.Equal(custom, config.Config.Updates.PublicKey);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void Default_updates_config_has_official_manifest_url_and_public_key()
    {
        var updates = new UpdatesConfig();
        Assert.Equal("https://xn--e1afapjojz1e.xn--p1ai/updates/launcher.json", updates.ManifestUrl);
        Assert.Contains("BEGIN PUBLIC KEY", updates.PublicKey);
        Assert.True(updates.CheckOnStartup);
    }
}
