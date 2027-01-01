using System.Security.Cryptography;
using System.Text;
using Tmlauncher.Core.Updates;

namespace Tmlauncher.Core.Tests;

public class UpdateTests
{
    // ================= UpdatePath =================

    [Theory]
    [InlineData("Tmlauncher.exe", true)]
    [InlineData("Assets/Mods/tihomirye-authme.jar", true)]
    [InlineData("Assets\\Mods\\tihomirye-authme.jar", true)]
    [InlineData("sub/dir/file.dll", true)]
    [InlineData("../escape.dll", false)]
    [InlineData("a/../../escape.dll", false)]
    [InlineData("/absolute.dll", false)]
    [InlineData("C:\\Windows\\system32.dll", false)]
    [InlineData("~/secret", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(".", false)]
    [InlineData("a/./b", false)]
    public void Relative_paths_are_normalized_or_rejected(string input, bool expected)
    {
        Assert.Equal(expected, UpdatePath.TryNormalizeRelative(input, out _));
    }

    [Fact]
    public void Normalized_path_uses_forward_slashes()
    {
        Assert.True(UpdatePath.TryNormalizeRelative("Assets\\Mods\\x.jar", out var normalized));
        Assert.Equal("Assets/Mods/x.jar", normalized);
    }

    [Fact]
    public void Candidate_must_stay_inside_root()
    {
        var root = Path.Combine(Path.GetTempPath(), "tihomirye-install");
        Assert.True(UpdatePath.IsWithin(root, Path.Combine(root, "Tmlauncher.exe")));
        Assert.True(UpdatePath.IsWithin(root, Path.Combine(root, "Assets", "a.dll")));
        Assert.False(UpdatePath.IsWithin(root, Path.Combine(root, "..", "evil.exe")));
        // «install2» не является подпапкой «install».
        Assert.False(UpdatePath.IsWithin(root, root + "2\\evil.exe"));
    }

    // ================= UpdateSignature =================

    [Fact]
    public void Signature_roundtrips_and_rejects_tampering()
    {
        using var rsa = RSA.Create(2048);
        var publicKey = rsa.ExportSubjectPublicKeyInfoPem();
        var privateKey = rsa.ExportPkcs8PrivateKeyPem();

        var manifest = Encoding.UTF8.GetBytes("{\"version\":\"1.2.0\",\"files\":[]}");
        var signature = UpdateSignature.Sign(manifest, privateKey);

        Assert.True(UpdateSignature.Verify(manifest, signature, publicKey));

        var tampered = Encoding.UTF8.GetBytes("{\"version\":\"9.9.9\",\"files\":[]}");
        Assert.False(UpdateSignature.Verify(tampered, signature, publicKey));
    }

    [Fact]
    public void Signature_is_rejected_for_empty_or_garbage_input()
    {
        using var rsa = RSA.Create(2048);
        var publicKey = rsa.ExportSubjectPublicKeyInfoPem();
        var bytes = Encoding.UTF8.GetBytes("{}");

        Assert.False(UpdateSignature.Verify(bytes, "", publicKey));
        Assert.False(UpdateSignature.Verify(bytes, "not-base64", publicKey));
        Assert.False(UpdateSignature.Verify(bytes, Convert.ToBase64String(new byte[256]), publicKey));
        Assert.False(UpdateSignature.Verify(Array.Empty<byte>(), Convert.ToBase64String(new byte[256]), publicKey));
        Assert.False(UpdateSignature.Verify(bytes, Convert.ToBase64String(new byte[256]), ""));
    }

    // ================= Хосты и версии =================

    [Theory]
    [InlineData("https://xn--e1afapjojz1e.xn--p1ai/updates/launcher.json", true)]
    [InlineData("https://xn--e1afapjojz1e.xn--p1ai:443/updates/launcher.json", true)]
    [InlineData("https://localhost/updates/launcher.json", true)]
    [InlineData("https://127.0.0.1/updates/launcher.json", true)]
    [InlineData("http://xn--e1afapjojz1e.xn--p1ai/updates/launcher.json", false)]
    [InlineData("https://evil.example/updates/launcher.json", false)]
    [InlineData("https://xn--e1afapjojz1e.xn--p1ai.evil.example/updates/launcher.json", false)]
    [InlineData("ftp://xn--e1afapjojz1e.xn--p1ai/updates/launcher.json", false)]
    public void Only_official_https_hosts_are_allowed(string url, bool expected)
    {
        Assert.Equal(expected, UpdateService.IsOfficialHost(new Uri(url)));
    }

    [Theory]
    [InlineData("1.1.0", "1.0.0", true)]
    [InlineData("1.0.1", "1.0.0", true)]
    [InlineData("2.0.0", "1.9.9", true)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("1.0.0", "1.1.0", false)]
    [InlineData("garbage", "1.0.0", false)]
    public void Only_newer_versions_are_offered(string remote, string current, bool expected)
    {
        Assert.Equal(expected, UpdateService.IsNewer(remote, current));
    }
}
