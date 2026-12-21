using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace Lumen.Services;

internal static class SpeedProbe
{
    internal static readonly string[] Targets =
    [
        "https://pkgs.tailscale.com/stable/tailscale-setup-latest-amd64.msi",
        "https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-win-x64.zip"
    ];

    internal const int Bytes = 16 * 1024 * 1024;
    internal record Sample(double? Rate, string Details);

    internal static async Task<Sample> Download(string url, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        try
        {
            // Each sample uses a fresh connection, including after a strategy switch.
            using var client = new HttpClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new RangeHeaderValue(0, Bytes - 1);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            var watch = Stopwatch.StartNew();
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.PartialContent ||
                response.Content.Headers.ContentRange is not { From: 0, To: Bytes - 1 })
                return new(null, $"HTTP {(int)response.StatusCode}, диапазон не получен");
            using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buffer = new byte[65536];
            var count = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            var first = watch.ElapsedMilliseconds;
            while (count < Bytes)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, Bytes - count)), ct).ConfigureAwait(false);
                if (read == 0) return new(null, "обрыв");
                count += read;
            }
            var rate = Bytes * 8 / watch.Elapsed.TotalSeconds / 1e6;
            return new(rate, $"{rate:F1} ({first} мс)");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new(null, "тайм-аут"); }
        catch (HttpRequestException ex) { return new(null, ex.HttpRequestError.ToString()); }
        catch (System.IO.IOException) { return new(null, "обрыв"); }
    }

    internal static string Summary(List<Sample> samples)
    {
        var rates = samples.Where(s => s.Rate.HasValue).Select(s => s.Rate!.Value).Order().ToArray();
        var median = rates.Length == 3 ? $"{rates[1]:F1}" : "недостаточно данных";
        return $"{string.Join(" / ", samples.Select(s => s.Details))} · медиана {median}";
    }
}
