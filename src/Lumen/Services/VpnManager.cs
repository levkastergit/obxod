using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.Json;

namespace Lumen.Services;

internal sealed record VpnState(string Local, string ExitId, bool Online, bool Server, bool Running, JsonElement Status)
{
    public string Resolve(string input)
    {
        if (!IPAddress.TryParse(input, out var address) || address.ToString() != input ||
            address.GetAddressBytes() is not [100, >= 64 and <= 127, _, _] || input == Local)
            throw new InvalidOperationException("Введите IPv4 другого ПК из вашей сети Tailscale.");
        if (Status.TryGetProperty("Peer", out var peers) && peers.ValueKind == JsonValueKind.Object)
            foreach (var item in peers.EnumerateObject())
            {
                var peer = item.Value;
                if (peer.TryGetProperty("TailscaleIPs", out var ips) && ips.ValueKind == JsonValueKind.Array &&
                    ips.EnumerateArray().Any(ip => ip.GetString() == input) &&
                    peer.TryGetProperty("ExitNodeOption", out var option) && option.GetBoolean() &&
                    peer.TryGetProperty("Online", out var online) && online.GetBoolean())
                    return peer.GetProperty("ID").GetString()!;
            }
        throw new InvalidOperationException("Сервер недоступен. Проверьте адрес и разрешение Exit Node в Tailscale.");
    }
}

internal sealed class VpnManager
{
    private static readonly string Cli = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");

    private static async Task<string> Run(params string[] args)
    {
        if (!File.Exists(Cli)) throw new InvalidOperationException("Установите Tailscale, войдите в свою сеть и нажмите «Обновить».");
        using var p = new Process { StartInfo = new(Cli) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        }};
        foreach (var arg in args) p.StartInfo.ArgumentList.Add(arg);
        p.Start();
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(12));
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!p.HasExited) p.Kill();
            throw new TimeoutException("Tailscale не ответил. Проверьте состояние в трее.");
        }
        if (p.ExitCode != 0)
            throw new InvalidOperationException("Команда Tailscale не выполнена. Проверьте вход и права управления сетью.");
        await error;
        return await output;
    }

    public async Task<VpnState> Read()
    {
        using var status = JsonDocument.Parse(await Run("status", "--json"));
        using var prefs = JsonDocument.Parse(await Run("debug", "prefs"));
        return Parse(status.RootElement, prefs.RootElement);
    }

    internal static VpnState Parse(JsonElement status, JsonElement prefs)
    {
        var running = status.GetProperty("BackendState").GetString() == "Running";
        var local = status.TryGetProperty("TailscaleIPs", out var ips) && ips.ValueKind == JsonValueKind.Array
            ? ips.EnumerateArray().Select(i => i.GetString()).FirstOrDefault(ip => ip?.StartsWith("100.") == true) : null;
        var server = prefs.TryGetProperty("AdvertiseRoutes", out var routes) && routes.ValueKind == JsonValueKind.Array &&
            routes.EnumerateArray().Any(r => r.GetString() is "0.0.0.0/0" or "::/0");
        var id = prefs.GetProperty("ExitNodeID").GetString() ?? "";
        var online = status.TryGetProperty("ExitNodeStatus", out var node) && node.ValueKind == JsonValueKind.Object &&
            node.GetProperty("ID").GetString() == id && node.GetProperty("Online").GetBoolean();
        return new(local ?? "", id, online, server, running, status.Clone());
    }

    public static Task SetServer(bool enabled) => Run("set", enabled ? "--advertise-exit-node=true" : "--advertise-exit-node=false");
    public static Task SetClient(string address) => Run("set", "--exit-node=" + address);
}
