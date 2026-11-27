using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using LumenTelegram.Models;

namespace LumenTelegram.Services;

public sealed class SettingsStore
{
    private readonly string _filePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LumenTelegram", "settings.json");

    public AppSettings Load()
    {
        var settings = new AppSettings();
        try
        {
            if (File.Exists(_filePath))
            {
                settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_filePath)) ?? settings;
            }
        }
        catch
        {
        }

        if (settings.Secret.Length != 32 || settings.Secret.Any(character => !Uri.IsHexDigit(character)))
        {
            settings.Secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        }

        return settings;
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        File.WriteAllText(_filePath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
    }
}
