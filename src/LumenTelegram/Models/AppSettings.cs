using System.Security.Cryptography;

namespace LumenTelegram.Models;

public sealed class AppSettings
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 1443;
    public string Secret { get; set; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    public bool RunAtStartup { get; set; }
    public bool AutoConnect { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool UseCloudflareFallback { get; set; } = true;
    public bool UseHttp2 { get; set; } = true;
}
