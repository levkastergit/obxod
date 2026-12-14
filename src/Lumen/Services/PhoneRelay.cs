using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Lumen.Services;

internal record HomeNetwork(string Name, IPAddress Address, int Prefix)
{
    public override string ToString() => $"{Name} · {Address}";

    public static IEnumerable<HomeNetwork> Available()
    {
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)) continue;

            foreach (var entry in adapter.GetIPProperties().UnicastAddresses)
            {
                if (entry.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var b = entry.Address.GetAddressBytes();
                int minimum = b[0] switch
                {
                    10 => 8,
                    172 when b[1] is >= 16 and <= 31 => 12,
                    192 when b[1] == 168 => 16,
                    _ => 33
                };
                if (entry.PrefixLength >= minimum && entry.PrefixLength <= 30)
                    yield return new(adapter.Name, entry.Address, entry.PrefixLength);
            }
        }
    }
}

// Keep the Desktop engine on loopback. Only relay local clients while sharing is enabled.
internal sealed class PhoneRelay : IDisposable
{
    private const string Rule = "Lumen Telegram LAN";
    private readonly CancellationTokenSource _stop = new();
    private readonly TcpListener _listener;
    private readonly System.Net.IPNetwork _subnet;
    private readonly int _port;
    private readonly SemaphoreSlim _slots = new(64);
    private readonly dynamic _policy;
    private bool _added;

    public PhoneRelay(HomeNetwork network, int port)
    {
        _port = port;
        _listener = new(network.Address, port);
        var bytes = network.Address.GetAddressBytes();
        for (int bit = network.Prefix; bit < 32; bit++)
            bytes[bit / 8] &= (byte)~(128 >> (bit % 8));
        _subnet = new(new IPAddress(bytes), network.Prefix);
        _policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true)!)!;
        if (((int)_policy.CurrentProfileTypes & 2) == 0)
            throw new InvalidOperationException("Для домашней сети выберите в Windows профиль «Частная».");
        try
        {
            dynamic rule = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule", true)!)!;
            rule.Name = Rule;
            rule.ApplicationName = Environment.ProcessPath!;
            rule.Protocol = 6;
            rule.LocalPorts = port.ToString();
            rule.LocalAddresses = network.Address.ToString();
            rule.RemoteAddresses = _subnet.ToString();
            rule.Direction = 1;
            rule.Profiles = 2;
            rule.Action = 1;
            rule.Enabled = true;
            _policy.Rules.Remove(Rule);
            _policy.Rules.Add(rule);
            _added = true;
            _listener.Start();
            _ = AcceptAsync(_stop.Token);
        }
        catch { Dispose(); throw; }
    }

    private async Task AcceptAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                if (client.Client.RemoteEndPoint is IPEndPoint peer && _subnet.Contains(peer.Address) && _slots.Wait(0))
                    _ = ForwardAsync(client, token);
                else client.Dispose();
            }
            catch (Exception) when (token.IsCancellationRequested) { break; }
            catch (SocketException) { await Task.Delay(500).ConfigureAwait(false); }
        }
    }

    private async Task ForwardAsync(TcpClient phone, CancellationToken token)
    {
        using (phone)
        using (var local = new TcpClient())
        try
        {
            await local.ConnectAsync(IPAddress.Loopback, _port, token).ConfigureAwait(false);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            var incoming = phone.GetStream().CopyToAsync(local.GetStream(), cancel.Token);
            var outgoing = local.GetStream().CopyToAsync(phone.GetStream(), cancel.Token);
            await Task.WhenAny(incoming, outgoing).ConfigureAwait(false);
            cancel.Cancel();
            await Task.WhenAll(incoming, outgoing).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.IO.IOException or SocketException or OperationCanceledException or InvalidOperationException) { }
        finally { _slots.Release(); }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        if (_added) _policy.Rules.Remove(Rule);
    }
}
