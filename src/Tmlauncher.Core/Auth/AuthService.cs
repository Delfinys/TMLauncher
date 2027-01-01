using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using CmlLib.Core.Auth;
using CmlLib.Core.Auth.Microsoft;
using CmlLib.Core.Auth.Microsoft.Serialization;
using CmlLib.Core.Auth.Microsoft.Sessions;
using Microsoft.Identity.Client;
using Tmlauncher.Core.Config;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Net;
using XboxAuthNet.Game.Accounts;
using XboxAuthNet.Game.Accounts.JsonStorage;
using XboxAuthNet.Game.Serialization;

namespace Tmlauncher.Core.Auth;

public enum AuthMode
{
    Offline,
    Microsoft
}

public sealed class AuthResult
{
    public bool Success { get; init; }
    public MSession? Session { get; init; }
    public string? Error { get; init; }
    public string Username => Session?.Username ?? "";
}

/// <summary>
/// Вход в игру: offline (пиратский) и Microsoft (лицензия).
///
/// Лицензия:
///  - «Браузер» — встроенный CodeFlow CmlLib: открывает системный браузер,
///    работает с публичным клиентом Minecraft без настройки Azure.
///  - «Код устройства» — MSAL device code + ручная цепочка Xbox Live → XSTS →
///    Minecraft. Требует свой Azure Client ID (auth.microsoftClientId).
///
/// Токены хранятся в DPAPI-защищённых файлах (accounts.dat / ms-token.dat).
/// </summary>
public sealed class AuthService : IDisposable
{
    private const string XboxScope = "XboxLive.signin offline_access";

    private readonly PathService _paths;
    private readonly ConfigService _config;
    private readonly LauncherLog _log;
    private readonly HttpClient _http = HttpClients.Create(TimeSpan.FromSeconds(30));

    private JELoginHandler? _loginHandler;

    public AuthService(PathService paths, ConfigService config, LauncherLog log)
    {
        _paths = paths;
        _config = config;
        _log = log;
    }

    public MSession? CurrentSession { get; private set; }
    public AuthMode CurrentMode { get; private set; } = AuthMode.Offline;

    public event EventHandler<string>? StatusChanged;

    // ================= Offline =================

    public static bool IsValidUsername(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length is >= 3 and <= 16
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    public AuthResult LoginOffline(string username)
    {
        if (!IsValidUsername(username))
            return new AuthResult { Success = false, Error = "Ник: 3–16 символов, только латиница, цифры и _." };

        CurrentSession = MSession.CreateOfflineSession(username.Trim());
        CurrentMode = AuthMode.Offline;
        _log.Info($"Вход offline: {CurrentSession.Username}");
        StatusChanged?.Invoke(this, $"Вход выполнен: {CurrentSession.Username}");
        return new AuthResult { Success = true, Session = CurrentSession };
    }

    // ================= Microsoft: браузер =================

    private JELoginHandler LoginHandler
    {
        get
        {
            if (_loginHandler is not null)
                return _loginHandler;

            var storage = new DpapiJsonStorage(_paths.AccountsFile);
            var accountManager = new JsonXboxGameAccountManager(
                storage,
                JEGameAccount.FromSessionStorage,
                new JsonSerializerOptions(JsonXboxGameAccountManager.DefaultSerializerOption)
                {
                    TypeInfoResolver = JsonTypeInfoResolver.Combine(
                        MicrosoftAuthJsonContext.Default,
                        XboxGameJsonContext.Default)
                });

            _loginHandler = new JELoginHandlerBuilder
                {
                    // Свой HttpClient: без проверки отзыва сертификата (см. HttpClients),
                    // иначе вход Microsoft падает с «The SSL connection could not be established».
                    HttpClient = _http,
                }
                .WithAccountManager(accountManager)
                .Build();

            return _loginHandler;
        }
    }

    /// <summary>Вход через системный браузер. Работает без Azure-регистрации.</summary>
    public async Task<AuthResult> LoginMicrosoftBrowserAsync(CancellationToken ct = default)
    {
        try
        {
            StatusChanged?.Invoke(this, "Открываю окно входа Microsoft…");
            var session = await LoginHandler.AuthenticateInteractively();
            return CompleteMicrosoftLogin(session);
        }
        catch (Exception ex)
        {
            _log.Error("Вход Microsoft (браузер) не удался", ex);
            return new AuthResult { Success = false, Error = Humanize(ex) };
        }
    }

    /// <summary>Тихий вход для ранее сохранённого браузерного аккаунта.</summary>
    public async Task<AuthResult> LoginMicrosoftSilentAsync(CancellationToken ct = default)
    {
        try
        {
            if (LoginHandler.AccountManager.GetAccounts().Count == 0)
                return new AuthResult { Success = false, Error = "Нет сохранённых аккаунтов." };

            var session = await LoginHandler.AuthenticateSilently();
            return CompleteMicrosoftLogin(session);
        }
        catch (Exception ex)
        {
            _log.Warn($"Тихий вход не удался: {ex.Message}");
            return new AuthResult { Success = false, Error = Humanize(ex) };
        }
    }

    public async Task SignOutMicrosoftAsync()
    {
        try
        {
            await LoginHandler.Signout();
        }
        catch (Exception ex)
        {
            _log.Warn($"Выход не удался: {ex.Message}");
        }
        ClearDeviceCodeCache();
        CurrentSession = null;
        CurrentMode = AuthMode.Offline;
    }

    /// <summary>Сбросить текущую сессию (offline-выход). Сохранённые токены не удаляются.</summary>
    public void ClearSession()
    {
        CurrentSession = null;
        CurrentMode = AuthMode.Offline;
        _log.Info("Сессия очищена.");
    }

    public string? LastMicrosoftUsername
    {
        get
        {
            try
            {
                return LoginHandler.AccountManager.GetAccounts()
                    .OfType<JEGameAccount>()
                    .Select(a => a.Profile?.Username)
                    .FirstOrDefault(n => !string.IsNullOrEmpty(n));
            }
            catch
            {
                return null;
            }
        }
    }

    // ================= Microsoft: device code =================

    public bool DeviceCodeAvailable =>
        !string.IsNullOrWhiteSpace(_config.Config.Auth.MicrosoftClientId);

    /// <summary>Вход по коду устройства. Нужен свой Azure Client ID.</summary>
    public async Task<AuthResult> LoginMicrosoftDeviceCodeAsync(
        Action<DeviceCodeResult> onCode,
        CancellationToken ct = default)
    {
        if (!DeviceCodeAvailable)
        {
            return new AuthResult
            {
                Success = false,
                Error = "Для входа по коду нужен свой Azure Client ID (auth.microsoftClientId в launcher.json). " +
                        "Пока используйте вход через браузер."
            };
        }

        try
        {
            StatusChanged?.Invoke(this, "Запрашиваю код устройства…");
            var app = BuildMsalApp();
            var result = await app.AcquireTokenWithDeviceCode(
                    new[] { XboxScope },
                    code =>
                    {
                        _log.Info($"Device code: {code.UserCode} → {code.VerificationUrl}");
                        onCode(code);
                        return Task.CompletedTask;
                    })
                .ExecuteAsync(ct);

            StatusChanged?.Invoke(this, "Вход в Xbox Live…");
            var session = await ExchangeMicrosoftTokenAsync(result.AccessToken, ct);
            return CompleteMicrosoftLogin(session);
        }
        catch (Exception ex)
        {
            _log.Error("Вход по коду устройства не удался", ex);
            return new AuthResult { Success = false, Error = Humanize(ex) };
        }
    }

    private IPublicClientApplication BuildMsalApp()
    {
        var cachePath = Path.Combine(_paths.AppDataDirectory, "ms-token.dat");
        var app = PublicClientApplicationBuilder
            .Create(_config.Config.Auth.MicrosoftClientId.Trim())
            .WithTenantId("consumers")
            .WithRedirectUri("http://localhost")
            .Build();

        app.UserTokenCache.SetBeforeAccess(args =>
        {
            var node = ReadProtectedJson(cachePath);
            if (node is not null)
                args.TokenCache.DeserializeMsalV3(Encoding.UTF8.GetBytes(node.ToJsonString()));
        });

        app.UserTokenCache.SetAfterAccess(args =>
        {
            if (!args.HasStateChanged)
                return;
            var json = args.TokenCache.SerializeMsalV3();
            WriteProtectedJson(cachePath, JsonNode.Parse(json));
        });

        return app;
    }

    private void ClearDeviceCodeCache()
    {
        var cachePath = Path.Combine(_paths.AppDataDirectory, "ms-token.dat");
        try { if (File.Exists(cachePath)) File.Delete(cachePath); } catch { /* ignore */ }
    }

    /// <summary>Microsoft-токен → Xbox Live → XSTS → Minecraft → профиль.</summary>
    private async Task<MSession> ExchangeMicrosoftTokenAsync(string microsoftToken, CancellationToken ct)
    {
        // 1. Xbox Live user authenticate
        using var xblResponse = await _http.PostAsJsonAsync(
            "https://user.auth.xboxlive.com/user/authenticate",
            new
            {
                Properties = new
                {
                    SiteName = "user.auth.xboxlive.com",
                    RpsTicket = $"d={microsoftToken}"
                },
                RelyingParty = "http://auth.xboxlive.com",
                TokenType = "JWT"
            }, ct);
        xblResponse.EnsureSuccessStatusCode();
        var xbl = await xblResponse.Content.ReadFromJsonAsync<XboxTokenResponse>(ct)
                  ?? throw new InvalidOperationException("Xbox Live вернул пустой ответ.");

        var userHash = xbl.DisplayClaims?.Xui?.FirstOrDefault()?.Uhs
                       ?? throw new InvalidOperationException("Xbox Live не вернул user hash.");

        // 2. XSTS
        using var xstsResponse = await _http.PostAsJsonAsync(
            "https://xsts.auth.xboxlive.com/xsts/authorize",
            new
            {
                Properties = new { UserTokens = new[] { xbl.Token }, SandboxId = "RETAIL" },
                RelyingParty = "rp://api.minecraftservices.com/",
                TokenType = "JWT"
            }, ct);

        if (!xstsResponse.IsSuccessStatusCode)
        {
            var body = await xstsResponse.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(ExplainXstsError(body));
        }

        var xsts = await xstsResponse.Content.ReadFromJsonAsync<XboxTokenResponse>(ct)
                   ?? throw new InvalidOperationException("XSTS вернул пустой ответ.");

        // 3. Minecraft login
        using var mcResponse = await _http.PostAsJsonAsync(
            "https://api.minecraftservices.com/authentication/login_with_xbox",
            new { identityToken = $"XBL3.0 x={userHash};{xsts.Token}" }, ct);
        mcResponse.EnsureSuccessStatusCode();
        var mc = await mcResponse.Content.ReadFromJsonAsync<MinecraftTokenResponse>(ct)
                 ?? throw new InvalidOperationException("Minecraft вернул пустой ответ.");

        // 4. Профиль (проверяет наличие игры и даёт ник/UUID)
        using var profileRequest = new HttpRequestMessage(
            HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
        profileRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", mc.AccessToken);

        using var profileResponse = await _http.SendAsync(profileRequest, ct);
        if (!profileResponse.IsSuccessStatusCode)
            throw new InvalidOperationException(
                "На аккаунте нет Minecraft: Java Edition (или профиль недоступен).");

        var profile = await profileResponse.Content.ReadFromJsonAsync<MinecraftProfile>(ct)
                      ?? throw new InvalidOperationException("Профиль Minecraft пуст.");

        return new MSession
        {
            AccessToken = mc.AccessToken,
            Username = profile.Name,
            UUID = profile.Id,
            UserType = "msa",
            Xuid = xsts.DisplayClaims?.Xui?.FirstOrDefault()?.Xid
        };
    }

    private static string ExplainXstsError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var xerr = doc.RootElement.TryGetProperty("XErr", out var e) ? e.GetInt64() : 0;
            return xerr switch
            {
                2148916233 => "У аккаунта нет Xbox-профиля. Создайте его на xbox.com.",
                2148916235 => "Xbox Live недоступен в вашем регионе.",
                2148916236 or 2148916237 => "Требуется проверка возраста на xbox.com.",
                2148916238 => "Детский аккаунт должен быть добавлен в семью Microsoft.",
                _ => $"XSTS отказал (код {xerr})."
            };
        }
        catch
        {
            return "XSTS отказал при авторизации.";
        }
    }

    private AuthResult CompleteMicrosoftLogin(MSession session)
    {
        CurrentSession = session;
        CurrentMode = AuthMode.Microsoft;
        _log.Info($"Вход Microsoft: {session.Username} ({session.UUID})");
        StatusChanged?.Invoke(this, $"Вход выполнен: {session.Username}");
        return new AuthResult { Success = true, Session = session };
    }

    private static string Humanize(Exception ex) => ex switch
    {
        MsalClientException { ErrorCode: "authentication_canceled" } => "Вход отменён.",
        MsalServiceException m => $"Ошибка Microsoft: {m.Message}",
        OperationCanceledException => "Вход не завершён: истекло время ожидания. Проверьте интернет и попробуйте ещё раз.",
        HttpRequestException => "Не удалось связаться с сервером Microsoft. Проверьте интернет и повторите попытку.",
        _ => ex.Message
    };

    // ================= Аватар =================

    public string GetAvatarUrl(MSession? session)
    {
        if (session is null || string.IsNullOrWhiteSpace(session.Username))
            return "pack://application:,,,/Assets/Brand/logo.png";

        var key = string.IsNullOrWhiteSpace(session.UUID) ? session.Username : session.UUID.Replace("-", "");
        return $"https://mc-heads.net/avatar/{Uri.EscapeDataString(key)}/128";
    }

    public void Dispose() => _http.Dispose();

    // ================= DPAPI helpers =================

    private static readonly byte[] Entropy = "TihomiryeLauncher/v1"u8.ToArray();

    private static JsonNode? ReadProtectedJson(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            var encrypted = File.ReadAllBytes(path);
            var plain = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            return JsonNode.Parse(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            try { File.Delete(path); } catch { /* ignore */ }
            return null;
        }
    }

    private static void WriteProtectedJson(string path, JsonNode? node)
    {
        if (node is null)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var plain = Encoding.UTF8.GetBytes(node.ToJsonString());
        var encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);

        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, encrypted);
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }
}

/// <summary>IJsonStorage с шифрованием DPAPI (только текущий пользователь Windows).</summary>
internal sealed class DpapiJsonStorage : IJsonStorage
{
    private readonly string _path;

    public DpapiJsonStorage(string path) => _path = path;

    public JsonNode? ReadAsJsonNode() => ReadProtectedJson(_path);

    public void Write(JsonNode node, JsonSerializerOptions? serializerOptions) =>
        WriteProtectedJson(_path, node);

    private static JsonNode? ReadProtectedJson(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            var encrypted = File.ReadAllBytes(path);
            var plain = ProtectedData.Unprotect(encrypted, AuthServiceEntropy, DataProtectionScope.CurrentUser);
            return JsonNode.Parse(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            try { File.Delete(path); } catch { /* ignore */ }
            return null;
        }
    }

    private static void WriteProtectedJson(string path, JsonNode? node)
    {
        if (node is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var plain = JsonSerializer.SerializeToUtf8Bytes(node);
        var encrypted = ProtectedData.Protect(plain, AuthServiceEntropy, DataProtectionScope.CurrentUser);

        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, encrypted);
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }

    private static readonly byte[] AuthServiceEntropy = "TihomiryeLauncher/v1"u8.ToArray();
}

// ================= DTO ответов Microsoft/Xbox/Minecraft =================

internal sealed class XboxTokenResponse
{
    [JsonPropertyName("Token")] public string Token { get; set; } = "";
    [JsonPropertyName("DisplayClaims")] public XboxDisplayClaims? DisplayClaims { get; set; }
}

internal sealed class XboxDisplayClaims
{
    [JsonPropertyName("xui")] public List<XboxUserInfo>? Xui { get; set; }
}

internal sealed class XboxUserInfo
{
    [JsonPropertyName("uhs")] public string? Uhs { get; set; }
    [JsonPropertyName("xid")] public string? Xid { get; set; }
}

internal sealed class MinecraftTokenResponse
{
    [JsonPropertyName("access_token")] public string AccessToken { get; set; } = "";
    [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
}

internal sealed class MinecraftProfile
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
}
