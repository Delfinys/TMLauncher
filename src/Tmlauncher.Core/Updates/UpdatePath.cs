namespace Tmlauncher.Core.Updates;

/// <summary>
/// Проверка путей и имён файлов обновления.
/// Манифест приходит из сети, поэтому путь внутри архива/кэша не может быть
/// абсолютным, содержать «..», двоеточие или обратный слэш-выход за папку.
/// </summary>
public static class UpdatePath
{
    /// <summary>
    /// Приводит путь из манифеста к безопасному относительному виду.
    /// Возвращает false, если путь недопустим.
    /// </summary>
    public static bool TryNormalizeRelative(string? relativePath, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(relativePath))
            return false;

        var path = relativePath.Trim().Replace('\\', '/');
        if (path.StartsWith('/') || path.StartsWith('~'))
            return false;

        if (path.Length >= 2 && path[1] == ':')
            return false;

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return false;

        foreach (var part in parts)
        {
            if (part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return false;
        }

        normalized = string.Join('/', parts);
        return true;
    }

    /// <summary>
    /// Проверяет, что итоговый путь лежит внутри корневой папки.
    /// Сравнение без учёта регистра (Windows) и с разделителем в конце,
    /// чтобы «C:\install2» не считался подпапкой «C:\install».
    /// </summary>
    public static bool IsWithin(string root, string candidate)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidateFull = Path.GetFullPath(candidate);

        if (string.Equals(rootFull, candidateFull, StringComparison.OrdinalIgnoreCase))
            return true;

        return candidateFull.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
