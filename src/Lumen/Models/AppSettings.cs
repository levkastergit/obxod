using System.Security.Cryptography;

namespace Lumen.Models;

public sealed class AppSettings
{
    public string SelectedStrategy { get; set; } = "general (ALT11)";
    public bool RunAtStartup { get; set; }
    public bool AutoConnect { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public string TelegramHost { get; set; } = "127.0.0.1";
    public int TelegramPort { get; set; } = 1443;
    public string TelegramSecret { get; set; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    public bool TelegramAutoConnect { get; set; } = true;
    public bool TelegramUseCloudflareFallback { get; set; } = true;
    public bool TelegramUseHttp2 { get; set; } = true;
    public bool MtuCompatibility { get; set; }
    public int MtuOriginal { get; set; } = 1500;
    public string VpnAddress { get; set; } = "";
    public string ManagedExitId { get; set; } = "";
    public string ManagedServerIp { get; set; } = "";
}
