using System.Globalization;
using Tmlauncher.Core.Logging;

namespace Tmlauncher.Core.Minecraft;

/// <summary>
/// Поддержка списка серверов Minecraft (`servers.dat`): лаунчер сам добавляет
/// сервер «Тихомирье» и снимает с него флаг `hidden`, чтобы он был виден в
/// меню «Сетевая игра → Список серверов». Чужие записи не удаляются.
/// </summary>
public static class ServerList
{
    public static string ResolvePath(string gameDirectory) =>
        Path.Combine(gameDirectory, "servers.dat");

    /// <summary>
    /// Добавляет или обновляет запись сервера. Возвращает true, если файл изменён.
    /// </summary>
    public static bool EnsureServer(
        string gameDirectory,
        string displayName,
        string address,
        LauncherLog log)
    {
        var path = ResolvePath(gameDirectory);
        try
        {
            var root = File.Exists(path) ? NbtFile.Read(path) : new NbtCompound();
            var servers = root.Get<NbtList>("servers");
            if (servers is null)
            {
                servers = new NbtList { Name = "servers", ElementType = NbtType.Compound };
                root.Children.Add(servers);
            }

            var wantedHost = NormalizeHost(address);
            var entry = servers.Items
                .OfType<NbtCompound>()
                .FirstOrDefault(c =>
                {
                    var ip = c.Get<NbtString>("ip")?.Value;
                    return !string.IsNullOrWhiteSpace(ip) &&
                           string.Equals(NormalizeHost(ip), wantedHost, StringComparison.Ordinal);
                });

            var changed = false;
            if (entry is null)
            {
                entry = new NbtCompound();
                entry.Children.Add(new NbtString { Name = "name", Value = displayName });
                entry.Children.Add(new NbtString { Name = "ip", Value = address });
                servers.Items.Add(entry);
                changed = true;
            }
            else
            {
                changed |= SetString(entry, "name", displayName);
                changed |= SetString(entry, "ip", address);
            }

            // hidden=1 скрывает запись из списка; убираем тег совсем.
            if (entry.Get("hidden") is not null)
            {
                entry.Remove("hidden");
                changed = true;
            }

            if (!changed)
                return false;

            Directory.CreateDirectory(gameDirectory);
            var temp = path + ".tmp";
            try
            {
                NbtFile.Write(temp, root);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }

            log.Info($"Сервер «{displayName}» добавлен в список серверов Minecraft ({address}).");
            return true;
        }
        catch (Exception ex)
        {
            log.Warn($"Не удалось обновить список серверов Minecraft: {ex.Message}");
            return false;
        }
    }

    private static bool SetString(NbtCompound compound, string name, string value)
    {
        var tag = compound.Get<NbtString>(name);
        if (tag is not null)
        {
            if (string.Equals(tag.Value, value, StringComparison.Ordinal))
                return false;

            tag.Value = value;
            return true;
        }

        compound.Children.Add(new NbtString { Name = name, Value = value });
        return true;
    }

    /// <summary>
    /// Приводит адрес к сравнимому виду: убирает порт и завершающую точку,
    /// переводит IDN в punycode и нижний регистр.
    /// </summary>
    private static string NormalizeHost(string address)
    {
        var host = address.Trim();

        // IPv6 в квадратных скобках: [::1]:25565
        if (host.StartsWith('['))
        {
            var end = host.IndexOf(']');
            if (end > 0)
                host = host[1..end];
        }
        else
        {
            var lastColon = host.LastIndexOf(':');
            if (lastColon > 0 && host.IndexOf(':') == lastColon)
                host = host[..lastColon];
        }

        host = host.TrimEnd('.');
        try
        {
            host = new IdnMapping().GetAscii(host);
        }
        catch (ArgumentException)
        {
            // Уже ASCII или невалидный IDN — сравниваем как есть.
        }

        return host.ToLowerInvariant();
    }
}
