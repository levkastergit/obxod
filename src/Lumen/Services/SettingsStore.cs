using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Lumen.Models;

namespace Lumen.Services;

public sealed class SettingsStore
{
    private readonly string _filePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumen", "settings.json");

    public AppSettings Load()
    {
        var settings = new AppSettings();
        var json = string.Empty;
        try
        {
            if (File.Exists(_filePath))
            {
                json = File.ReadAllText(_filePath);
                settings = JsonSerializer.Deserialize<AppSettings>(json) ?? settings;
            }
        }
        catch
        {
        }

        if (!json.Contains("\"TelegramSecret\"", StringComparison.Ordinal))
        {
            ImportLegacyTelegramSettings(settings);
        }
        if (settings.TelegramSecret.Length != 32 || settings.TelegramSecret.Any(character => !Uri.IsHexDigit(character)))
        {
            settings.TelegramSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        }
        return settings;
    }

    private static void ImportLegacyTelegramSettings(AppSettings settings)
    {
        try
        {
            var legacyPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LumenTelegram", "settings.json");
            if (!File.Exists(legacyPath))
            {
                return;
            }
            using var document = JsonDocument.Parse(File.ReadAllText(legacyPath));
            var root = document.RootElement;
            if (root.TryGetProperty("Host", out var host)) settings.TelegramHost = host.GetString() ?? settings.TelegramHost;
            if (root.TryGetProperty("Port", out var port)) settings.TelegramPort = port.GetInt32();
            if (root.TryGetProperty("Secret", out var secret)) settings.TelegramSecret = secret.GetString() ?? settings.TelegramSecret;
            if (root.TryGetProperty("UseCloudflareFallback", out var cloudflare)) settings.TelegramUseCloudflareFallback = cloudflare.GetBoolean();
            if (root.TryGetProperty("UseHttp2", out var http2)) settings.TelegramUseHttp2 = http2.GetBoolean();
        }
        catch
        {
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        File.WriteAllText(_filePath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
    }
}
