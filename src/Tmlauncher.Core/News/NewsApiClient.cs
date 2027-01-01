using System.Net.Http.Json;
using Tmlauncher.Core.Json;
using Tmlauncher.Core.Logging;
using Tmlauncher.Core.Models;
using Tmlauncher.Core.Net;

namespace Tmlauncher.Core.News;

/// <summary>
/// Клиент новостей сайта: GET {apiUrl}?limit=N.
/// Ответ: { success, count, data: [{ title, excerpt, categoryName, webUrl, dateText, publishedAt, ... }] }.
///
/// Ошибки не пробрасываются в UI: клиент пишет их в лог и возвращает пустой список,
/// чтобы главная осталась на заглушках из news.placeholders.
/// </summary>
public sealed class NewsApiClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly LauncherLog _log;

    public NewsApiClient(LauncherLog log)
    {
        _log = log;
        _http = HttpClients.Create(TimeSpan.FromSeconds(60));
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("TihomiryeLauncher/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    /// <summary>
    /// Загружает свежие новости. Пустой список означает «нет данных или ошибка» —
    /// вызывающий код в этом случае оставляет заглушки.
    /// </summary>
    public async Task<IReadOnlyList<NewsItemConfig>> GetLatestAsync(
        string apiUrl,
        int limit,
        TimeSpan timeout,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiUrl))
            return Array.Empty<NewsItemConfig>();

        try
        {
            var uri = BuildRequestUri(apiUrl, limit);

            using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            requestCts.CancelAfter(timeout);

            using var response = await _http
                .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, requestCts.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var payload = await response.Content
                .ReadFromJsonAsync<NewsApiResponse>(AppJson.Compact, requestCts.Token)
                .ConfigureAwait(false);

            if (payload?.Data is not { Count: > 0 })
                return Array.Empty<NewsItemConfig>();

            return payload.Data
                .Where(item => !string.IsNullOrWhiteSpace(item.Title))
                .Select(item => new NewsItemConfig
                {
                    Title = item.Title!.Trim(),
                    Summary = item.Excerpt?.Trim() ?? "",
                    Date = item.DateText?.Trim() ?? "",
                    PublishedAt = item.PublishedAt?.Trim() ?? "",
                    Url = item.WebUrl?.Trim() ?? "",
                    Tag = FirstNonEmpty(item.CategoryName, item.Category),
                })
                .ToList();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Отмена вызывающим кодом — не ошибка, пусть обработает он.
            throw;
        }
        catch (Exception ex)
        {
            _log.Warn($"Новости не загружены с {apiUrl}: {ex.Message}");
            return Array.Empty<NewsItemConfig>();
        }
    }

    /// <summary>
    /// Выставляет ?limit=N по news.maxItems, сохраняя остальные параметры адреса.
    /// </summary>
    private static Uri BuildRequestUri(string apiUrl, int limit)
    {
        var uri = new Uri(apiUrl, UriKind.Absolute);

        var parts = uri.Query
            .TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(part => !part.StartsWith("limit=", StringComparison.OrdinalIgnoreCase))
            .ToList();

        parts.Add($"limit={Math.Clamp(limit, 1, 30)}");

        return new UriBuilder(uri) { Query = string.Join("&", parts) }.Uri;
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }

        return "";
    }

    public void Dispose() => _http.Dispose();

    private sealed class NewsApiResponse
    {
        public bool Success { get; set; }
        public int Count { get; set; }
        public List<NewsApiItem>? Data { get; set; }
    }

    private sealed class NewsApiItem
    {
        public string? Title { get; set; }
        public string? Excerpt { get; set; }
        public string? Category { get; set; }
        public string? CategoryName { get; set; }
        public string? DateText { get; set; }
        public string? PublishedAt { get; set; }
        public string? WebUrl { get; set; }
    }
}
