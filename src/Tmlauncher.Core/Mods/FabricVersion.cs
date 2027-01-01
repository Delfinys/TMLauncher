using System.Globalization;

namespace Tmlauncher.Core.Mods;

/// <summary>
/// Версия по правилам Fabric Loader (<c>SemanticVersionImpl</c>): числовые
/// компоненты через точку, prerelease после <c>-</c>, build после <c>+</c>.
/// Build-метаданные в сравнении не участвуют; несемантические версии
/// сравниваются как строки.
/// </summary>
public sealed class FabricVersion : IComparable<FabricVersion>, IEquatable<FabricVersion>
{
    private readonly int[] _components;
    private readonly string? _prerelease;
    private readonly bool _semantic;

    private FabricVersion(string raw, int[] components, string? prerelease, bool semantic)
    {
        Raw = raw;
        _components = components;
        _prerelease = prerelease;
        _semantic = semantic;
    }

    public string Raw { get; }

    public bool IsSemantic => _semantic;

    /// <summary>Компонент версии; отсутствующие компоненты считаются нулём.</summary>
    public int Component(int index)
    {
        if (!_semantic || index < 0 || index >= _components.Length)
            return 0;
        return _components[index];
    }

    public static FabricVersion Parse(string raw) =>
        TryParse(raw) ?? throw new FormatException($"Некорректная версия: {raw}");

    /// <summary>
    /// Разбирает версию. Несемантические строки (например, «fabric-26.2-2.2.1»)
    /// не считаются ошибкой — они сравниваются как строки.
    /// </summary>
    public static FabricVersion? TryParse(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return null;

        var core = raw;
        var plus = core.IndexOf('+');
        if (plus >= 0)
            core = core[..plus];

        string? prerelease = null;
        var dash = core.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = core[(dash + 1)..];
            core = core[..dash];
            if (!IsValidPrerelease(prerelease))
                return new FabricVersion(raw, Array.Empty<int>(), null, false);
        }

        if (core.Length == 0 || core.StartsWith('.') || core.EndsWith('.'))
            return new FabricVersion(raw, Array.Empty<int>(), null, false);

        var parts = core.Split('.');
        var components = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out components[i]))
                return new FabricVersion(raw, Array.Empty<int>(), null, false);
        }

        return new FabricVersion(raw, components, prerelease, true);
    }

    public int CompareTo(FabricVersion? other)
    {
        if (other is null)
            return 1;

        if (!_semantic || !other._semantic)
            return string.CompareOrdinal(Raw, other.Raw);

        var count = Math.Max(_components.Length, other._components.Length);
        for (var i = 0; i < count; i++)
        {
            var compare = Component(i).CompareTo(other.Component(i));
            if (compare != 0)
                return compare;
        }

        var hasA = _prerelease is not null;
        var hasB = other._prerelease is not null;
        if (!hasA && !hasB)
            return 0;

        if (hasA && !hasB)
            return -1;
        if (!hasA)
            return 1;

        var aParts = _prerelease!.Length == 0 ? Array.Empty<string>() : _prerelease.Split('.');
        var bParts = other._prerelease!.Length == 0 ? Array.Empty<string>() : other._prerelease.Split('.');
        var common = Math.Min(aParts.Length, bParts.Length);
        for (var i = 0; i < common; i++)
        {
            var aNumeric = IsUnsignedInteger(aParts[i]);
            var bNumeric = IsUnsignedInteger(bParts[i]);
            int compare;
            if (aNumeric && bNumeric)
            {
                // В Fabric числовые идентификаторы prerelease сравниваются по длине, затем лексикографически.
                compare = aParts[i].Length.CompareTo(bParts[i].Length);
                if (compare == 0)
                    compare = string.CompareOrdinal(aParts[i], bParts[i]);
            }
            else if (aNumeric)
            {
                compare = -1;
            }
            else if (bNumeric)
            {
                compare = 1;
            }
            else
            {
                compare = string.CompareOrdinal(aParts[i], bParts[i]);
            }

            if (compare != 0)
                return compare;
        }

        return aParts.Length.CompareTo(bParts.Length);
    }

    public bool Equals(FabricVersion? other) => other is not null && CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is FabricVersion other && Equals(other);

    public override int GetHashCode()
    {
        if (!_semantic)
            return StringComparer.Ordinal.GetHashCode(Raw);

        var hash = new HashCode();
        // 1 и 1.0.0 сравниваются равными — хвостовые нули не должны менять хеш.
        var significant = _components.Length;
        while (significant > 0 && _components[significant - 1] == 0)
            significant--;
        for (var i = 0; i < significant; i++)
            hash.Add(_components[i]);
        hash.Add(_prerelease is null ? 0 : StringComparer.Ordinal.GetHashCode(_prerelease));
        return hash.ToHashCode();
    }

    public override string ToString() => Raw;

    private static bool IsValidPrerelease(string prerelease)
    {
        if (prerelease.Length == 0)
            return true;

        foreach (var part in prerelease.Split('.'))
        {
            if (part.Length == 0)
                return false;

            foreach (var ch in part)
            {
                if (!(char.IsAsciiLetterOrDigit(ch) || ch == '-'))
                    return false;
            }
        }

        return true;
    }

    private static bool IsUnsignedInteger(string value)
    {
        if (value.Length == 0)
            return false;
        if (value.Length > 1 && value[0] == '0')
            return false;

        foreach (var ch in value)
        {
            if (ch is < '0' or > '9')
                return false;
        }

        return true;
    }
}
