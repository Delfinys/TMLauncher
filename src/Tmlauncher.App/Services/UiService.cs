using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tmlauncher.App.Views;
using Tmlauncher.Core.Config;
using Tmlauncher.Core.Logging;

namespace Tmlauncher.App.Services;

public sealed record DeviceCodePrompt(string UserCode, string VerificationUrl, string Message);

/// <summary>
/// Обёртка над UI-действиями: диалоги, ссылки, буфер обмена, загрузка брендовых картинок.
/// Все методы безопасны для вызова из фоновых потоков — маршалинг делается внутри.
/// </summary>
public sealed class UiService
{
    private readonly PathService _paths;
    private readonly LauncherLog _log;

    public UiService(PathService paths, LauncherLog log)
    {
        _paths = paths;
        _log = log;
    }

    public Window? MainWindow { get; set; }

    private static Window? Owner => Application.Current?.MainWindow;

    public bool Confirm(string title, string message) => Invoke(() =>
        MessageBox.Show(Owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes);

    public void Info(string title, string message) => Invoke(() =>
        MessageBox.Show(Owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information));

    public void Error(string title, string message) => Invoke(() =>
        MessageBox.Show(Owner, message, title, MessageBoxButton.OK, MessageBoxImage.Error));

    public void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            _log.Warn($"Ссылка отклонена: {url}");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.Error("Не удалось открыть ссылку", ex);
        }
    }

    public void OpenPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else
            {
                Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            _log.Error($"Не удалось открыть путь: {path}", ex);
        }
    }

    public void Copy(string? text, string? toastTitle = null)
    {
        if (string.IsNullOrEmpty(text))
            return;

        Invoke(() =>
        {
            try
            {
                Clipboard.SetText(text);
                if (!string.IsNullOrWhiteSpace(toastTitle))
                    Info(toastTitle, text);
            }
            catch (Exception ex)
            {
                _log.Warn($"Буфер обмена недоступен: {ex.Message}");
            }
            return true;
        });
    }

    /// <summary>
    /// Загружает картинку из pack://, http(s), абсолютного пути или пути относительно данных лаунчера.
    /// </summary>
    public ImageSource? LoadImage(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return null;

        try
        {
            if (source.StartsWith("pack:", StringComparison.OrdinalIgnoreCase))
                return LoadBitmap(new Uri(source, UriKind.Absolute), freeze: true);

            if (Uri.TryCreate(source, UriKind.Absolute, out var absolute) &&
                (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
            {
                // Не блокируем UI: WPF сам подгрузит картинку из сети.
                return LoadBitmap(absolute, freeze: false);
            }

            var path = Path.IsPathRooted(source)
                ? source
                : Path.Combine(_paths.AppDataDirectory, source);

            if (!File.Exists(path) && !Path.IsPathRooted(source))
                path = Path.Combine(_paths.BaseDirectory, source);

            if (!File.Exists(path))
            {
                _log.Warn($"Картинка не найдена: {source}");
                return null;
            }

            using var stream = File.OpenRead(path);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex)
        {
            _log.Warn($"Не удалось загрузить картинку {source}: {ex.Message}");
            return null;
        }
    }

    private static BitmapImage LoadBitmap(Uri uri, bool freeze)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.UriSource = uri;
        if (freeze)
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.EndInit();
        if (freeze)
            bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Немодальное окно с кодом устройства. Возвращает окно, чтобы закрыть его после входа.</summary>
    public DeviceCodeWindow? ShowDeviceCode(DeviceCodePrompt prompt)
    {
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            return dispatcher.Invoke(() => ShowDeviceCode(prompt));

        var window = new DeviceCodeWindow(prompt)
        {
            Owner = MainWindow ?? Owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        window.Show();
        return window;
    }

    private static void Invoke(Action action) => Invoke(() => { action(); return true; });

    private static T Invoke<T>(Func<T> action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            return action();
        return dispatcher.Invoke(action);
    }
}
