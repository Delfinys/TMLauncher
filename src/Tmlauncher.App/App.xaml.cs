using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Tmlauncher.App.Services;
using Tmlauncher.App.ViewModels;
using Tmlauncher.Core.Auth;
using Tmlauncher.Core.Config;
using Tmlauncher.Core.Game;
using Tmlauncher.Core.Integrity;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Mods;
using Tmlauncher.Core.News;
using Tmlauncher.Core.Server;
using Tmlauncher.Core.Updates;

namespace Tmlauncher.App;

public partial class App : Application
{
    private ServiceProvider? _services;
    private bool _handlingException;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var services = new ServiceCollection();
        ConfigureServices(services);
        _services = services.BuildServiceProvider();

        var paths = _services.GetRequiredService<PathService>();
        paths.EnsureCreated();

        var log = _services.GetRequiredService<LauncherLog>();
        AttachExceptionHandlers(log);
        AttachBindingTrace(log);
        log.Info("=== Тихомирье.Рф — запуск лаунчера ===");
        log.Info($"Версия {UpdateService.CurrentVersion}; {Environment.OSVersion}; .NET {Environment.Version}; x64={Environment.Is64BitProcess}");

        try
        {
            var config = _services.GetRequiredService<ConfigService>();
            config.Load();
            _services.GetRequiredService<UiTexts>().Update(config.Config.Ui.Texts);
            ApplyBrandTheme();

            var window = _services.GetRequiredService<MainWindow>();
            MainWindow = window;
            _services.GetRequiredService<UiService>().MainWindow = window;
            window.Show();

            if (config.Config.Updates.CheckOnStartup &&
                _services.GetRequiredService<UpdateService>().IsEnabled &&
                _services.GetRequiredService<UpdateService>().CanRunInThisBuild)
            {
                _ = CheckUpdatesOnStartupAsync();
            }
        }
        catch (Exception ex)
        {
            log.Error("Не удалось запустить лаунчер", ex);
            MessageBox.Show(
                "Лаунчер не смог запуститься.\n\n" + ex.Message +
                $"\n\nПодробности в логе:\n{paths.LogDirectory}",
                "Тихомирье.Рф", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(_ => new PathService());
        services.AddSingleton(sp => new LauncherLog(sp.GetRequiredService<PathService>().LogDirectory));
        services.AddSingleton<ConfigService>();
        services.AddSingleton<ServerPingService>();
        services.AddSingleton<AuthService>();
        services.AddSingleton<ServerPasswordStore>();
        services.AddSingleton<ModrinthClient>();
        services.AddSingleton<NewsApiClient>();
        services.AddSingleton<ModManager>();
        services.AddSingleton<GameService>();
        services.AddSingleton<IntegrityService>();
        services.AddSingleton<UpdateService>();
        services.AddSingleton<UiService>();
        services.AddSingleton<UiTexts>();

        services.AddSingleton<ServerStatusViewModel>();
        services.AddSingleton<HomeViewModel>();
        services.AddSingleton<ModsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<ConsoleViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
    }

    /// <summary>Подставляет акценты из launcher.json в кисти темы.</summary>
    public void ApplyBrandTheme()
    {
        if (_services is null)
            return;

        var config = _services.GetRequiredService<ConfigService>().Config;
        ApplyAccent("AccentBrush", config.Brand.Accent, "#c58933");
        ApplyAccent("Accent2Brush", config.Brand.Accent2, "#b35431");
    }

    private void ApplyAccent(string key, string? hex, string fallback)
    {
        var color = ParseColor(hex, fallback);
        if (Resources[key] is SolidColorBrush { IsFrozen: false } brush)
        {
            brush.Color = color;
            return;
        }

        var replacement = new SolidColorBrush(color);
        replacement.Freeze();
        Resources[key] = replacement;
    }

    private static Color ParseColor(string? hex, string fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex))
                return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch
        {
            // некорректный цвет — используем запасной
        }

        return (Color)ColorConverter.ConvertFromString(fallback);
    }

    /// <summary>
    /// Ошибки биндингов WPF уходят в лог: иначе опечатка в XAML выглядит как
    /// пустая надпись и не оставляет следов.
    /// </summary>
    private static void AttachBindingTrace(LauncherLog log)
    {
        try
        {
            System.Diagnostics.PresentationTraceSources.Refresh();
            var source = System.Diagnostics.PresentationTraceSources.DataBindingSource;
            source.Switch.Level = System.Diagnostics.SourceLevels.Error;
            source.Listeners.Add(new LogTraceListener(log));
        }
        catch (Exception ex)
        {
            log.Warn($"Не удалось включить трассировку биндингов: {ex.Message}");
        }
    }

    private void AttachExceptionHandlers(LauncherLog log)    {
        DispatcherUnhandledException += (_, args) =>
        {
            log.Error("Необработанное исключение UI", args.Exception);
            args.Handled = true;

            if (_handlingException)
                return;

            _handlingException = true;
            try
            {
                MessageBox.Show(
                    "Произошла непредвиденная ошибка.\n\n" + args.Exception.Message +
                    $"\n\nПодробности в логе:\n{log.LogFile}",
                    "Тихомирье.Рф", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _handlingException = false;
            }
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                log.Error("Фатальная необработанная ошибка", ex);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            log.Error("Необработанная ошибка задачи", args.Exception);
            args.SetObserved();
        };
    }

    private async Task CheckUpdatesOnStartupAsync()
    {
        if (_services is null)
            return;

        var log = _services.GetRequiredService<LauncherLog>();
        try
        {
            var updates = _services.GetRequiredService<UpdateService>();
            var result = await updates.CheckAsync();
            if (!result.UpdateAvailable || result.Manifest is null)
                return;

            // Игра запущена — не меняем файлы под работающим клиентом,
            // обновление поставится при следующем запуске лаунчера.
            var game = _services.GetRequiredService<GameService>();
            if (game.IsGameRunning)
            {
                log.Info("Обновление отложено: игра запущена.");
                return;
            }

            log.Info($"Автообновление {result.CurrentVersion} → {result.LatestVersion}…");
            var main = _services.GetService<MainViewModel>();
            main?.SetUpdateStatus($"Обновление {result.LatestVersion}…");
            var prepared = await updates.PrepareAsync(result.Manifest);
            if (prepared is null)
            {
                main?.SetUpdateStatus(null);
                log.Warn("Автообновление: не удалось подготовить файлы, работаем на текущей версии.");
                return;
            }

            var start = new ProcessStartInfo(prepared.UpdaterPath, prepared.Arguments)
            {
                UseShellExecute = true,
                WorkingDirectory = prepared.CacheDirectory,
            };
            Process.Start(start);
            log.Info("Запущен апдейтер, лаунчер закрывается.");
            Shutdown();
        }
        catch (Exception ex)
        {
            log.Error("Автопроверка обновлений не удалась", ex);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _services?.GetService<LauncherLog>()?.Info("=== Выход ===");
        }
        catch
        {
            // ignore
        }

        _services?.Dispose();
        _services = null;
        base.OnExit(e);
    }
}
