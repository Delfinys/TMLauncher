using System.Diagnostics;
using Tmlauncher.Core.Logging;

namespace Tmlauncher.App.Services;

/// <summary>
/// Пишет ошибки WPF-биндингов в лог лаунчера. Без него кривой путь в XAML
/// молча показывает пустое место, и причину не найти.
/// </summary>
internal sealed class LogTraceListener : TraceListener
{
    private readonly LauncherLog _log;

    public LogTraceListener(LauncherLog log) => _log = log;

    public override void Write(string? message)
    {
        // WPF пишет ошибку через WriteLine, частичный Write не нужен.
    }

    public override void WriteLine(string? message)
    {
        if (!string.IsNullOrWhiteSpace(message))
            _log.Warn($"[binding] {message}");
    }
}
