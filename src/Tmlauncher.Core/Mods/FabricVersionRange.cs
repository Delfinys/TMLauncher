using System.Globalization;

namespace Tmlauncher.Core.Mods;

/// <summary>
/// Предикат версии Fabric Loader: <c>&gt;=1.2 &lt;2</c>, <c>~1.2.3</c>, <c>^1</c>,
/// <c>0.9.x</c>, <c>*</c>. Пробелы означают логическое И; массив строк в
/// <c>fabric.mod.json</c> — логическое ИЛИ (проверяется вызывающим кодом).
/// </summary>
public sealed class FabricVersionRange
{
    private enum Op
    {
        Equal,
        GreaterEqual,
        Greater,
        LessEqual,
        Less,
        SameToNextMinor,
        SameToNextMajor
    }

    private readonly record struct Term(Op Operator, FabricVersion Reference);

    private readonly List<Term> _terms;

    private FabricVersionRange(List<Term> terms) => _terms = terms;

    public static FabricVersionRange Any { get; } = new(new List<Term>());

    public static FabricVersionRange? TryParse(string? predicate)
    {
        if (predicate is null)
            return null;

        var trimmed = predicate.Trim();
        if (trimmed.Length == 0 || trimmed == "*")
            return Any;

        var terms = new List<Term>();
        foreach (var token in trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (token == "*")
                continue;

            var rest = token;
            var op = Op.Equal;
            if (rest.StartsWith(">=", StringComparison.Ordinal))
            {
                op = Op.GreaterEqual;
                rest = rest[2..];
            }
            else if (rest.StartsWith("<=", StringComparison.Ordinal))
            {
                op = Op.LessEqual;
                rest = rest[2..];
            }
            else if (rest.StartsWith('>'))
            {
                op = Op.Greater;
                rest = rest[1..];
            }
            else if (rest.StartsWith('<'))
            {
                op = Op.Less;
                rest = rest[1..];
            }
            else if (rest.StartsWith('='))
            {
                op = Op.Equal;
                rest = rest[1..];
            }
            else if (rest.StartsWith('~'))
            {
                op = Op.SameToNextMinor;
                rest = rest[1..];
            }
            else if (rest.StartsWith('^'))
            {
                op = Op.SameToNextMajor;
                rest = rest[1..];
            }

            if (rest.Length == 0)
                return null;

            if (HasWildcard(rest))
            {
                if (op != Op.Equal || !TryParseWildcard(rest, terms))
                    return null;
                continue;
            }

            var version = FabricVersion.TryParse(rest);
            if (version is null)
                return null;
            if (!version.IsSemantic && op is Op.Greater or Op.Less)
                return null; // как Fabric: строгие границы требуют семантической версии

            terms.Add(new Term(op, version));
        }

        return terms.Count == 0 ? Any : new FabricVersionRange(terms);
    }

    public bool Matches(FabricVersion candidate)
    {
        foreach (var term in _terms)
        {
            if (!Matches(term, candidate))
                return false;
        }

        return true;
    }

    private static bool Matches(Term term, FabricVersion candidate)
    {
        var reference = term.Reference;
        if (candidate.IsSemantic && reference.IsSemantic)
        {
            var compare = candidate.CompareTo(reference);
            return term.Operator switch
            {
                Op.Equal => compare == 0,
                Op.GreaterEqual => compare >= 0,
                Op.Greater => compare > 0,
                Op.LessEqual => compare <= 0,
                Op.Less => compare < 0,
                Op.SameToNextMinor => compare >= 0
                                       && candidate.Component(0) == reference.Component(0)
                                       && candidate.Component(1) == reference.Component(1),
                Op.SameToNextMajor => compare >= 0
                                       && candidate.Component(0) == reference.Component(0),
                _ => false
            };
        }

        // Несемантические версии Fabric сравнивает только на равенство.
        return term.Operator is Op.Equal or Op.GreaterEqual or Op.LessEqual or Op.SameToNextMinor or Op.SameToNextMajor
               && string.Equals(candidate.Raw, reference.Raw, StringComparison.Ordinal);
    }

    private static bool HasWildcard(string token)
    {
        var end = token.IndexOfAny(new[] { '+', '-' });
        var core = end >= 0 ? token[..end] : token;
        foreach (var part in core.Split('.'))
        {
            if (part is "x" or "X" or "*")
                return true;
        }

        return false;
    }

    /// <summary>
    /// Повторяет преобразование Fabric: <c>1.x</c> → <c>^1-</c>, <c>0.9.x</c> → <c>~0.9-</c>,
    /// <c>a.b.c.x</c> → <c>&gt;=a.b.c- &lt;a.b.(c+1)-</c>. Пустой prerelease означает
    /// нижнюю границу серии, включающую и пререлизы.
    /// </summary>
    private static bool TryParseWildcard(string token, List<Term> terms)
    {
        var plus = token.IndexOf('+');
        var core = plus >= 0 ? token[..plus] : token;
        if (core.Contains('-'))
            return false;

        var parts = core.Split('.');
        var firstWildcard = -1;
        for (var i = 0; i < parts.Length; i++)
        {
            var isWildcard = parts[i] is "x" or "X" or "*";
            if (isWildcard)
            {
                if (firstWildcard < 0)
                    firstWildcard = i;
            }
            else if (firstWildcard >= 0)
            {
                return false; // wildcard в середине (1.x.2) запрещён
            }
        }

        if (firstWildcard <= 0)
            return false; // «x» без числовых компонентов Fabric не принимает

        var numbers = new int[firstWildcard];
        for (var i = 0; i < firstWildcard; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                return false;
        }

        var bound = FabricVersion.TryParse(string.Join('.', numbers) + "-");
        if (bound is null)
            return false;

        var componentCount = firstWildcard + 1; // как storeX в Fabric: хвост после первого wildcard отбрасывается
        if (componentCount <= 3)
        {
            terms.Add(new Term(componentCount == 2 ? Op.SameToNextMajor : Op.SameToNextMinor, bound));
            return true;
        }

        terms.Add(new Term(Op.GreaterEqual, bound));
        var upper = (int[])numbers.Clone();
        upper[^1]++;
        var upperBound = FabricVersion.TryParse(string.Join('.', upper) + "-");
        if (upperBound is null)
            return false;

        terms.Add(new Term(Op.Less, upperBound));
        return true;
    }
}
