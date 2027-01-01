using System.Text;
using System.Text.Json;
using Tmlauncher.Core.Json;
using Tmlauncher.Core.Models;

namespace Tmlauncher.Core.Logging;

/// <summary>
/// Простой файловый лог лаунчера + событие для консоли в UI.
/// Пишет в %APPDATA%\Tihomirye\logs\launcher-yyyyMMdd.log
/// </summary>
public sealed class LauncherLog : IDisposable
{
    private readonly object _gate = new();
    private readonly string _logFile;
    private StreamWriter? _writer;

    public event EventHandler<LogLine>? LineWritten;

    public LauncherLog(string logDirectory)
    {
        Directory.CreateDirectory(logDirectory);
        _logFile = Path.Combine(logDirectory, $"launcher-{DateTime.Now:yyyyMMdd}.log");
        try
        {
            _writer = new StreamWriter(new FileStream(_logFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Encoding.UTF8)
            {
                AutoFlush = true
            };
        }
        catch
        {
            _writer = null;
        }
    }

    public string LogFile => _logFile;

    public void Info(string message) => Write(LogLevel.Info, message);
    public void Warn(string message) => Write(LogLevel.Warn, message);
    public void Error(string message, Exception? ex = null) =>
        Write(LogLevel.Error, ex is null ? message : $"{message} :: {Describe(ex)}");

    /// <summary>
    /// Пишем всю цепочку InnerException: без неё сетевые ошибки вида
    /// «The SSL connection could not be established» бесполезны для диагностики.
    /// </summary>
    private static string Describe(Exception ex)
    {
        var builder = new StringBuilder();
        var depth = 0;
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (depth++ > 0)
                builder.Append(" <- ");
            builder.Append(current.GetType().Name).Append(": ").Append(current.Message);
        }
        return builder.ToString();
    }

    public void Write(LogLevel level, string message)
    {
        var line = new LogLine(DateTime.Now, level, message);
        lock (_gate)
        {
            try
            {
                _writer?.WriteLine($"[{line.Time:HH:mm:ss}] [{level.ToString().ToUpperInvariant()}] {message}");
            }
            catch
            {
                // лог не должен ронять лаунчер
            }
        }
        LineWritten?.Invoke(this, line);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }
}

public enum LogLevel
{
    Info,
    Warn,
    Error
}

public readonly record struct LogLine(DateTime Time, LogLevel Level, string Message)
{
    public string Display => $"[{Time:HH:mm:ss}] {Message}";

    public string ToJson() => JsonSerializer.Serialize(new { time = Time, level = Level.ToString(), message = Message }, AppJson.Compact);
}
