package ru.tihomirye.authme;

import net.fabricmc.api.ClientModInitializer;
import net.fabricmc.fabric.api.client.event.lifecycle.v1.ClientTickEvents;
import net.fabricmc.fabric.api.client.message.v1.ClientReceiveMessageEvents;
import net.fabricmc.fabric.api.client.networking.v1.ClientPlayConnectionEvents;
import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.components.AbstractWidget;
import net.minecraft.client.gui.components.Button;
import net.minecraft.client.gui.components.EditBox;
import net.minecraft.client.gui.components.events.ContainerEventHandler;
import net.minecraft.client.gui.components.events.GuiEventListener;
import net.minecraft.client.gui.layouts.Layout;
import net.minecraft.client.gui.screens.Screen;
import net.minecraft.client.gui.screens.dialog.DialogScreen;
import net.minecraft.network.protocol.game.ServerboundChatCommandPacket;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/**
 * Автовход на сервер «Тихомирье» (AuthMe).
 *
 * Сервер (AuthMe 6.x + диалоги 26.2) в фазе configuration присылает окно
 * «Вход» с полем «Пароль» и кнопкой «Войти». Мод на каждом тике проверяет,
 * не открыт ли такой диалог, подставляет пароль и нажимает кнопку. Это ровно
 * то же действие, что делает игрок руками, поэтому сервер получает обычный
 * ответ на диалог и пускает в мир ещё до загрузки чанков.
 *
 * Если сервер использует классический чат-AuthMe (без диалога), мод один раз
 * отправляет /login сырым пакетом ServerboundChatCommandPacket — в обход
 * перехвата Fabric, который раньше падал с activeDispatcher is null.
 *
 * Пароль приходит от лаунчера одноразовым файлом (путь в переменной
 * окружения TIHOMIRYE_AUTHME_PASSWORD_FILE, каталог доступен только
 * владельцу). Мод читает файл при старте и сразу удаляет его, в лог и на
 * диск в открытом виде пароль не попадает. Регистрация не автоматизируется:
 * диалог регистрации мод не трогает.
 */
public final class TihomiryeAuthMeClient implements ClientModInitializer {
    private static final Logger LOGGER = LoggerFactory.getLogger("tihomirye-authme");

    private static final String ENV_PASSWORD_FILE = "TIHOMIRYE_AUTHME_PASSWORD_FILE";

    /** Пауза перед чат-фолбэком: даём серверу прислать диалог. */
    private static final int CHAT_FALLBACK_DELAY_TICKS = 60;
    /** Пауза между попытками чат-фолбэка. */
    private static final int CHAT_RETRY_TICKS = 100;
    /** Сколько раз пробуем /login через чат. */
    private static final int CHAT_MAX_ATTEMPTS = 2;
    /** Не жать кнопку диалога чаще, чем раз в 3 секунды. */
    private static final int DIALOG_RETRY_TICKS = 60;

    private String password;
    private boolean joined;
    private boolean authenticated;
    private boolean sawLoginDialog;

    private int tickCounter;
    private int chatAttempts;
    private int nextChatAttemptTick;

    private Screen lastDialogScreen;
    private int lastDialogActTick = Integer.MIN_VALUE / 2;
    private int dialogAttempts;

    @Override
    public void onInitializeClient() {
        LOGGER.info("AuthMe: мод автовхода загружен (диалоги 26.2 + чат-фолбэк).");

        String value = readPasswordFromFile();
        if (value == null || value.isBlank() || value.chars().anyMatch(Character::isWhitespace)) {
            LOGGER.info("AuthMe: пароль не передан лаунчером, автовход отключён.");
            return;
        }

        password = value.trim();
        LOGGER.info("AuthMe: пароль получен из лаунчера.");

        ClientPlayConnectionEvents.JOIN.register((handler, sender, client) -> {
            joined = true;
            authenticated = false;
            chatAttempts = 0;
            nextChatAttemptTick = tickCounter + CHAT_FALLBACK_DELAY_TICKS;
            LOGGER.info("AuthMe: подключение установлено, жду диалог входа или отправлю /login.");
        });

        ClientPlayConnectionEvents.DISCONNECT.register((handler, client) -> {
            joined = false;
            lastDialogScreen = null;
            dialogAttempts = 0;
        });

        ClientTickEvents.END_CLIENT_TICK.register(this::tick);

        ClientReceiveMessageEvents.GAME.register((message, overlay) -> onChatMessage(message.getString()));
    }

    /**
     * Читает пароль из одноразового файла, путь к которому передал лаунчер,
     * и сразу удаляет файл. Старую переменную TIHOMIRYE_AUTHME_PASSWORD
     * игнорируем: пароль не должен ходить в окружении дочерних процессов.
     */
    private static String readPasswordFromFile() {
        String path = System.getenv(ENV_PASSWORD_FILE);
        if (path == null || path.isBlank()) {
            return null;
        }
        java.nio.file.Path file = java.nio.file.Path.of(path);
        try {
            String value = java.nio.file.Files.readString(file, java.nio.charset.StandardCharsets.UTF_8);
            java.nio.file.Files.deleteIfExists(file);
            return value;
        } catch (Exception ex) {
            LOGGER.warn("AuthMe: не удалось прочитать файл пароля: {}", ex.toString());
            return null;
        }
    }

    private void tick(Minecraft client) {
        tickCounter++;

        if (password == null) {
            return;
        }

        // Диалог может прийти и в configuration (до JOIN), и в play — проверяем всегда.
        if (handleDialog(client)) {
            return;
        }

        if (!joined || authenticated || sawLoginDialog) {
            return;
        }

        if (client.player == null || client.getConnection() == null) {
            return;
        }

        if (chatAttempts >= CHAT_MAX_ATTEMPTS || tickCounter < nextChatAttemptTick) {
            return;
        }

        chatAttempts++;
        nextChatAttemptTick = tickCounter + CHAT_RETRY_TICKS;

        try {
            // sendCommand() перехватывает Fabric и падает до готовности диспетчера,
            // поэтому отправляем готовый пакет напрямую.
            client.getConnection().send(new ServerboundChatCommandPacket("login " + password));
            LOGGER.info("AuthMe: отправил /login напрямую (попытка {} из {}).", chatAttempts, CHAT_MAX_ATTEMPTS);
        } catch (Exception ex) {
            LOGGER.warn("AuthMe: не удалось отправить /login: {}", ex.toString());
        }
    }

    /**
     * Возвращает true, если на экране сейчас диалог, который мод обрабатывает
     * (или намеренно пропускает), чтобы не дублировать его чат-фолбэком.
     */
    private boolean handleDialog(Minecraft client) {
        Screen screen = client.gui.screen();
        if (screen == null) {
            lastDialogScreen = null;
            dialogAttempts = 0;
            return false;
        }

        if (!(screen instanceof DialogScreen<?>)) {
            lastDialogScreen = null;
            dialogAttempts = 0;
            return false;
        }

        List<AbstractWidget> widgets = collectWidgets(screen);
        List<EditBox> fields = new ArrayList<>();
        List<Button> buttons = new ArrayList<>();
        for (AbstractWidget widget : widgets) {
            if (widget instanceof EditBox box) {
                fields.add(box);
            } else if (widget instanceof Button button) {
                buttons.add(button);
            }
        }

        String title = screen.getTitle().getString();

        if (screen != lastDialogScreen) {
            List<String> buttonTexts = new ArrayList<>();
            for (Button button : buttons) {
                buttonTexts.add(button.getMessage().getString());
            }
            LOGGER.info("AuthMe: открыт диалог «{}» — виджетов={}, полей={}, кнопок={} {}.",
                    title, widgets.size(), fields.size(), buttons.size(), buttonTexts);
            lastDialogScreen = screen;
        }

        if (fields.isEmpty()) {
            // Диалог без полей (сообщение/предупреждение) — чат не трогаем.
            return true;
        }

        if (isRegistration(title, fields, buttons)) {
            if (screen != lastDialogScreen) {
                LOGGER.info("AuthMe: открыт диалог регистрации — не трогаю, регистрация выполняется вручную.");
            }
            lastDialogScreen = screen;
            return true;
        }

        sawLoginDialog = true;

        if (screen == lastDialogScreen && dialogAttempts >= 3) {
            return true;
        }

        if (screen == lastDialogScreen && tickCounter - lastDialogActTick < DIALOG_RETRY_TICKS) {
            return true;
        }

        lastDialogScreen = screen;
        lastDialogActTick = tickCounter;
        dialogAttempts++;

        for (EditBox field : fields) {
            field.setValue(password);
        }

        Button confirm = pickConfirmButton(buttons);
        if (confirm == null) {
            LOGGER.warn("AuthMe: диалог входа открыт, но кнопка подтверждения не найдена.");
            return true;
        }

        LOGGER.info("AuthMe: диалог «{}» — пароль подставлен, нажимаю «{}».",
                title, confirm.getMessage().getString());
        try {
            confirm.onPress(null);
        } catch (Exception ex) {
            LOGGER.warn("AuthMe: не удалось нажать кнопку диалога: {}", ex.toString());
        }
        return true;
    }

    private static boolean isRegistration(String title, List<EditBox> fields, List<Button> buttons) {
        String lowerTitle = title.toLowerCase(Locale.ROOT);
        if (lowerTitle.contains("регистрац") || lowerTitle.contains("register")) {
            return true;
        }
        if (fields.size() >= 2) {
            return true;
        }
        for (Button button : buttons) {
            String text = button.getMessage().getString().toLowerCase(Locale.ROOT);
            if (text.contains("зарегистр") || text.contains("register")) {
                return true;
            }
        }
        return false;
    }

    private static Button pickConfirmButton(List<Button> buttons) {
        for (Button button : buttons) {
            String text = button.getMessage().getString().toLowerCase(Locale.ROOT);
            if (text.contains("войти") || text.contains("вход") || text.contains("login")
                    || text.contains("submit") || text.contains("продолж")) {
                return button;
            }
        }
        for (Button button : buttons) {
            String text = button.getMessage().getString().toLowerCase(Locale.ROOT);
            if (text.contains("отмен") || text.contains("cancel") || text.contains("закрыть")
                    || text.contains("close") || text.contains("esc")) {
                continue;
            }
            return button;
        }
        return null;
    }

    /** Рекурсивно собирает все виджеты экрана, включая вложенные в layout'ы и контейнеры. */
    private static List<AbstractWidget> collectWidgets(Object element) {
        List<AbstractWidget> out = new ArrayList<>();
        collect(element, out);
        return out;
    }

    private static void collect(Object element, List<AbstractWidget> out) {
        if (element instanceof Layout layout) {
            layout.visitWidgets(widget -> collect(widget, out));
            return;
        }
        if (element instanceof AbstractWidget widget) {
            if (!containsIdentity(out, widget)) {
                out.add(widget);
            }
            // Контейнеры (например, ScrollableLayout$Container) держат реальные
            // поля и кнопки внутри себя — обязательно заходим в children().
            if (widget instanceof ContainerEventHandler container) {
                List<? extends GuiEventListener> children = container.children();
                if (children != null) {
                    for (GuiEventListener child : children) {
                        collect(child, out);
                    }
                }
            }
            return;
        }
        if (element instanceof ContainerEventHandler container) {
            List<? extends GuiEventListener> children = container.children();
            if (children == null) {
                return;
            }
            for (GuiEventListener child : children) {
                collect(child, out);
            }
        }
    }

    private static boolean containsIdentity(List<AbstractWidget> list, AbstractWidget widget) {
        for (AbstractWidget existing : list) {
            if (existing == widget) {
                return true;
            }
        }
        return false;
    }

    private void onChatMessage(String raw) {
        if (password == null) {
            return;
        }

        String text = raw.toLowerCase(Locale.ROOT);

        if (isLoginSuccess(text)) {
            authenticated = true;
            LOGGER.info("AuthMe: сервер подтвердил вход.");
            return;
        }

        if (text.contains("уже авторизован") || text.contains("already logged in")
                || text.contains("already authenticated")) {
            authenticated = true;
            LOGGER.info("AuthMe: уже авторизован, вход не требуется.");
            return;
        }

        if (isWrongPassword(text)) {
            authenticated = false;
            chatAttempts = CHAT_MAX_ATTEMPTS;
            dialogAttempts = 3;
            LOGGER.warn("AuthMe: сервер отклонил пароль.");
            return;
        }

        if (text.contains("введите пароль") || text.contains("please log in")
                || text.contains("please login") || text.contains("/login <")) {
            LOGGER.info("AuthMe: сервер просит пароль: {}", raw);
        }
    }

    private static boolean isLoginSuccess(String text) {
        return (text.contains("успешно") && (text.contains("вош") || text.contains("авториз")))
                || text.contains("logged in successfully")
                || text.contains("successfully logged in")
                || text.contains("login successful")
                || text.contains("successfully authenticated");
    }

    private static boolean isWrongPassword(String text) {
        return text.contains("неверный пароль")
                || text.contains("неправильный пароль")
                || text.contains("wrong password")
                || text.contains("incorrect password");
    }
}