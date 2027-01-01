namespace Tmlauncher.Core.Tests;

using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Minecraft;

public class ServerListTests
{
    [Fact]
    public void EnsureServer_creates_entry_when_file_missing()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(tempDir);
        var gameDir = Path.Combine(tempDir, "game");
        Directory.CreateDirectory(gameDir);
        var logDir = Path.Combine(tempDir, "logs");
        Directory.CreateDirectory(logDir);

        bool result;
        using (var log = new LauncherLog(logDir))
        {
            result = ServerList.EnsureServer(gameDir, "Test Server", "mc.test.example", log);
        }

        Assert.True(result, "EnsureServer must return true for a new server");
        var path = Path.Combine(gameDir, "servers.dat");
        Assert.True(File.Exists(path), "servers.dat must be created");
        var root = NbtFile.Read(path);
        var servers = root.Get<NbtList>("servers");
        Assert.NotNull(servers);
        Assert.Single(servers.Items);
        var entry = servers.Items[0] as NbtCompound;
        Assert.NotNull(entry);
        Assert.Equal("Test Server", entry.Get<NbtString>("name")?.Value);
        Assert.Equal("mc.test.example", entry.Get<NbtString>("ip")?.Value);
        Assert.True(entry.Get("hidden") is null, "hidden tag must be absent");

        Directory.Delete(tempDir, true);
    }

    [Fact]
    public void EnsureServer_updates_ip_and_removes_hidden()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(tempDir);
        var gameDir = Path.Combine(tempDir, "game");
        Directory.CreateDirectory(gameDir);

        // Copy the real servers.dat into temp and update it there.
        var originalPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Tihomirye", "game", "servers.dat");
        if (!File.Exists(originalPath))
        {
            Directory.Delete(tempDir, true);
            return;
        }
        File.Copy(originalPath, Path.Combine(gameDir, "servers.dat"), overwrite: true);

        bool result;
        using (var log = new LauncherLog(Path.Combine(tempDir, "logs")))
        {
            result = ServerList.EnsureServer(gameDir, "Tihomirye", "mc.\u0442\u0438\u0445\u043e\u043c\u0438\u0440\u044c\u0435.\u0440\u0444", log);
        }

        Assert.True(result, "Existing server entry must be updated");
        var path = Path.Combine(gameDir, "servers.dat");
        var root = NbtFile.Read(path);
        var servers = root.Get<NbtList>("servers");
        Assert.NotNull(servers);
        var entry = servers.Items
            .OfType<NbtCompound>()
            .FirstOrDefault(c => c.Get<NbtString>("ip")?.Value == "mc.\u0442\u0438\u0445\u043e\u043c\u0438\u0440\u044c\u0435.\u0440\u0444");
        Assert.NotNull(entry);
        Assert.Equal("Tihomirye", entry.Get<NbtString>("name")?.Value);
        Assert.True(entry.Get("hidden") is null, "hidden tag must be removed");

        Directory.Delete(tempDir, true);
    }
}
