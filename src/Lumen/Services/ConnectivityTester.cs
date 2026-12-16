using System.Net.Http;

namespace Lumen.Services;

public sealed class ConnectivityTester
{
    public async Task<ConnectionResult> CheckAsync(string name, string url, CancellationToken cancellationToken)
    {
        var startedAt = DateTime.UtcNow;
        try
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = true };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 Lumen/1.0");
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var elapsed = (int)(DateTime.UtcNow - startedAt).TotalMilliseconds;
            var final = response.RequestMessage?.RequestUri;
            bool valid = response.IsSuccessStatusCode && final?.Scheme == "https" &&
                (final.Host == new Uri(url).Host || (name == "YouTube" && final.Host == "consent.youtube.com"));
            return new ConnectionResult(name, valid, $"{(int)response.StatusCode} · {elapsed} мс");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ConnectionResult(name, false, "Тайм-аут");
        }
        catch (Exception ex)
        {
            return new ConnectionResult(name, false, ex.InnerException?.Message ?? ex.Message);
        }
    }
}

public sealed record ConnectionResult(string Name, bool IsReachable, string Details);
