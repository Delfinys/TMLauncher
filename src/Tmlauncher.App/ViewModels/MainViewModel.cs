using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tmlauncher.App.Services;
using Tmlauncher.Core.Config;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Server;
using Tmlauncher.Core.Updates;

namespace Tmlauncher.App.ViewModels;

public sealed partial class NavItem : ObservableObject
{
    [ObservableProperty] private string _title = "";
    public required string Glyph { get; init; }
    public required object Page { get; init; }
}

public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly ConfigService _config;
    private readonly LauncherLog _log;
    private readonly UiService _ui;
    private readonly UiTexts _texts;
    private readonly DispatcherTimer _timer;

    public MainViewModel(
        ConfigService config,
        LauncherLog log,
        UiService ui,
        UiTexts texts,
        HomeViewModel home,
        ModsViewModel mods,
        SettingsViewModel settings,
        ConsoleViewModel console,
        ServerStatusViewModel server)
    {
        _config = config;
        _log = log;
        _ui = ui;
        _texts = texts;

        Home = home;
        Mods = mods;
        Settings = settings;
        Console = console;
        Server = server;

        NavItems = new ObservableCollection<NavItem>
        {
            new() { Title = texts.NavHome, Glyph = "\uE80F", Page = home },
            new() { Title = texts.NavMods, Glyph = "\uE74C", Page = mods },
            new() { Title = texts.NavSettings, Glyph = "\uE713", Page = settings },
            new() { Title = texts.NavConsole, Glyph = "\uE756", Page = console }
        };

        _selectedNav = NavItems[0];
        _currentPage = Home;
        _currentPageTitle = NavItems[0].Title;
        _versionText = config.Config.Brand.Version is { Length: > 0 } brandVersion
            ? brandVersion
            : UpdateService.CurrentVersion;

        Server.DisplayAddress = config.Config.Server.DisplayAddress;
        RefreshBrandImages();

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(Math.Max(15, config.Config.Server.PingIntervalSeconds))
        };
        _timer.Tick += async (_, _) => await Server.RefreshAsync();

        if (config.Config.Server.ShowStatus)
        {
            _timer.Start();
            _ = Server.RefreshAsync();
        }

        _config.ConfigReloaded += OnConfigReloaded;
    }

    public HomeViewModel Home { get; }
    public ModsViewModel Mods { get; }
    public SettingsViewModel Settings { get; }
    public ConsoleViewModel Console { get; }
    public ServerStatusViewModel Server { get; }
    public ObservableCollection<NavItem> NavItems { get; }

    [ObservableProperty] private NavItem _selectedNav = null!;
    [ObservableProperty] private object _currentPage = null!;
    [ObservableProperty] private string _currentPageTitle = "";
    [ObservableProperty] private string _versionText = "1.0.0";
    [ObservableProperty] private string? _updateStatusText;
    [ObservableProperty] private bool _isUpdateStatusVisible;
    [ObservableProperty] private ImageSource? _backgroundSource;
    [ObservableProperty] private ImageSource? _logoSource;

    partial void OnSelectedNavChanged(NavItem value)
    {
        CurrentPage = value.Page;
        CurrentPageTitle = value.Title;
    }

    public string WindowTitle => $"{BrandName} — {BrandTagline}";
    public string BrandName => _config.Config.Brand.Name;
    public string BrandTagline => _config.Config.Brand.Tagline;

    public string SocialDiscord => _config.Config.Social.Discord;
    public string SocialTelegram => _config.Config.Social.Telegram;
    public string SocialMax => _config.Config.Social.Max;
    public string SocialSite => _config.Config.Social.Site;
    public string ServerAddress => _config.Config.Server.DisplayAddress;
    public string GameSummary => _config.Config.Game.Loader == "fabric"
        ? $"MC {_config.Config.Game.Version} • Fabric {_config.Config.Game.LoaderVersion}"
        : $"MC {_config.Config.Game.Version}";

    [RelayCommand]
    private void GoHome() => SelectedNav = NavItems[0];

    [RelayCommand]
    private void OpenUrl(string? url) => _ui.OpenUrl(url);

    [RelayCommand]
    private void CopyServerAddress() => _ui.Copy(ServerAddress, _texts.ServerAddressCopied);

    [RelayCommand]
    private async Task RefreshServerAsync() => await Server.RefreshAsync();

    private void RefreshBrandImages()
    {
        BackgroundSource = _ui.LoadImage(_config.Config.Brand.Background);
        LogoSource = _ui.LoadImage(_config.Config.Brand.Logo);
    }

    private void OnConfigReloaded(object? sender, EventArgs e)
    {
        void Apply()
        {
            _texts.Update(_config.Config.Ui.Texts);

            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(BrandName));
            OnPropertyChanged(nameof(BrandTagline));
            OnPropertyChanged(nameof(SocialDiscord));
            OnPropertyChanged(nameof(SocialTelegram));
            OnPropertyChanged(nameof(SocialMax));
            OnPropertyChanged(nameof(SocialSite));
            OnPropertyChanged(nameof(ServerAddress));
            OnPropertyChanged(nameof(GameSummary));

            // Тексты могли поменяться — обновляем подписи вкладок.
            NavItems[0].Title = _texts.NavHome;
            NavItems[1].Title = _texts.NavMods;
            NavItems[2].Title = _texts.NavSettings;
            NavItems[3].Title = _texts.NavConsole;
            if (SelectedNav is not null)
                CurrentPageTitle = SelectedNav.Title;
            else
                OnPropertyChanged(nameof(NavItems));

            VersionText = string.IsNullOrWhiteSpace(_config.Config.Brand.Version)
                ? "1.0.0"
                : _config.Config.Brand.Version;

            Server.DisplayAddress = _config.Config.Server.DisplayAddress;
            RefreshBrandImages();
            (Application.Current as App)?.ApplyBrandTheme();

            Home.ReloadFromConfig();
            Settings.ReloadFromConfig();
            Mods.LoadInstalled();
            _ = Server.RefreshAsync();
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            Apply();
        else
            dispatcher.Invoke(Apply);
    }

    public void SetUpdateStatus(string? text)
    {
        var dispatcher = Application.Current?.Dispatcher;
        void Apply()
        {
            UpdateStatusText = string.IsNullOrWhiteSpace(text) ? null : text;
            IsUpdateStatusVisible = !string.IsNullOrWhiteSpace(text);
        }

        if (dispatcher is null || dispatcher.CheckAccess())
            Apply();
        else
            dispatcher.Invoke(Apply);
    }

    public void Dispose()
    {
        _timer.Stop();
        _config.ConfigReloaded -= OnConfigReloaded;
        Home.Dispose();
        Console.Dispose();
        _log.Info("Главное окно закрыто.");
    }
}

/// <summary>Общий статус сервера для главной страницы, сайдбара и футера.</summary>
public partial class ServerStatusViewModel : ObservableObject
{
    private readonly ServerPingService _ping;
    private readonly ConfigService _config;
    private readonly UiTexts _texts;

    public ServerStatusViewModel(ServerPingService ping, ConfigService config, UiTexts texts)
    {
        _ping = ping;
        _config = config;
        _texts = texts;
        _statusText = texts.ServerStatusChecking;
    }

    [ObservableProperty] private bool _isOnline;
    [ObservableProperty] private string _versionName = "";
    [ObservableProperty] private string _playersText = "—";
    [ObservableProperty] private int _latencyMs;
    [ObservableProperty] private string _latencyText = "—";
    [ObservableProperty] private string _displayAddress = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _isChecking;

    [RelayCommand]
    public async Task RefreshAsync()
    {        if (IsChecking)
            return;

        IsChecking = true;
        try
        {
            var cfg = _config.Config.Server;
            var status = await _ping.PingAsync(cfg.ConnectHost, cfg.Port);
            IsOnline = status.Online;
            VersionName = status.Online ? status.VersionName : "—";
            PlayersText = status.Online ? $"{status.PlayersOnline}/{status.PlayersMax}" : "—";
            LatencyMs = status.LatencyMs;
            LatencyText = status.Online && status.LatencyMs > 0 ? $"{status.LatencyMs} мс" : "—";
            StatusText = status.Online ? _texts.ServerStatusOnline : _texts.ServerStatusOffline;
            DisplayAddress = cfg.DisplayAddress;
        }
        finally
        {
            IsChecking = false;
        }
    }
}
