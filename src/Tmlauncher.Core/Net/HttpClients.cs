using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Tmlauncher.Core.Net;

/// <summary>
/// Единая фабрика HttpClient для лаунчера.
///
/// Зачем свои настройки:
/// - На Windows в системе может быть включена проверка отзыва сертификата
///   (`CertificateRevocation = 1`), а OCSP/CRL-серверы у части CDN недоступны.
///   Тогда TLS-рукопожатие падает с `CRYPT_E_REVOCATION_OFFLINE` и лаунчер
///   показывает «The SSL connection could not be established». Для загрузки
///   файлов игры/модов проверка отзыва не нужна — отключаем её явно.
/// - Часть адресов из DNS-ответа может «чёрной дырой» не отвечать на SYN.
///   Обычный HttpClient ждёт таймаут первого адреса и не пробует остальные,
///   поэтому соединение висит 10–15 секунд. Здесь адреса пробуются
///   параллельно и берётся первый ответивший (happy eyeballs).
/// - На нестабильных каналах отдельное TLS-рукопожатие может «зависнуть».
///   GET/HEAD повторяем несколько раз — это избавляет от случайных сбоев.
/// - Фиксируем TLS 1.2/1.3 и включаем сжатие.
/// </summary>
public static class HttpClients
{
    /// <summary>Сколько ждать соединения с одним адресом, прежде чем сдаться.</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);

    public static HttpClient Create(TimeSpan? timeout = null)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = ConnectTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectCallback = ConnectFastestAsync,
            SslOptions = new SslClientAuthenticationOptions
            {
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            },
        };

        var retry = new RetryHandler
        {
            InnerHandler = handler,
        };

        return new HttpClient(retry)
        {
            Timeout = timeout ?? TimeSpan.FromMinutes(5),
        };
    }

    /// <summary>
    /// Подключается к первому ответившему адресу хоста. Если один адрес
    /// «висит», остальные пробуются одновременно, а не после таймаута.
    /// </summary>
    private static async ValueTask<Stream> ConnectFastestAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken)
            .ConfigureAwait(false);

        if (addresses.Length == 0)
            throw new HttpRequestException($"Не удалось определить адрес {context.DnsEndPoint.Host}.");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var attempts = new List<Task<Socket>>(addresses.Length);

        foreach (var address in addresses)
        {
            attempts.Add(ConnectAsync(address, context.DnsEndPoint.Port, linked.Token));
        }

        Exception? lastError = null;
        while (attempts.Count > 0)
        {
            var finished = await Task.WhenAny(attempts).ConfigureAwait(false);
            attempts.Remove(finished);

            try
            {
                var socket = await finished.ConfigureAwait(false);
                // Остальные попытки больше не нужны.
                linked.Cancel();
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        throw new HttpRequestException(
            $"Не удалось подключиться к {context.DnsEndPoint.Host}:{context.DnsEndPoint.Port}.",
            lastError);
    }

    private static async Task<Socket> ConnectAsync(IPAddress address, int port, CancellationToken ct)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };

        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), ct).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

/// <summary>
/// Повторяет GET/HEAD при сетевом сбое. Тело запроса не переотправляется,
/// поэтому POST/PUT не трогаем. Нужен из-за «плавающих» обрывов TLS и
/// таймаутов соединения: единичный сбой не должен ронять установку игры.
/// </summary>
internal sealed class RetryHandler : DelegatingHandler
{
    private const int MaxAttempts = 3;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var attempts = request.Method == HttpMethod.Get || request.Method == HttpMethod.Head
            ? MaxAttempts
            : 1;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < attempts
                                       && !cancellationToken.IsCancellationRequested
                                       && IsTransient(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private static bool IsTransient(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case HttpRequestException:
                case IOException:
                case SocketException:
                case TimeoutException:
                case System.Security.Authentication.AuthenticationException:
                    return true;
                case TaskCanceledException:
                    // Отмена по таймауту самого HttpClient, а не пользователем.
                    return true;
            }
        }

        return false;
    }
}