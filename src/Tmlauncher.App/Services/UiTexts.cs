using System.ComponentModel;
using Tmlauncher.Core.Models;

namespace Tmlauncher.App.Services;

/// <summary>
/// Тексты интерфейса. Значения по умолчанию — в <see cref="UiTextDefaults"/>,
/// переопределяются через launcher.json → ui.texts. Ключи регистронезависимы.
/// </summary>
public sealed class UiTexts : INotifyPropertyChanged
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    public event PropertyChangedEventHandler? PropertyChanged;

    public UiTexts() => Update(null);

    /// <summary>Перечитывает тексты из конфига (пустые ключи игнорируются).</summary>
    public void Update(IReadOnlyDictionary<string, string>? custom)
    {
        _values.Clear();
        foreach (var pair in UiTextDefaults.Values)
            _values[pair.Key] = pair.Value;

        if (custom is not null)
        {
            foreach (var pair in custom)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null)
                    continue;
                _values[pair.Key.Trim()] = pair.Value;
            }
        }

        OnPropertyChanged(string.Empty);
    }

    /// <summary>Значение по ключу; неизвестный ключ возвращается как есть.</summary>
    public string Get(string key) =>
        _values.TryGetValue(key, out var value) ? value : key;

    /// <summary>Значение по ключу с подстановкой {0}, {1} и т.д.</summary>
    public string Get(string key, params object?[] args)
    {
        var template = Get(key);
        try
        {
            return args.Length == 0 ? template : string.Format(template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    // ================= Типизированные свойства для XAML =================

    public string HomeHeroBadge => Get("home.hero.badge");
    public string HomeHeroBuy => Get("home.hero.buy");
    public string HomeHeroDescription => Get("home.hero.description");
    public string HomeHeroCopyAddress => Get("home.hero.copyAddress");
    public string HomeHeroSite => Get("home.hero.site");
    public string HomeHeroRefresh => Get("home.hero.refresh");
    public string HomeHeroPing => Get("home.hero.ping");
    public string HomeHeroPlayers => Get("home.hero.players");

    public string HomeAccountTitle => Get("home.account.title");
    public string HomeAccountNickname => Get("home.account.nickname");
    public string HomeAccountLogin => Get("home.account.login");
    public string HomeAccountMicrosoft => Get("home.account.microsoft");
    public string HomeAccountDeviceCode => Get("home.account.deviceCode");
    public string HomeAccountLogout => Get("home.account.logout");
    public string HomeAccountServerPassword => Get("home.account.serverPassword");
    public string HomeAccountRemember => Get("home.account.remember");
    public string HomeAccountAutoRegister => Get("home.account.autoRegister");
    public string HomeAccountPasswordHint => Get("home.account.passwordHint");
    public string HomeAccountGuest => Get("home.account.guest");
    public string HomeAccountOffline => Get("home.account.offline");
    public string HomeAccountNotLoggedIn => Get("home.account.notLoggedIn");

    public string HomeServerLabel => Get("home.server.label");
    public string HomeServerAutoConnect => Get("home.server.autoConnect");
    public string HomePlayButton => Get("home.play.button");
    public string HomePlayCancel => Get("home.play.cancel");
    public string HomePlayRepair => Get("home.play.repair");
    public string HomePlayFolder => Get("home.play.folder");
    public string HomeStatusInstalled => Get("home.status.installed");
    public string HomeStatusNotInstalled => Get("home.status.notInstalled");

    public string HomeBuildTitle => Get("home.build.title");
    public string HomeBuildDescription => Get("home.build.description");

    public string HomeNewsTitle => Get("home.news.title");
    public string HomeNewsRefresh => Get("home.news.refresh");
    public string HomeNewsAll => Get("home.news.all");
    public string HomeNewsReadMore => Get("home.news.readMore");
    public string HomeNewsDemoNote => Get("home.news.demoNote");
    public string HomeNewsEmpty => Get("home.news.empty");
    public string HomeNewsLoadError => Get("home.news.loadError");

    public string HomeFooterNote => Get("home.footer.note");

    public string NavHome => Get("nav.home");
    public string NavMods => Get("nav.mods");
    public string NavSettings => Get("nav.settings");
    public string NavConsole => Get("nav.console");

    public string ServerStatusChecking => Get("server.status.checking");
    public string ServerStatusOnline => Get("server.status.online");
    public string ServerStatusOffline => Get("server.status.offline");
    public string ServerStatusUnavailable => Get("server.status.unavailable");
    public string ServerAddressCopied => Get("server.addressCopied");

    private void OnPropertyChanged(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
