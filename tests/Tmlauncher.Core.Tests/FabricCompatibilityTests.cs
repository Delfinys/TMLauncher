using System.IO.Compression;
using Tmlauncher.Core.Mods;

namespace Tmlauncher.Core.Tests;

public class FabricCompatibilityTests
{
    [Fact]
    public void Version_ignores_build_metadata()
    {
        var release = FabricVersion.Parse("1.11.4+mc26.2");
        var plain = FabricVersion.Parse("1.11.4");

        Assert.Equal(0, release.CompareTo(plain));
        Assert.True(release.Equals(plain));
        Assert.Equal(release.GetHashCode(), plain.GetHashCode());
    }

    [Fact]
    public void Version_hash_matches_for_equal_versions_with_trailing_zeros()
    {
        Assert.Equal(FabricVersion.Parse("1").GetHashCode(), FabricVersion.Parse("1.0.0").GetHashCode());
        Assert.Equal(FabricVersion.Parse("1.2-alpha").GetHashCode(), FabricVersion.Parse("1.2.0-alpha").GetHashCode());
    }

    [Fact]
    public void Version_orders_components_numerically()
    {
        Assert.True(FabricVersion.Parse("0.9.4").CompareTo(FabricVersion.Parse("0.9.2")) > 0);
        Assert.True(FabricVersion.Parse("0.30.0").CompareTo(FabricVersion.Parse("0.29.7")) > 0);
        Assert.True(FabricVersion.Parse("1.11.4").CompareTo(FabricVersion.Parse("1.11.2")) > 0);
        Assert.True(FabricVersion.Parse("26.2").CompareTo(FabricVersion.Parse("26.2-")) > 0);
    }

    [Theory]
    [InlineData("<=1.11.4", "1.11.4+mc26.2", true)]   // Sodium 0.9.4 breaks Iris 1.11.4
    [InlineData("<=1.11.2", "1.11.4+mc26.2", false)]  // Sodium 0.9.2 с Iris 1.11.4 совместим
    [InlineData("<0.8.0", "0.9.5+mc26.2", false)]
    [InlineData("0.9.4+mc26.2", "0.9.4+mc26.2", true)]
    [InlineData("0.9.4+mc26.2", "0.9.2+mc26.2", false)] // Sodium Extra 0.9.6 требует 0.9.4
    [InlineData("0.9.2+mc26.2", "0.9.2+mc26.2", true)]  // Sodium Extra 0.9.5 требует 0.9.2
    [InlineData("0.9.x", "0.9.2+mc26.2", true)]
    [InlineData("0.9.x", "0.10.0", false)]
    [InlineData(">=0.29.7- <0.30.0-", "0.29.7", true)]
    [InlineData(">=0.29.7- <0.30.0-", "0.30.0", false)]
    [InlineData(">=0.29.7- <0.30.0-", "0.29.6", false)]
    [InlineData("~26.2", "26.2", true)]
    [InlineData("~26.2", "26.2.1", true)]
    [InlineData("~26.2", "26.3", false)]
    [InlineData(">=26.2 <26.3-alpha.3", "26.2", true)]
    [InlineData("*", "1.0.0", true)]
    [InlineData("", "1.0.0", true)]
    public void Range_matches_like_fabric_loader(string predicate, string version, bool expected)
    {
        var range = FabricVersionRange.TryParse(predicate);

        Assert.NotNull(range);
        Assert.Equal(expected, range!.Matches(FabricVersion.Parse(version)));
    }

    [Fact]
    public void Range_rejects_invalid_predicates()
    {
        Assert.Null(FabricVersionRange.TryParse(">abc"));
        Assert.Null(FabricVersionRange.TryParse("<abc"));
        Assert.Null(FabricVersionRange.TryParse("1.x.2"));
        Assert.Null(FabricVersionRange.TryParse(">=0.9.x"));
        Assert.Null(FabricVersionRange.TryParse("x"));
    }

    [Fact]
    public void Metadata_reads_depends_breaks_and_conflicts()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tmlauncher-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var jar = Path.Combine(dir, "sample.jar");
        try
        {
            using (var archive = ZipFile.Open(jar, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("fabric.mod.json");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("""
                {
                  "schemaVersion": 1,
                  "id": "sodium-extra",
                  "version": "0.9.6+mc26.2",
                  "provides": ["sodium-extra-alias"],
                  "depends": {
                    "sodium": "0.9.4+mc26.2",
                    "minecraft": "26.2"
                  },
                  "breaks": {
                    "iris": "<1.7.0"
                  },
                  "conflicts": {
                    "iris": "<1.8.0",
                    "other-mod": "*"
                  }
                }
                """);
            }

            var metadata = FabricModMetadata.TryRead(jar);

            Assert.NotNull(metadata);
            Assert.Equal("sodium-extra", metadata!.Id);
            Assert.Equal("0.9.6+mc26.2", metadata.Version);
            Assert.Contains("sodium-extra-alias", metadata.Provides);
            Assert.Equal(new[] { "0.9.4+mc26.2" }, metadata.Depends["sodium"]);
            Assert.Equal(new[] { "<1.7.0", "<1.8.0" }, metadata.Breaks["iris"]);
            Assert.Equal(new[] { "*" }, metadata.Breaks["other-mod"]);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Metadata_returns_null_for_non_mod_jar()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tmlauncher-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var jar = Path.Combine(dir, "empty.jar");
        try
        {
            using (ZipFile.Open(jar, ZipArchiveMode.Create))
            {
            }

            Assert.Null(FabricModMetadata.TryRead(jar));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
