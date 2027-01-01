using System.Text.Json.Serialization;

namespace Tmlauncher.Core.Models;

/// <summary>
/// Основной конфиг лаунчера (launcher.json). Правится владельцем проекта.
/// Источник истины по полям — launcher.schema.json.
/// </summary>
public sealed class LauncherConfig
{
    public BrandConfig Brand { get; set; } = new();
    public SocialConfig Social { get; set; } = new();
    public ServerConfig Server { get; set; } = new();
    public GameConfig Game { get; set; } = new();
    public AuthConfig Auth { get; set; } = new();
    public ModsConfig Mods { get; set; } = new();
    public UpdatesConfig Updates { get; set; } = new();
    public NewsConfig News { get; set; } = new();
    public UiConfig Ui { get; set; } = new();

    public static LauncherConfig CreateDefault() => new()
    {
        News = new NewsConfig
        {
            Placeholders = CreateDefaultNews(),
        },
    };

    /// <summary>Примеры новостей: показываются, пока новости сайта не подключены.</summary>
    public static List<NewsItemConfig> CreateDefaultNews() => new()
    {
        new()
        {
            Title = "Открытие нового сезона",
            Date = "5 декабря",
            PublishedAt = "2026-12-05T20:00:00+03:00",
            Tag = "ивент",
            Summary = "Суббота, 20:00 по МСК. Новые территории, ивенты и награды для всех, кто заходит в игру.",
            Url = "https://тихомирье.рф/news",
        },
        new()
        {
            Title = "Обновление сборки",
            Date = "2 декабря",
            PublishedAt = "2026-12-02T12:00:00+03:00",
            Tag = "обновление",
            Summary = "Клиент обновлён до Minecraft 26.2 и Fabric 0.20.1. Все моды проверены по SHA-512 и подтянутся сами.",
            Url = "https://тихомирье.рф/news",
        },
        new()
        {
            Title = "У нас дышится легко…",
            Date = "28 ноября",
            PublishedAt = "2026-11-28T18:00:00+03:00",
            Tag = "важно",
            Summary = "Ванильный мир без лишнего: стабильный сервер, честный вайб и большие возможности. Заходи, осмотрись, оставайся.",
            Url = "https://тихомирье.рф/news",
        },
    };
}

public sealed class BrandConfig
{
    /// <summary>Название проекта в шапке и заголовке окна.</summary>
    public string Name { get; set; } = "Тихомирье.Рф";

    /// <summary>Подпись под названием.</summary>
    public string Tagline { get; set; } = "Официальный лаунчер";

    /// <summary>Логотип. pack:// URI, http(s) URL или путь относительно папки лаунчера.</summary>
    public string Logo { get; set; } = "pack://application:,,,/Assets/Brand/logo.png";

    /// <summary>Фон. pack:// URI, http(s) URL или путь относительно папки лаунчера.</summary>
    public string Background { get; set; } = "pack://application:,,,/Assets/Brand/background.png";

    /// <summary>Иллюстрация на главной рядом с описанием сервера. Пустое значение скрывает её.</summary>
    public string HeroImage { get; set; } = "pack://application:,,,/Assets/Brand/hero-ghast.png";

    /// <summary>Основной акцент (золотая горчица).</summary>
    public string Accent { get; set; } = "#c58933";

    /// <summary>Второй акцент (терракотовая глина).</summary>
    public string Accent2 { get; set; } = "#b35431";

    /// <summary>Версия лаунчера, показывается в футере. Пусто — из сборки.</summary>
    public string Version { get; set; } = "";
}

public sealed class SocialConfig
{
    public string Discord { get; set; } = "https://discord.gg/PLACEHOLDER";
    public string Telegram { get; set; } = "https://t.me/PLACEHOLDER";
    public string Max { get; set; } = "https://max.ru/PLACEHOLDER";
    public string Site { get; set; } = "https://xn--e1afapjojz1e.xn--p1ai/";
    public string Store { get; set; } = "https://tikhomirye.trademc.org/";
    public string Support { get; set; } = "";
}

public sealed class ServerConfig
{
    /// <summary>Красивый адрес для интерфейса.</summary>
    public string DisplayHost { get; set; } = "mc.тихомирье.рф";

    /// <summary>Адрес, который реально получает игра. Для кириллицы — punycode.</summary>
    public string ConnectHost { get; set; } = "mc.xn--e1afapjojz1e.xn--p1ai";

    public int Port { get; set; } = 25822;

    /// <summary>Автовход через AuthMe (собственный мод лаунчера).</summary>
    public AuthMeConfig AuthMe { get; set; } = new();

    /// <summary>
    /// Адрес для показа игроку. У домена порт скрыт (он приходит из SRV-записи),
    /// у числового IP порт показывается явно.
    /// </summary>
    [JsonIgnore]
    public string DisplayAddress => System.Net.IPAddress.TryParse(DisplayHost, out _)
        ? $"{DisplayHost}:{Port}"
        : DisplayHost;

    /// <summary>Подключаться к серверу сразу после запуска.</summary>
    public bool AutoConnect { get; set; } = true;

    /// <summary>Показывать карточку статуса сервера на главной.</summary>
    public bool ShowStatus { get; set; } = true;

    public int PingIntervalSeconds { get; set; } = 60;
}

public sealed class AuthMeConfig
{
    /// <summary>Передавать пароль моду автовхода при запуске.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Если аккаунта нет — отправить /register с тем же паролем.</summary>
    public bool AutoRegister { get; set; } = true;
}

public sealed class GameConfig
{
    public string Version { get; set; } = "26.2";

    /// <summary>fabric | vanilla. NeoForge пока не поддерживается.</summary>
    public string Loader { get; set; } = "fabric";

    /// <summary>Версия загрузчика. Пусто — последняя стабильная.</summary>
    public string LoaderVersion { get; set; } = "0.20.1";

    public int RamMb { get; set; } = 4096;
    public int MinRamMb { get; set; } = 1024;

    /// <summary>"auto" — Java скачивается CmlLib автоматически; иначе путь к javaw.exe.</summary>
    public string JavaPath { get; set; } = "auto";

    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public bool FullScreen { get; set; }

    /// <summary>Дополнительные JVM-аргументы, по одному в строке.</summary>
    public List<string> JvmArgs { get; set; } = new();

    /// <summary>Папка игры. Пусто — <папка данных>/game.</summary>
    public string GameDirectory { get; set; } = "";

    /// <summary>Автоматически ставить обязательные моды перед запуском.</summary>
    public bool AutoInstallMods { get; set; } = true;
}

public sealed class AuthConfig
{
    public bool AllowOffline { get; set; } = true;
    public bool AllowMicrosoft { get; set; } = true;

    /// <summary>Свой Azure Client ID. Пусто — публичный клиент Minecraft.</summary>
    public string MicrosoftClientId { get; set; } = "";

    /// <summary>offline | microsoft</summary>
    public string DefaultMode { get; set; } = "offline";
}

public sealed class ModsConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>Удалять управляемые моды, которых больше нет в списке.</summary>
    public bool RemoveUnlisted { get; set; }

    /// <summary>Запрещать неизвестные jar в mods (жёсткая проверка).</summary>
    public bool StrictIntegrity { get; set; }

    public List<ManagedModConfig> Required { get; set; } = new()
    {
        new() { Slug = "fabric-api", Name = "Fabric API" },
        new() { Slug = "sodium", Name = "Sodium" },
        new() { Slug = "sodium-extra", Name = "Sodium Extra" },
        new() { Slug = "iris", Name = "Iris Shaders" },
        new() { Slug = "lambdynamiclights", Name = "LambDynamicLights" },
        new() { Slug = "plasmo-voice", Name = "Plasmo Voice" },
        new() { Slug = "lithium", Name = "Lithium" },
        new() { Slug = "ferrite-core", Name = "FerriteCore" },
        new() { Slug = "entityculling", Name = "Entity Culling" },
        new() { Slug = "krypton", Name = "Krypton" },
        new() { Slug = "modmenu", Name = "Mod Menu" },
        new() { Slug = "yacl", Name = "YACL" },
        new() { Slug = "cloth-config", Name = "Cloth Config API" },
    };
}

public sealed class ManagedModConfig
{
    /// <summary>Slug или project id на Modrinth.</summary>
    public string Slug { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>"latest" или конкретный version_number.</summary>
    public string Version { get; set; } = "latest";

    public bool Required { get; set; } = true;
}

public sealed class UpdatesConfig
{
    /// <summary>Публичный ключ подписи манифеста обновлений (совпадает с launcher.json → updates.publicKey).</summary>
    public const string DefaultPublicKey =
        "-----BEGIN PUBLIC KEY-----\n" +
        "MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEA1rpobgtR0vvTInQW6Q+U\n" +
        "9IbHv2NjjkB55uOtrzbSLIOPfsLBeShGJg7CQ1WPzctvtfzkbwg+SozRiDjTiYT2\n" +
        "K8b0BIKBAIIgCj9gNvCUjur1OIacsn0hBZ6MfGRi1XZZ0KQ3Qk19K3JaoADFAoh4\n" +
        "ON53KtHTQUNh0+mblbJjObbVsgOJjxJu2d2xHllh4ZvU88nNitSGIFXaVMLthu4o\n" +
        "g3SEXtJh6G+tcTcoPxk5bNwjayYr5FXuwXToXQmqsw68NEONnWCxsX/9aYQev0U+\n" +
        "9NWYxiFBcJ4pus9dMq9QyG78e8jq5q5iRBOj0nev8Co2VicAzs8sYh97rSk5tkWc\n" +
        "2TxUbrkPRUwbKTOEAKdmNbCvRGwMySOZE4JIWK9CoRc4tZDA7iIs6f52zfTyrbaN\n" +
        "UccdNFid1gDwFDPlpjlqbS3XiNbBk7Tz++b/DfCK4++cTAMdLx5ptnkpZ0MdP/Cr\n" +
        "RDzr2LToO1Kf/36v/ZOqZmOH9kB8/ZtA/AwQHJhj7tG5AgMBAAE=\n" +
        "-----END PUBLIC KEY-----";

    /// <summary>URL манифеста обновлений. Пусто — автообновление выключено.</summary>
    public string ManifestUrl { get; set; } = "https://xn--e1afapjojz1e.xn--p1ai/updates/launcher.json";

    /// <summary>Публичный RSA-ключ (PEM) для проверки подписи манифеста и файлов.</summary>
    public string PublicKey { get; set; } = DefaultPublicKey;

    public bool CheckOnStartup { get; set; } = true;

    /// <summary>Как часто перепроверять обновление, минуты (0 — только при старте).</summary>
    public int CheckIntervalMinutes { get; set; } = 60;

    /// <summary>Таймаут запроса манифеста/подписи, секунды.</summary>
    public int RequestTimeoutSeconds { get; set; } = 20;

    /// <summary>stable | beta</summary>
    public string Channel { get; set; } = "stable";
}

/// <summary>
/// Новости на главной. Загружаются с <see cref="ApiUrl"/>; при ошибке или пустом
/// ответе показываются элементы из <see cref="Placeholders"/>.
/// </summary>
public sealed class NewsConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>URL API новостей сайта. К запросу добавляется ?limit=MaxItems.</summary>
    public string ApiUrl { get; set; } = "https://тихомирье.рф/api/news";

    /// <summary>Ссылка «Все новости».</summary>
    public string PageUrl { get; set; } = "https://тихомирье.рф/news";

    /// <summary>Как часто обновлять новости, минуты (0 — только при старте).</summary>
    public int RefreshMinutes { get; set; } = 15;

    /// <summary>Сколько новостей показывать на главной.</summary>
    public int MaxItems { get; set; } = 3;

    /// <summary>Таймаут запроса к API, секунды.</summary>
    public int RequestTimeoutSeconds { get; set; } = 20;

    /// <summary>Примеры новостей, пока API не подключён (и как запасной вариант).</summary>
    public List<NewsItemConfig>? Placeholders { get; set; }
}

public sealed class NewsItemConfig
{
    public string Title { get; set; } = "";

    /// <summary>Короткий текст новости (plain text, переводы строк через \n).</summary>
    public string Summary { get; set; } = "";

    /// <summary>Дата в свободном виде, как её увидит игрок.</summary>
    public string Date { get; set; } = "";

    /// <summary>
    /// Дата публикации в ISO 8601 (например, 2026-12-05T20:00:00+03:00).
    /// По ней новости сортируются: свежие сверху. Пусто — остаётся порядок в конфиге.
    /// </summary>
    public string PublishedAt { get; set; } = "";

    /// <summary>Ссылка на полную новость. Пусто — кнопка «Читать» не показывается.</summary>
    public string Url { get; set; } = "";

    /// <summary>Короткая метка: «обновление», «ивент», «важно».</summary>
    public string Tag { get; set; } = "";
}

public sealed class UiConfig
{
    public string Language { get; set; } = "ru";

    /// <summary>
    /// Тексты интерфейса поверх встроенных. Ключи — как в UiTexts.Defaults
    /// (home.hero.description, home.news.title, nav.home и т.д.).
    /// </summary>
    public Dictionary<string, string> Texts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
