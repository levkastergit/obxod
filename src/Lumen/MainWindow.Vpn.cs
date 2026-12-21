using System.Diagnostics;
using System.Windows;
using Lumen.Services;

namespace Lumen;

public partial class MainWindow
{
    private readonly VpnManager _vpn = new();
    private bool _vpnBusy;
    private VpnState? _lastVpn;

    private async void RefreshVpn_Click(object sender, RoutedEventArgs e) => await RefreshVpnAsync();
    private async void VpnClient_Click(object sender, RoutedEventArgs e) => await RefreshVpnAsync(client: true);
    private async void VpnServer_Click(object sender, RoutedEventArgs e) => await RefreshVpnAsync(server: true);
    private void VpnDownload_Click(object sender, RoutedEventArgs e) => OpenVpnPage("https://pkgs.tailscale.com/stable/tailscale-setup-latest-amd64.msi");
    private void VpnAdmin_Click(object sender, RoutedEventArgs e) => OpenVpnPage("https://login.tailscale.com/admin/machines");

    private void OpenVpnPage(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { ShowToast(ex.Message); }
    }

    private async Task RefreshVpnAsync(bool client = false, bool server = false)
    {
        if (_vpnBusy || _closing || _measurement != null) return;
        _vpnBusy = true;
        VpnControls.IsEnabled = false;
        VpnStatus.Text = "Проверяем Tailscale…";
        try
        {
            var state = await _vpn.Read();
            if ((client || server) && !_closing && _lastVpn is { } previous &&
                previous.ExitId == state.ExitId && previous.Server == state.Server && previous.Local == state.Local)
            {
                if (state.Server || state.ExitId != "")
                {
                    if (client && state.ExitId != "" || server && state.Server)
                        await ReleaseVpnAsync();
                }
                else if (state.Running && state.Local != "")
                {
                    if (client)
                    {
                        var address = VpnAddress.Text.Trim();
                        _settings.ManagedExitId = state.Resolve(address);
                        _settings.VpnAddress = address;
                        SaveSettings();
                        await VpnManager.SetClient(address);
                    }
                    else
                    {
                        _settings.ManagedServerIp = state.Local;
                        SaveSettings();
                        await VpnManager.SetServer(true);
                    }
                }
                state = await _vpn.Read();
            }
            _lastVpn = state;
            var connected = state.ExitId != "";
            var available = state.Running && state.Local != "" && !connected && !state.Server;
            var ownsClient = connected && state.ExitId == _settings.ManagedExitId;
            var ownsServer = state.Server && state.Local != "" && state.Local == _settings.ManagedServerIp;
            VpnClient.IsEnabled = available || ownsClient;
            VpnServer.IsEnabled = available || ownsServer;
            VpnAddress.IsEnabled = available;
            VpnClient.Content = ownsClient ? "Отключить VPN" : "Включить VPN";
            VpnServer.Content = ownsServer ? "Остановить сервер" : "Стать сервером";
            VpnStatus.Text = !state.Running ? "Войдите в Tailscale, включите соединение и нажмите «Обновить»."
                : state.Server ? (ownsServer ? $"Сервер {state.Local} · проверьте разрешение Exit Node в панели." : "Сервер включён вне Lumen. Управляйте им в Tailscale.")
                : connected ? (!ownsClient ? "Выход настроен вне Lumen. Управляйте им в Tailscale."
                    : state.Online ? $"VPN включён · выход через {_settings.VpnAddress}" : "Выбранный сервер недоступен. Отключите VPN для прямого доступа.")
                : $"VPN отключён · адрес этого ПК {state.Local}";
            VpnControls.IsEnabled = true;
        }
        catch (Exception ex)
        {
            VpnStatus.Text = ex.Message + " Проверьте состояние кнопкой «Обновить».";
            AddLog(VpnStatus.Text);
        }
        finally { _vpnBusy = false; }
    }

    private async Task ReleaseVpnAsync()
    {
        if (_settings.ManagedExitId == "" && _settings.ManagedServerIp == "") return;
        var state = await _vpn.Read();
        if (state.ExitId != "" && state.ExitId == _settings.ManagedExitId)
        {
            await VpnManager.SetClient("");
            if ((await _vpn.Read()).ExitId != "")
                throw new InvalidOperationException("Маршрут VPN всё ещё активен.");
        }
        if (state.Server && _settings.ManagedServerIp != "")
        {
            if (state.Local == "") throw new InvalidOperationException("Не удалось определить адрес сервера.");
            if (state.Local == _settings.ManagedServerIp)
            {
                await VpnManager.SetServer(false);
                if ((await _vpn.Read()).Server)
                    throw new InvalidOperationException("Раздача интернета всё ещё включена.");
            }
        }
        _settings.ManagedExitId = _settings.ManagedServerIp = "";
        SaveSettings();
    }
}
