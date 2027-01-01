using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Tmlauncher.App.Services;
using Tmlauncher.Core.Config;
using Tmlauncher.Core.Game;
using Tmlauncher.Core.Integrity;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Updates;

namespace Tmlauncher.App.ViewModels;

/// <summary>Настройки игрока + обслуживание клиента и лаунчера.</summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly ConfigService _config;
    private readonly PathService _paths;
    private readonly GameService _game;
    private readonly IntegrityService _integrity;
    private readonly UpdateService _updates;
    private readonly LauncherLog _log;
    private readonly UiService _ui;

    public SettingsViewModel(
        ConfigService config,
        PathService paths,
        GameService game,
        IntegrityService integrity,
        UpdateService updates,
        LauncherLog log,
        UiService ui)
    {
        _config = config;
        _paths = paths;
        _game = game;
        _integrity = integrity;
        _updates = updates;
        _log = log;
        _ui = ui;

        ReloadFromConfig();
    }

    public int RamMin => 2048;
    public int RamMax => 16384;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    private bool _isBusy;

    public bool IsNotBusy => !IsBusy;

    [ObservableProperty] private int _ramMb = 4096;
    [ObservableProperty] private string _ramText = "4 ГБ";
    [ObservableProperty] private string _javaPath = "auto";
    [ObservableProperty] private bool _closeOnLaunch;
    [ObservableProperty] private bool _rememberUsername;
    [ObservableProperty] private bool _autoConnect;
    [ObservableProperty] private bool _autoInstallMods;
    [ObservableProperty] private bool _strictIntegrity;
    [ObservableProperty] private bool _removeUnlisted;

    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _gameInfoText = "";
    [ObservableProperty] private string _gameDirPath = "";
    [ObservableProperty] private string _configPath = "";
    [ObservableProperty] private string _appDataPath = "";
    [ObservableProperty] private string _logsPath = "";
    [ObservableProperty] private string _launcherVersionText = "";
    [ObservableProperty] private string _siteUrl = "";

    partial void OnRamMbChanged(int value) => RamText = $"{value / 1024.0:0.#} ГБ";

    public void ReloadFromConfig()
    {
        var cfg = _config.Config;
        var user = _config.User;

        RamMb = user.RamMb ?? cfg.Game.RamMb;
        JavaPath = user.JavaPath ?? cfg.Game.JavaPath;
        CloseOnLaunch = user.CloseOnLaunch;
        RememberUsername = user.RememberUsername;

        AutoConnect = cfg.Server.AutoConnect;
        AutoInstallMods = cfg.Game.AutoInstallMods;
        StrictIntegrity = cfg.Mods.StrictIntegrity;
        RemoveUnlisted = cfg.Mods.RemoveUnlisted;

        GameInfoText = cfg.Game.Loader == "fabric"
            ? $"Minecraft {cfg.Game.Version} • Fabric {cfg.Game.LoaderVersion} • Java 25"
            : $"Minecraft {cfg.Game.Version} • Vanilla • Java 25";
        GameDirPath = _config.ResolveGameDirectory();
        ConfigPath = _config.ConfigPath;
        AppDataPath = _paths.AppDataDirectory;
        LogsPath = _paths.LogDirectory;
        LauncherVersionText = UpdateService.CurrentVersion;
        SiteUrl = cfg.Social.Site;

        StatusText = "";
    }

    [RelayCommand]
    private void Save()
    {
        var user = _config.User;
        user.RamMb = RamMb;
        user.JavaPath = string.IsNullOrWhiteSpace(JavaPath) ||
                        string.Equals(JavaPath, "auto", StringComparison.OrdinalIgnoreCase)
            ? null
            : JavaPath.Trim();
        user.CloseOnLaunch = CloseOnLaunch;
        user.RememberUsername = RememberUsername;

        var cfg = _config.Config;
        cfg.Server.AutoConnect = AutoConnect;
        cfg.Game.AutoInstallMods = AutoInstallMods;
        cfg.Mods.StrictIntegrity = StrictIntegrity;
        cfg.Mods.RemoveUnlisted = RemoveUnlisted;

        _config.SaveUser();
        _config.SaveConfig();
        StatusText = "Настройки сохранены.";
        _log.Info("Пользовательские настройки сохранены.");
    }

    [RelayCommand]
    private void SelectJava()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите javaw.exe",
            Filter = "Java (javaw.exe)|javaw.exe|Java (java.exe)|java.exe|Все exe|*.exe",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true)
        {
            JavaPath = dialog.FileName;
            StatusText = "Путь к Java выбран. Не забудьте сохранить.";
        }
    }

    [RelayCommand]
    private void ResetJava()
    {
        JavaPath = "auto";
        StatusText = "Java будет выбрана автоматически (CmlLib скачает нужную).";
    }

    [RelayCommand]
    private void OpenUrl(string? url) => _ui.OpenUrl(url);

    [RelayCommand]
    private void OpenConfig() => _ui.OpenPath(_config.ConfigPath);    [RelayCommand]
    private void OpenGameFolder() => _ui.OpenPath(_config.ResolveGameDirectory());

    [RelayCommand]
    private void OpenLogs() => _ui.OpenPath(_paths.LogDirectory);

    [RelayCommand]
    private void OpenBrandFolder() => _ui.OpenPath(_paths.BrandDirectory);

    [RelayCommand]
    private void ReloadConfig()
    {
        _config.Reload();
        ReloadFromConfig();
        StatusText = "launcher.json перечитан с диска.";
    }

    [RelayCommand]
    private async Task VerifyAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        StatusText = "Проверяю целостность сборки…";
        try
        {
            var report = await _integrity.VerifyAsync();
            StatusText = report.Summary;

            var details = new List<string> { report.Summary };
            if (report.Missing.Count > 0)
                details.Add("Отсутствуют: " + string.Join(", ", report.Missing));
            if (report.Modified.Count > 0)
                details.Add("Изменены: " + string.Join(", ", report.Modified));
            if (report.Unknown.Count > 0)
                details.Add("Лишние: " + string.Join(", ", report.Unknown));
            if (!string.IsNullOrWhiteSpace(report.ModsHash))
                details.Add($"modsHash: {report.ModsHash[..Math.Min(24, report.ModsHash.Length)]}…");

            _ui.Info("Целостность сборки", string.Join("\n", details));
        }
        catch (Exception ex)
        {
            _log.Error("Проверка целостности не удалась", ex);
            StatusText = "Ошибка: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task CheckUpdatesAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        StatusText = "Проверяю обновления…";
        try
        {
            if (!_updates.CanRunInThisBuild)
            {
                StatusText = "Автообновление доступно только в релизной сборке.";
                _ui.Info("Обновления", StatusText);
                return;
            }

            var result = await _updates.CheckAsync();
            if (!string.IsNullOrWhiteSpace(result.Error))
            {
                StatusText = result.Error;
                _ui.Info("Обновления", result.Error);
                return;
            }

            if (!result.UpdateAvailable || result.Manifest is null)
            {
                StatusText = $"Установлена последняя версия: {result.CurrentVersion}.";
                _ui.Info("Обновления", StatusText);
                return;
            }

            StatusText = $"Устанавливаю версию {result.LatestVersion}…";
            var prepared = await _updates.PrepareAsync(result.Manifest);
            if (prepared is null)
            {
                StatusText = "Не удалось скачать обновление.";
                _ui.Error("Обновление", "Не удалось скачать файлы обновления. Подробности в логе.");
                return;
            }

            Process.Start(new ProcessStartInfo(prepared.UpdaterPath, prepared.Arguments)
            {
                UseShellExecute = true,
                WorkingDirectory = prepared.CacheDirectory,
            });
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            _log.Error("Проверка обновлений не удалась", ex);
            StatusText = "Ошибка: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
