using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Models;

namespace Tmlauncher.Core.Server;

/// <summary>
/// Пинг Minecraft-сервера по протоколу Server List Ping (1.7+).
/// Без внешних библиотек: handshake + status request.
/// </summary>
public sealed class ServerPingService
{
    private readonly LauncherLog _log;

    public ServerPingService(LauncherLog log) => _log = log;

    public async Task<ServerStatus> PingAsync(string host, int port, int protocolVersion = 776, int timeoutMs = 5000, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);

            await client.ConnectAsync(host, port, cts.Token);
            sw.Stop();

            await using var stream = client.GetStream();
            stream.ReadTimeout = timeoutMs;
            stream.WriteTimeout = timeoutMs;

            await WriteHandshakeAsync(stream, host, port, protocolVersion, cts.Token);
            // Status request — самостоятельный пакет: длина 1, packet id 0.
            await stream.WriteAsync(new byte[] { 0x01, 0x00 }, cts.Token);
            await stream.FlushAsync(cts.Token);

            var packetLength = await ReadVarIntAsync(stream, cts.Token);
            if (packetLength <= 0)
                throw new InvalidDataException("Пустой ответ сервера.");

            var packetId = await ReadVarIntAsync(stream, cts.Token);
            if (packetId != 0)
                throw new InvalidDataException($"Неожиданный packet id: {packetId}");

            var jsonLength = await ReadVarIntAsync(stream, cts.Token);
            var buffer = new byte[jsonLength];
            await ReadExactAsync(stream, buffer, cts.Token);

            return ParseStatus(buffer, sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            _log.Warn($"Пинг {host}:{port} не удался: {ex.Message}");
            return new ServerStatus { Online = false, Error = ex.Message };
        }
    }

    private static async Task WriteHandshakeAsync(Stream stream, string host, int port, int protocol, CancellationToken ct)
    {
        using var payload = new MemoryStream();
        WriteVarInt(payload, 0x00);              // packet id: handshake
        WriteVarInt(payload, protocol);          // protocol version
        WriteString(payload, host);              // server address
        payload.WriteByte((byte)((port >> 8) & 0xFF));
        payload.WriteByte((byte)(port & 0xFF));
        WriteVarInt(payload, 0x01);              // next state: status

        await WriteVarIntAsync(stream, (int)payload.Length, ct);
        await stream.WriteAsync(payload.ToArray(), ct);
    }

    private static ServerStatus ParseStatus(byte[] jsonBytes, long latency)
    {
        using var doc = JsonDocument.Parse(jsonBytes);
        var root = doc.RootElement;

        var status = new ServerStatus
        {
            Online = true,
            LatencyMs = (int)latency,
        };

        if (root.TryGetProperty("version", out var version))
        {
            if (version.TryGetProperty("name", out var name))
                status.VersionName = name.GetString() ?? "";
            if (version.TryGetProperty("protocol", out var proto) && proto.TryGetInt32(out var p))
                status.Protocol = p;
        }

        if (root.TryGetProperty("players", out var players))
        {
            if (players.TryGetProperty("online", out var online) && online.TryGetInt32(out var o))
                status.PlayersOnline = o;
            if (players.TryGetProperty("max", out var max) && max.TryGetInt32(out var m))
                status.PlayersMax = m;
        }

        if (root.TryGetProperty("description", out var description))
            status.Motd = FlattenMotd(description);

        if (root.TryGetProperty("favicon", out var icon))
            status.IconDataUri = icon.GetString();

        return status;
    }

    /// <summary>Склеивает текстовые компоненты MOTD в плоскую строку без §-кодов.</summary>
    public static string FlattenMotd(JsonElement description)
    {
        var sb = new StringBuilder();
        AppendMotd(description, sb);
        return sb.ToString().Trim();
    }

    private static void AppendMotd(JsonElement element, StringBuilder sb)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                sb.Append(StripColors(element.GetString()));
                break;
            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                    AppendMotd(child, sb);
                break;
            case JsonValueKind.Object:
                if (element.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                    sb.Append(StripColors(text.GetString()));
                if (element.TryGetProperty("extra", out var extra))
                    AppendMotd(extra, sb);
                break;
        }
    }

    private static string StripColors(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '§' && i + 1 < value.Length)
            {
                i++;
                continue;
            }
            sb.Append(value[i]);
        }
        return sb.ToString();
    }

    // --- VarInt helpers ---

    private static void WriteVarInt(Stream stream, int value)
    {
        var v = (uint)value;
        while (v >= 0x80)
        {
            stream.WriteByte((byte)(v | 0x80));
            v >>= 7;
        }
        stream.WriteByte((byte)v);
    }

    private static async Task WriteVarIntAsync(Stream stream, int value, CancellationToken ct)
    {
        using var ms = new MemoryStream(5);
        WriteVarInt(ms, value);
        await stream.WriteAsync(ms.ToArray(), ct);
    }

    private static void WriteString(Stream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteVarInt(stream, bytes.Length);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static async Task<int> ReadVarIntAsync(Stream stream, CancellationToken ct)
    {
        var numRead = 0;
        var result = 0;
        byte read;
        do
        {
            var buffer = new byte[1];
            var n = await stream.ReadAsync(buffer, ct);
            if (n == 0)
                throw new EndOfStreamException("Сервер закрыл соединение.");
            read = buffer[0];
            result |= (read & 0x7F) << (7 * numRead);
            numRead++;
            if (numRead > 5)
                throw new InvalidDataException("VarInt слишком длинный.");
        } while ((read & 0x80) != 0);

        return result;
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), ct);
            if (read == 0)
                throw new EndOfStreamException("Сервер закрыл соединение.");
            offset += read;
        }
    }
}
