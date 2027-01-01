namespace Tmlauncher.Core.Models;

/// <summary>
/// Встроенные тексты интерфейса. Любой ключ можно переопределить в
/// launcher.json → ui.texts. Ключи регистронезависимы.
/// </summary>
public static class UiTextDefaults
{
    public static IReadOnlyDictionary<string, string> Values { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        // Главный экран
        ["home.hero.badge"] = "ОФИЦИАЛЬНЫЙ ЛАУНЧЕР",
        ["home.hero.buy"] = "Купить доступ",
        ["home.hero.description"] =
            "Ванильный мир майнкрафта. Стабильный сервер, вайб оригинальной ванилы, большие возможности.\n" +
            "Приключения ждут!\n" +
            "Заходи - «У нас дышится легко…»",
        ["home.hero.copyAddress"] = "Скопировать адрес",
        ["home.hero.site"] = "Сайт проекта",
        ["home.hero.refresh"] = "Обновить",
        ["home.hero.ping"] = "пинг",
        ["home.hero.players"] = "игроки",

        // Аккаунт
        ["home.account.title"] = "АККАУНТ",
        ["home.account.nickname"] = "Ник в игре",
        ["home.account.login"] = "Войти",
        ["home.account.microsoft"] = "Microsoft",
        ["home.account.deviceCode"] = "Войти по коду устройства",
        ["home.account.logout"] = "Выйти",
        ["home.account.serverPassword"] = "ПАРОЛЬ НА СЕРВЕРЕ",
        ["home.account.remember"] = "Запомнить пароль",
        ["home.account.autoRegister"] = "регистрация автоматом",
        ["home.account.passwordHint"] = "Хранится в Windows DPAPI и передаётся только игре. Пусто — вход вручную.",
        ["home.account.guest"] = "Гость",
        ["home.account.offline"] = "Офлайн",
        ["home.account.notLoggedIn"] = "Вход не выполнен",
        ["home.account.lastNick"] = "Последний ник: {0}",
        ["home.account.loggedInAs"] = "Вы вошли как {0}",

        // Сервер / запуск
        ["home.server.label"] = "СЕРВЕР",
        ["home.server.autoConnect"] = "автоподключение",
        ["home.play.button"] = "Играть",
        ["home.play.cancel"] = "Отмена",
        ["home.play.repair"] = "Проверить файлы",
        ["home.play.folder"] = "Папка игры",
        ["home.status.installed"] = "Клиент установлен и готов к запуску",
        ["home.status.notInstalled"] = "Первый запуск скачает клиент автоматически",

        // Сборка
        ["home.build.title"] = "Сборка",
        ["home.build.description"] = "Обязательные моды ставятся и обновляются автоматически перед запуском.",
        ["home.build.modsCount"] = "Автомод: {0} шт.",
        ["home.build.modsDisabled"] = "Автомоды выключены",

        // Новости
        ["home.news.title"] = "Новости",
        ["home.news.refresh"] = "Обновить",
        ["home.news.all"] = "Все новости",
        ["home.news.readMore"] = "Читать",
        ["home.news.demoNote"] = "Показаны примеры новостей — свежие подтянутся с сайта.",
        ["home.news.empty"] = "Новостей пока нет.",
        ["home.news.loadError"] = "Не удалось загрузить новости.",
        ["home.news.updatedAt"] = "Обновлено: {0}",

        // Подвал
        ["home.footer.note"] = "Сборка и моды проверяются по SHA-512. Сервер использует AuthMe + FastLogin: подходят и пиратские, и лицензионные аккаунты.",

        // Навигация и статус сервера
        ["nav.home"] = "Главная",
        ["nav.mods"] = "Моды",
        ["nav.settings"] = "Настройки",
        ["nav.console"] = "Консоль",
        ["server.status.checking"] = "Проверка…",
        ["server.status.online"] = "Сервер онлайн",
        ["server.status.offline"] = "Сервер оффлайн",
        ["server.status.unavailable"] = "Сервер недоступен",
        ["server.addressCopied"] = "Адрес сервера скопирован",
    };
}
