using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tmlauncher.App.Services;
using Tmlauncher.Core.Logging;

namespace Tmlauncher.App.ViewModels;

/// <summary>Живой лог лаунчера и игры.</summary>
public partial class ConsoleViewModel : ObservableObject, IDisposable
{
    private const int MaxLines = 2000;

    private readonly LauncherLog _log;
    private readonly UiService _ui;

    public ConsoleViewModel(LauncherLog log, UiService ui)
    {
        _log = log;
        _ui = ui;
        _log.LineWritten += OnLineWritten;

        foreach (var line in ReadTail(300))
            Lines.Add(line);

        HasLines = Lines.Count > 0;
    }

    public ObservableCollection<LogLine> Lines { get; } = new();

    [ObservableProperty] private bool _autoScroll = true;
    [ObservableProperty] private bool _hasLines;

    public string LogFilePath => _log.LogFile;

    private void OnLineWritten(object? sender, LogLine line)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            Add(line);
        else
            dispatcher.BeginInvoke(() => Add(line));
    }

    private void Add(LogLine line)
    {
        Lines.Add(line);
        while (Lines.Count > MaxLines)
            Lines.RemoveAt(0);
        HasLines = true;
    }

    [RelayCommand]
    private void Clear()
    {
        Lines.Clear();
        HasLines = false;
        _log.Info("Консоль очищена (файл лога сохранён).");
    }

    [RelayCommand]
    private void Copy()
    {
        var text = string.Join(Environment.NewLine,
            Lines.Select(l => $"[{l.Time:yyyy-MM-dd HH:mm:ss}] [{l.Level.ToString().ToUpperInvariant()}] {l.Message}"));
        _ui.Copy(text, "Лог скопирован");
    }

    [RelayCommand]
    private void OpenLog() => _ui.OpenPath(_log.LogFile);

    private IEnumerable<LogLine> ReadTail(int count)
    {
        try
        {
            if (!File.Exists(_log.LogFile))
                return Array.Empty<LogLine>();

            var lines = File.ReadLines(_log.LogFile).TakeLast(count);
            var result = new List<LogLine>();
            foreach (var raw in lines)
            {
                // Формат: [HH:mm:ss] [LEVEL] message
                if (raw.Length < 12 || raw[0] != '[')
                    continue;

                var close = raw.IndexOf(']');
                if (close < 0)
                    continue;

                var timeText = raw[1..close];
                var rest = raw[(close + 1)..].TrimStart();
                var level = LogLevel.Info;
                if (rest.StartsWith("[WARN]", StringComparison.Ordinal)) level = LogLevel.Warn;
                else if (rest.StartsWith("[ERROR]", StringComparison.Ordinal)) level = LogLevel.Error;

                var message = rest.StartsWith('[') && rest.Contains(']')
                    ? rest[(rest.IndexOf(']') + 1)..].TrimStart()
                    : rest;

                if (TimeSpan.TryParse(timeText, out var time))
                {
                    var date = DateTime.Today.Add(time);
                    result.Add(new LogLine(date, level, message));
                }
            }
            return result;
        }
        catch
        {
            return Array.Empty<LogLine>();
        }
    }

    public void Dispose() => _log.LineWritten -= OnLineWritten;
}
