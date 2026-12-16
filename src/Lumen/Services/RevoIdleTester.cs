using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Lumen.Services;

internal static class RevoIdleTester
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.Zero, AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(12),
        MaxResponseContentBufferSize = 8192
    };

    public static Task<ConnectionResult> CheckServerAsync(CancellationToken token = default) =>
        CheckAsync(new Uri("https://revo.wsonigaming.com/healthcheck"), root => !root.EnumerateObject().Any(), token);

    public static Task<ConnectionResult> CheckTimeAsync(CancellationToken token = default) =>
        CheckAsync(new Uri("https://time.onigaming.com/"), root =>
            root.TryGetProperty("dateTime", out var time) && time.ValueKind == JsonValueKind.String && time.TryGetDateTime(out _), token);

    private static async Task<ConnectionResult> CheckAsync(Uri endpoint, Func<JsonElement, bool> isExpected, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            using var response = await Client.GetAsync(endpoint, token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return new(endpoint.Host, false, $"HTTP {(int)response.StatusCode}");
            }

            var body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind == JsonValueKind.Object && isExpected(json.RootElement))
            {
                return new(endpoint.Host, true, $"Есть ответ · {timer.ElapsedMilliseconds} мс");
            }
        }
        catch (OperationCanceledException)
        {
            return new(endpoint.Host, false, "Тайм-аут");
        }
        catch (HttpRequestException ex)
        {
            var details = ex.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => "Ошибка DNS",
                HttpRequestError.SecureConnectionError => "Ошибка защищённого соединения",
                HttpRequestError.ConfigurationLimitExceeded => "Слишком большой ответ",
                _ => "Ошибка соединения"
            };
            return new(endpoint.Host, false, details);
        }
        catch (JsonException)
        {
            // A block page can return HTTP 200 instead of the game's JSON.
        }
        return new(endpoint.Host, false, "Неожиданный ответ");
    }
}
