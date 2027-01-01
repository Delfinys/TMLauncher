using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tmlauncher.App.Services;
using Tmlauncher.App.Views;
using Tmlauncher.Core.Auth;
using Tmlauncher.Core.Config;
using Tmlauncher.Core.Game;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Mods;
using Tmlauncher.Core.Models;
using Tmlauncher.Core.News;

namespace Tmlauncher.App.ViewModels;

/// <summary>Главная: аккаунт, запуск игры, статус сервера, новости и состав сборки.</summary>
public partial class HomeViewModel : ObservableObject, IDisposable
{
    private readonly ConfigService _config;
    private readonly AuthService _auth;
    private readonly GameService _game;
    private readonly ModManager _mods;
    private readonly LauncherLog _log;
    private readonly UiService _ui;
    private readonly ServerPasswordStore _passwordStore;
    private readonly NewsApiClient _newsApi;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _newsTimer = new();

    private CancellationTokenSource? _launchCts;
    private CancellationTokenSource? _newsCts;

    public HomeViewModel(
        ConfigService config,
        AuthService auth,
        GameService game,
        ModManager mods,
        LauncherLog log,
        UiService ui,
        NewsApiClient newsApi,
        ServerPasswordStore passwordStore,
        ServerStatusViewModel server,
        UiTexts texts)
    {
        _config = config;
        _auth = auth;
        _game = game;
        _mods = mods;
        _log = log;
        _ui = ui;
        _newsApi = newsApi;
        _passwordStore = passwordStore;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        Texts = texts;

        Server = server;
        FeatureChips = new ObservableCollection<string>();

        _newsTimer.Tick += (_, _) => _ = RefreshNewsFromApiAsync(_config.Config.News);

        _nickname = _config.User.Username;
        ForgetPasswordOnStartup();
        ReloadFromConfig();

        if (!string.IsNullOrWhiteSpace(_config.User.Username))
            AuthStatus = Texts.Get("home.account.lastNick", _config.User.Username);

        _auth.StatusChanged += OnAuthStatusChanged;

        if (_config.User.AuthMode == "microsoft"
            && _config.Config.Auth.AllowMicrosoft
            && !string.IsNullOrWhiteSpace(_auth.LastMicrosoftUsername))
        {
            _ = TrySilentLoginAsync();
        }
    }

    public ServerStatusViewModel Server { get; }
    public ObservableCollection<string> FeatureChips { get; }

    /// <summary>Тексты интерфейса из ui.texts (launcher.json).</summary>
    public UiTexts Texts { get; }

    public ObservableCollection<NewsItemViewModel> NewsItems { get; } = new();

    [ObservableProperty] private string _nickname = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccountDisplayName))]
    [NotifyPropertyChangedFor(nameof(AccountModeText))]
    private string _currentUsername = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccountModeText))]
    private string _modeText = "Офлайн";
    [ObservableProperty] private string _avatarUrl = "pack://application:,,,/Assets/Brand/logo.png";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccountDisplayName))]
    [NotifyPropertyChangedFor(nameof(AccountModeText))]
    private bool _isAuthenticated;
    [ObservableProperty] private bool _isMicrosoftAllowed = true;
    [ObservableProperty] private bool _isOfflineAllowed = true;
    [ObservableProperty] private bool _deviceCodeAvailable;
    [ObservableProperty] private string _authStatus = "";
    [ObservableProperty] private string _authError = "";

    public string AccountDisplayName =>
        IsAuthenticated && !string.IsNullOrWhiteSpace(CurrentUsername) ? CurrentUsername : Texts.HomeAccountGuest;

    public string AccountModeText => IsAuthenticated ? ModeText : Texts.HomeAccountGuest;

    [ObservableProperty] private bool _hasNews;
    [ObservableProperty] private string _newsPageUrl = "";
    [ObservableProperty] private bool _hasNewsPageUrl;
    [ObservableProperty] private string _newsDemoNote = "";
    [ObservableProperty] private bool _hasNewsDemoNote;
    [ObservableProperty] private string _brandName = "";
    [ObservableProperty] private string _brandTagline = "";
    [ObservableProperty] private ImageSource? _heroImageSource;
    [ObservableProperty] private string _siteUrl = "";
    [ObservableProperty] private string _storeUrl = "";

    [ObservableProperty] private string _serverAddress = "";
    [ObservableProperty] private string _gameVersionText = "";
    [ObservableProperty] private string _modsCountText = "";
    [ObservableProperty] private string _gameStatusText = "";
    [ObservableProperty] private bool _isGameInstalled;
    [ObservableProperty] private string _lastLaunchText = "";

    [ObservableProperty] private string _serverPassword = "";
    [ObservableProperty] private bool _rememberServerPassword = true;
    [ObservableProperty] private bool _authMeEnabled = true;
    [ObservableProperty] private bool _authMeAutoRegister = true;
    private bool _loadingPassword;

    partial void OnRememberServerPasswordChanged(bool value)
    {
        if (_loadingPassword)
            return;

        _config.User.RememberServerPassword = value;
        _config.SaveUser();

        if (!value)
        {
            _passwordStore.Clear();
            ServerPassword = "";
        }
    }

    private void ForgetPasswordOnStartup()
    {
        _loadingPassword = true;
        try
        {
            RememberServerPassword = _config.User.RememberServerPassword;
            ServerPassword = RememberServerPassword ? _passwordStore.Load() ?? "" : "";
            if (!RememberServerPassword)
                _passwordStore.Clear();
        }
        finally
        {
            _loadingPassword = false;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    private bool _isBusy;

    public bool IsNotBusy => !IsBusy;

    [ObservableProperty] private bool _progressVisible;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _progressPercentText = "";
    [ObservableProperty] private string _progressStage = "";
    [ObservableProperty] private string _progressDetail = "";
    [ObservableProperty] private bool _progressIsIndeterminate;

    [ObservableProperty] private string _playButtonText = "Играть";
    [ObservableProperty] private string _launchError = "";

    // ================= Вход =================

    [RelayCommand]
    private void LoginOffline()
    {
        if (!IsOfflineAllowed)
        {
            AuthError = "Офлайн-вход выключен в конфиге.";
            return;
        }

        var result = _auth.LoginOffline(Nickname);
        if (!result.Success)
        {
            AuthError = result.Error ?? "Не удалось войти.";
            return;
        }

        ApplySession(result.Session!);
        PersistAccount();
    }

    [RelayCommand]
    private async Task LoginMicrosoftAsync()
    {
        if (!IsMicrosoftAllowed)
        {
            AuthError = "Вход Microsoft выключен в конфиге.";
            return;
        }

        IsBusy = true;
        AuthError = "";
        AuthStatus = "Открываю окно входа Microsoft…";
        try
        {
            var result = await _auth.LoginMicrosoftBrowserAsync();
            if (!result.Success)
            {
                AuthError = result.Error ?? "Вход не удался.";
                AuthStatus = Texts.HomeAccountNotLoggedIn;
                return;
            }

            ApplySession(result.Session!);
            PersistAccount();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task LoginDeviceCodeAsync()
    {
        if (!DeviceCodeAvailable)
        {
            AuthError = "Для кода устройства нужен auth.microsoftClientId в launcher.json.";
            return;
        }

        IsBusy = true;
        AuthError = "";
        AuthStatus = "Запрашиваю код устройства…";
        DeviceCodeWindow? window = null;
        try
        {
            var result = await _auth.LoginMicrosoftDeviceCodeAsync(code =>
            {
                window = _ui.ShowDeviceCode(new DeviceCodePrompt(code.UserCode, code.VerificationUrl, code.Message));
            });

            if (!result.Success)
            {
                AuthError = result.Error ?? "Вход не удался.";
                AuthStatus = Texts.HomeAccountNotLoggedIn;
                return;
            }

            ApplySession(result.Session!);
            PersistAccount();
        }
        finally
        {
            window?.Close();
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        if (_auth.CurrentMode == AuthMode.Microsoft)
            await _auth.SignOutMicrosoftAsync();
        else
            _auth.ClearSession();

        IsAuthenticated = false;
        CurrentUsername = "";
        ModeText = Texts.HomeAccountOffline;
        AvatarUrl = "pack://application:,,,/Assets/Brand/logo.png";
        AuthStatus = string.IsNullOrWhiteSpace(Nickname)
            ? Texts.HomeAccountNotLoggedIn
            : Texts.Get("home.account.lastNick", Nickname);
        AuthError = "";

        _config.User.AuthMode = "offline";
        _config.SaveUser();
    }

    private async Task TrySilentLoginAsync()
    {
        try
        {
            AuthStatus = "Восстанавливаю вход Microsoft…";
            var result = await _auth.LoginMicrosoftSilentAsync();
            if (result.Success && result.Session is not null)
            {
                ApplySession(result.Session);
                PersistAccount();
            }
            else
            {
                AuthStatus = Texts.HomeAccountNotLoggedIn;
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Тихий вход не удался: {ex.Message}");
            AuthStatus = Texts.HomeAccountNotLoggedIn;
        }
    }

    private void ApplySession(CmlLib.Core.Auth.MSession session)
    {
        IsAuthenticated = true;
        CurrentUsername = session.Username ?? "";
        ModeText = _auth.CurrentMode == AuthMode.Microsoft ? "Microsoft" : Texts.HomeAccountOffline;
        AvatarUrl = _auth.GetAvatarUrl(session);
        Nickname = session.Username ?? "";
        AuthError = "";
        AuthStatus = Texts.Get("home.account.loggedInAs", session.Username);
        _log.Info($"Аккаунт: {session.Username} ({ModeText})");
    }

    private void PersistAccount()
    {
        if (string.IsNullOrWhiteSpace(CurrentUsername))
            return;

        _config.User.Username = CurrentUsername;
        _config.User.AuthMode = _auth.CurrentMode == AuthMode.Microsoft ? "microsoft" : "offline";
        _config.SaveUser();
    }

    private void OnAuthStatusChanged(object? sender, string message) => AuthStatus = message;

    // ================= Запуск =================

    [RelayCommand]
    private async Task PlayAsync()
    {
        if (IsBusy)
            return;

        if (_auth.CurrentSession is null)
        {
            var login = _auth.LoginOffline(Nickname);
            if (!login.Success)
            {
                AuthError = login.Error ?? "Введите ник или войдите в аккаунт.";
                return;
            }

            ApplySession(login.Session!);
            PersistAccount();
        }

        LaunchError = "";
        _launchCts = new CancellationTokenSource();
        var ct = _launchCts.Token;
        var completed = false;

        IsBusy = true;
        ProgressVisible = true;
        ProgressPercent = 0;
        ProgressPercentText = "";
        ProgressIsIndeterminate = true;
        ProgressStage = "Подготовка";
        ProgressDetail = "";
        PlayButtonText = "Подготовка…";

        try
        {
            var cfg = _config.Config;
            var password = ServerPassword?.Trim() ?? "";

            if (cfg.Server.AuthMe.Enabled && password.Any(char.IsWhiteSpace))
            {
                SetLaunchError("Пароль AuthMe не должен содержать пробелов.");
                return;
            }

            if (cfg.Server.AuthMe.Enabled)
            {
                await _mods.EnsureAuthModAsync(ct);

                if (RememberServerPassword && password.Length > 0)
                    _passwordStore.Save(password);
                else
                    _passwordStore.Clear();
            }

            if (cfg.Game.AutoInstallMods && cfg.Mods.Enabled && ShouldSyncMods())
            {
                ProgressStage = "Моды";
                ProgressDetail = "Проверяю обязательные моды…";
                var modProgress = new Progress<string>(text => ProgressDetail = text);
                var sync = await _mods.SyncRequiredModsAsync(modProgress, ct);

                if (sync.Errors.Count > 0)
                {
                    _log.Warn($"Часть модов не установилась: {string.Join("; ", sync.Errors)}");
                    LaunchError = $"Часть модов не установилась ({sync.Errors.Count}). Подробности в консоли.";
                }

                ProgressDetail = "Моды готовы.";
                RefreshGameState();
            }

            if (NeedsInstall())
            {
                ProgressStage = "Установка клиента";
                ProgressDetail = "Первый запуск может занять несколько минут…";
                var installProgress = new Progress<GameProgress>(ApplyProgress);
                var install = await _game.InstallAsync(installProgress, ct);
                if (!install.Success)
                {
                    SetLaunchError(install.Error ?? "Установка не удалась.");
                    return;
                }

                RefreshGameState();
            }

            ct.ThrowIfCancellationRequested();

            ProgressStage = "Запуск игры";
            ProgressDetail = "Собираю аргументы и запускаю Java…";
            ProgressIsIndeterminate = true;
            PlayButtonText = "Запуск…";

            var launchProgress = new Progress<GameProgress>(ApplyProgress);
            var launch = await _game.LaunchAsync(_auth.CurrentSession!, launchProgress, ct,
                cfg.Server.AuthMe.Enabled ? password : null);
            if (!launch.Success)
            {
                SetLaunchError(launch.Error ?? "Не удалось запустить игру.");
                return;
            }

            completed = true;
            ProgressPercent = 100;
            ProgressPercentText = "100%";
            ProgressIsIndeterminate = false;
            ProgressStage = "Игра запущена";
            ProgressDetail = $"Процесс Java • PID {launch.Process?.Id}";
            LastLaunchText = $"Игра запущена в {DateTime.Now:HH:mm}";
            _config.User.LastVersion = launch.VersionName;
            _config.SaveUser();

            if (_config.User.CloseOnLaunch)
            {
                await Task.Delay(900);
                Application.Current.Shutdown();
            }
        }
        catch (OperationCanceledException)
        {
            ProgressStage = "Отменено";
            ProgressDetail = "";
            ProgressVisible = false;
            LastLaunchText = "Запуск отменён.";
        }
        catch (Exception ex)
        {
            _log.Error("Запуск из UI не удался", ex);
            SetLaunchError(ex.Message);
        }
        finally
        {
            _launchCts.Dispose();
            _launchCts = null;
            IsBusy = false;
            PlayButtonText = Texts.HomePlayButton;
            ProgressIsIndeterminate = false;
            if (!completed)
                ProgressVisible = ProgressVisible && ProgressStage == "Ошибка";
        }
    }

    [RelayCommand]
    private void CancelLaunch() => _launchCts?.Cancel();

    [RelayCommand]
    private async Task RepairAsync()
    {
        if (IsBusy)
            return;

        LaunchError = "";
        IsBusy = true;
        ProgressVisible = true;
        ProgressPercent = 0;
        ProgressPercentText = "";
        ProgressIsIndeterminate = true;
        ProgressStage = "Проверка файлов";
        ProgressDetail = "Сверяю клиент с манифестом…";
        PlayButtonText = "Проверка…";

        try
        {
            var progress = new Progress<GameProgress>(ApplyProgress);
            var result = await _game.InstallAsync(progress);
            if (!result.Success)
            {
                SetLaunchError(result.Error ?? "Проверка не удалась.");
                return;
            }

            RefreshGameState();
            ProgressStage = "Готово";
            ProgressDetail = "Клиент проверен.";
            ProgressPercent = 100;
            ProgressPercentText = "100%";
        }
        catch (Exception ex)
        {
            _log.Error("Проверка файлов не удалась", ex);
            SetLaunchError(ex.Message);
        }
        finally
        {
            IsBusy = false;
            PlayButtonText = Texts.HomePlayButton;
            ProgressIsIndeterminate = false;
        }
    }

    private void ApplyProgress(GameProgress progress)
    {
        ProgressStage = string.IsNullOrWhiteSpace(progress.Stage) ? ProgressStage : progress.Stage;
        ProgressDetail = string.IsNullOrWhiteSpace(progress.Detail) ? ProgressDetail : progress.Detail;
        ProgressIsIndeterminate = progress.IsIndeterminate;
        ProgressPercent = progress.Percent;
        ProgressPercentText = progress.IsIndeterminate || progress.Percent <= 0
            ? ""
            : $"{progress.Percent:0}%";
    }

    private void SetLaunchError(string message)
    {
        LaunchError = message;
        ProgressVisible = true;
        ProgressStage = "Ошибка";
        ProgressDetail = message;
        ProgressIsIndeterminate = false;
        ProgressPercent = 0;
        ProgressPercentText = "";
        _log.Error($"Запуск: {message}");
    }

    private bool NeedsInstall()
    {
        try
        {
            var path = _game.CreateMinecraftPath();
            var version = _game.ResolveVersionName();
            return !File.Exists(Path.Combine(path.Versions, version, version + ".json"));
        }
        catch
        {
            return true;
        }
    }

    private bool ShouldSyncMods()
    {
        try
        {
            var cfg = _config.Config;
            var manifest = _mods.LoadManifest();
            if (manifest.GeneratedAt < DateTimeOffset.UtcNow.AddHours(-12) ||
                !string.Equals(manifest.GameVersion, cfg.Game.Version, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(manifest.Loader, cfg.Game.Loader, StringComparison.OrdinalIgnoreCase))
                return true;

            var installed = _mods.ListInstalled()
                .Where(m => m.Managed && !string.IsNullOrWhiteSpace(m.Slug))
                .Select(m => m.Slug!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return cfg.Mods.Required.Any(r => !installed.Contains(r.Slug));
        }
        catch
        {
            return true;
        }
    }

    private void RefreshGameState()
    {
        IsGameInstalled = !NeedsInstall();
        GameStatusText = IsGameInstalled
            ? Texts.HomeStatusInstalled
            : Texts.HomeStatusNotInstalled;
        var cfg = _config.Config;
        GameVersionText = cfg.Game.Loader == "fabric"
            ? $"MC {cfg.Game.Version} • Fabric {cfg.Game.LoaderVersion}"
            : $"MC {cfg.Game.Version} • Vanilla";
    }

    // ================= Ссылки / папки =================

    [RelayCommand]
    private void CopyAddress() => _ui.Copy(ServerAddress, "Адрес сервера скопирован");

    [RelayCommand]
    private void OpenGameFolder() => _game.OpenGameFolder();

    [RelayCommand]
    private void OpenUrl(string? url) => _ui.OpenUrl(url);

    // ================= Конфиг =================

    public void ReloadFromConfig()
    {
        var cfg = _config.Config;

        Texts.Update(cfg.Ui.Texts);
        OnPropertyChanged(nameof(AccountDisplayName));
        OnPropertyChanged(nameof(AccountModeText));

        if (string.IsNullOrWhiteSpace(Nickname) && cfg.Auth.AllowOffline)
            Nickname = _config.User.Username;

        IsMicrosoftAllowed = cfg.Auth.AllowMicrosoft;
        IsOfflineAllowed = cfg.Auth.AllowOffline;
        DeviceCodeAvailable = _auth.DeviceCodeAvailable;

        if (!IsAuthenticated)
            ModeText = Texts.HomeAccountOffline;

        LoadNews(cfg);

        BrandName = cfg.Brand.Name;
        BrandTagline = cfg.Brand.Tagline;
        HeroImageSource = _ui.LoadImage(cfg.Brand.HeroImage);
        SiteUrl = cfg.Social.Site;
        StoreUrl = cfg.Social.Store;

        ServerAddress = cfg.Server.DisplayAddress;
        AuthMeEnabled = cfg.Server.AuthMe.Enabled;
        AuthMeAutoRegister = cfg.Server.AuthMe.AutoRegister;

        FeatureChips.Clear();
        foreach (var mod in cfg.Mods.Required)
        {
            var label = string.IsNullOrWhiteSpace(mod.Name) ? mod.Slug : mod.Name;
            if (!string.IsNullOrWhiteSpace(label))
                FeatureChips.Add(label);
        }

        ModsCountText = cfg.Mods.Enabled
            ? Texts.Get("home.build.modsCount", cfg.Mods.Required.Count)
            : Texts.Get("home.build.modsDisabled");

        RefreshGameState();
    }

    // ================= Новости =================

    /// <summary>
    /// Сразу показывает заглушки из news.placeholders, затем подтягивает
    /// свежие новости с сайта (news.apiUrl). Если API недоступен или ответил
    /// пусто — остаются заглушки, а ошибка уходит в лог.
    /// </summary>
    private void LoadNews(LauncherConfig cfg)
    {
        var news = cfg.News;

        NewsPageUrl = news.PageUrl ?? "";
        HasNewsPageUrl = !string.IsNullOrWhiteSpace(NewsPageUrl);

        ApplyPlaceholderNews(news);
        ConfigureNewsTimer(news);
        _ = RefreshNewsFromApiAsync(news);
    }

    private void ApplyPlaceholderNews(NewsConfig news)
    {
        NewsItems.Clear();

        if (news.Enabled)
        {
            var limit = news.MaxItems > 0 ? news.MaxItems : 3;

            // Свежие сверху: по publishedAt. Новости без даты сохраняют порядок из конфига.
            var items = (news.Placeholders ?? new List<NewsItemConfig>())
                .Where(i => !string.IsNullOrWhiteSpace(i.Title))
                .OrderByDescending(i => ParsePublishedAt(i.PublishedAt) ?? DateTimeOffset.MinValue)
                .Take(limit);

            foreach (var item in items)
                NewsItems.Add(CreateNewsItem(item));
        }

        HasNews = news.Enabled && NewsItems.Count > 0;
        NewsDemoNote = HasNews ? Texts.HomeNewsDemoNote : "";
        HasNewsDemoNote = !string.IsNullOrWhiteSpace(NewsDemoNote);
    }

    private void ApplyApiNews(IReadOnlyList<NewsItemConfig> items, NewsConfig news)
    {
        var limit = news.MaxItems > 0 ? news.MaxItems : 3;
        var ordered = items
            .Where(i => !string.IsNullOrWhiteSpace(i.Title))
            .OrderByDescending(i => ParsePublishedAt(i.PublishedAt) ?? DateTimeOffset.MinValue)
            .Take(limit)
            .ToList();

        if (ordered.Count == 0)
            return;

        NewsItems.Clear();
        foreach (var item in ordered)
            NewsItems.Add(CreateNewsItem(item));

        HasNews = true;
        NewsDemoNote = "";
        HasNewsDemoNote = false;
    }

    private NewsItemViewModel CreateNewsItem(NewsItemConfig item) => new()
    {
        Title = item.Title.Trim(),
        Summary = item.Summary ?? "",
        Date = item.Date ?? "",
        Tag = item.Tag ?? "",
        Url = item.Url ?? "",
        ReadMoreText = Texts.HomeNewsReadMore,
    };

    /// <summary>
    /// Загружает новости с сайта в фоне. Старый запрос отменяется, ответ
    /// применяется только на UI-потоке и только если он ещё актуален.
    /// </summary>
    private async Task RefreshNewsFromApiAsync(NewsConfig news)
    {
        if (!news.Enabled || string.IsNullOrWhiteSpace(news.ApiUrl))
        {
            _newsCts?.Cancel();
            return;
        }

        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _newsCts, cts)?.Cancel();

        try
        {
            var limit = news.MaxItems > 0 ? news.MaxItems : 3;
            var timeout = TimeSpan.FromSeconds(news.RequestTimeoutSeconds > 0 ? news.RequestTimeoutSeconds : 20);

            var items = await _newsApi
                .GetLatestAsync(news.ApiUrl, limit, timeout, cts.Token)
                .ConfigureAwait(false);

            if (items.Count == 0 || cts.IsCancellationRequested)
                return;

            await _dispatcher.InvokeAsync(() =>
            {
                if (cts.IsCancellationRequested)
                    return;

                ApplyApiNews(items, news);
                _log.Info($"Новости загружены с {news.ApiUrl}: {items.Count} шт.");
            });
        }
        catch (OperationCanceledException)
        {
            // Отменили: обновился конфиг, нажали «Обновить» или закрывается лаунчер.
        }
        catch (Exception ex)
        {
            _log.Warn($"Не удалось обновить новости: {ex.Message}");
        }
        finally
        {
            Interlocked.CompareExchange(ref _newsCts, null, cts);
            cts.Dispose();
        }
    }

    private void ConfigureNewsTimer(NewsConfig news)
    {
        _newsTimer.Stop();

        if (!news.Enabled || news.RefreshMinutes <= 0)
            return;

        _newsTimer.Interval = TimeSpan.FromMinutes(news.RefreshMinutes);
        _newsTimer.Start();
    }

    private static DateTimeOffset? ParsePublishedAt(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    [RelayCommand]
    private Task RefreshNewsAsync() => RefreshNewsFromApiAsync(_config.Config.News);

    public void Dispose()
    {
        _auth.StatusChanged -= OnAuthStatusChanged;
        _launchCts?.Cancel();
        _launchCts?.Dispose();
        _newsTimer.Stop();
        _newsCts?.Cancel();
    }
}
