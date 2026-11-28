using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Lumen.Models;

namespace Lumen.Services;

public sealed class NetworkCompatibilityManager
{
    public async Task ApplyAsync(AppSettings settings)
    {
        var adapter = GetActiveAdapter();
        var currentMtu = adapter.GetIPProperties().GetIPv4Properties().Mtu;
        if (currentMtu != 1492)
        {
            settings.MtuOriginal = currentMtu;
        }
        await SetMtuAsync(adapter.Name, 1492);
    }

    public async Task RestoreAsync(AppSettings settings)
    {
        var adapter = GetActiveAdapter();
        var original = settings.MtuOriginal > 0 ? settings.MtuOriginal : 1500;
        if (adapter.GetIPProperties().GetIPv4Properties().Mtu != original)
        {
            await SetMtuAsync(adapter.Name, original);
        }
    }

    private static NetworkInterface GetActiveAdapter()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
            .Where(adapter => adapter.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
            .Where(adapter => adapter.GetIPProperties().GatewayAddresses.Any(address => address.Address.AddressFamily == AddressFamily.InterNetwork))
            .OrderBy(adapter => adapter.GetIPProperties().GetIPv4Properties().Index)
            .FirstOrDefault() ?? throw new InvalidOperationException("Не найден активный сетевой адаптер.");
    }

    private static async Task SetMtuAsync(string interfaceName, int mtu)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "netsh.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[] { "interface", "ipv4", "set", "subinterface", interfaceName, $"mtu={mtu}", "store=active" })
        {
            process.StartInfo.ArgumentList.Add(argument);
        }
        process.Start();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "Windows не смогла изменить MTU." : error.Trim());
        }
    }
}
