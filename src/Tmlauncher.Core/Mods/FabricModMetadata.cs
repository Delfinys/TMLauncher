using System.IO.Compression;
using System.Text.Json;

namespace Tmlauncher.Core.Mods;

/// <summary>
/// Метаданные мода из <c>fabric.mod.json</c> внутри jar: id, версия,
/// зависимости (<c>depends</c>) и несовместимости (<c>breaks</c>/<c>conflicts</c>).
/// </summary>
public sealed class FabricModMetadata
{
    public string Id { get; private init; } = "";
    public string Version { get; private init; } = "";
    public IReadOnlyList<string> Provides { get; private init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Depends { get; private init; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Breaks { get; private init; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    public static FabricModMetadata Create(
        string id,
        string version,
        IEnumerable<string>? provides = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? depends = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? breaks = null)
    {
        return new FabricModMetadata
        {
            Id = id,
            Version = version,
            Provides = provides?.ToList() ?? new List<string>(),
            Depends = depends ?? new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase),
            Breaks = breaks ?? new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        };
    }

    /// <summary>Читает метаданные из jar; при любой ошибке возвращает null.</summary>
    public static FabricModMetadata? TryRead(string jarPath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(jarPath);
            var entry = archive.GetEntry("fabric.mod.json");
            if (entry is null)
                return null;

            using var stream = entry.Open();
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            var id = ReadString(root, "id");
            var version = ReadString(root, "version");
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(version))
                return null;

            var breaks = ReadVersionMap(root, "breaks");
            foreach (var (modId, predicates) in ReadVersionMap(root, "conflicts"))
            {
                if (breaks.TryGetValue(modId, out var existing))
                    breaks[modId] = existing.Concat(predicates).Distinct(StringComparer.Ordinal).ToList();
                else
                    breaks[modId] = predicates;
            }

            return new FabricModMetadata
            {
                Id = id,
                Version = version,
                Provides = ReadStringOrArray(root, "provides"),
                Depends = ReadVersionMap(root, "depends"),
                Breaks = breaks
            };
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static IReadOnlyList<string> ReadStringOrArray(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var value))
            return Array.Empty<string>();

        return ToStringList(value);
    }

    private static Dictionary<string, IReadOnlyList<string>> ReadVersionMap(JsonElement root, string propertyName)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty(propertyName, out var section) || section.ValueKind != JsonValueKind.Object)
            return map;

        foreach (var property in section.EnumerateObject())
        {
            var values = ToStringList(property.Value);
            if (values.Count > 0)
                map[property.Name] = values;
        }

        return map;
    }

    private static IReadOnlyList<string> ToStringList(JsonElement element)
    {
        var list = new List<string>();
        if (element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString();
            if (!string.IsNullOrWhiteSpace(text))
                list.Add(text);
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    continue;

                var text = item.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                    list.Add(text);
            }
        }

        return list;
    }
}
