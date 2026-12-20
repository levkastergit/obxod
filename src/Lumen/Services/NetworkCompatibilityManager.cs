using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Lumen.Models;

namespace Lumen.Services;

public sealed class NetworkCompatibilityManager
{
    private string? _adapterId;
    public bool Applied => _adapterId != null;

    public async Task ApplyAsync(AppSettings settings)
    {
        if (Applied) return;
        var adapter = GetActiveAdapter();
        var currentMtu = adapter.GetIPProperties().GetIPv4Properties().Mtu;
        if (currentMtu <= 1492) return;
        settings.MtuOriginal = currentMtu;
        await SetMtuAsync(adapter.Name, 1492);
        _adapterId = adapter.Id;
    }

    public async Task RestoreAsync(AppSettings settings)
    {
        if (!Applied) return;
        var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(a => a.Id == _adapterId)
            ?? throw new InvalidOperationException("Исходный адаптер недоступен. Повторите отключение.");
        var original = settings.MtuOriginal > 0 ? settings.MtuOriginal : 1500;
        if (adapter.GetIPProperties().GetIPv4Properties().Mtu == 1492)
        {
            await SetMtuAsync(adapter.Name, original);
        }
        _adapterId = null;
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
            FileName = System.IO.Path.Combine(Environment.SystemDirectory, "netsh.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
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
        if (NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(a => a.Name == interfaceName)
            ?.GetIPProperties().GetIPv4Properties().Mtu != mtu)
            throw new InvalidOperationException("Windows не подтвердила изменение MTU.");
    }
}
