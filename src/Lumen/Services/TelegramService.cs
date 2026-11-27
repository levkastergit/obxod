using System.Diagnostics;
using System.IO;
using Lumen.Models;

namespace Lumen.Services;

public sealed class TelegramService
{
    public string? TelegramPath { get; } = FindTelegram();
    public bool IsInstalled => TelegramPath is not null;

    public void OpenTelegram()
    {
        if (TelegramPath is null)
        {
            OpenUrl("https://desktop.telegram.org/");
            return;
        }

        Process.Start(new ProcessStartInfo(TelegramPath) { UseShellExecute = true });
    }

    public void Connect(AppSettings settings) => OpenUrl(BuildProxyLink(settings));

    public static string BuildProxyLink(AppSettings settings) =>
        $"tg://proxy?server={Uri.EscapeDataString(settings.TelegramHost)}&port={settings.TelegramPort}&secret=dd{settings.TelegramSecret}";

    private static string? FindTelegram()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Telegram Desktop", "Telegram.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Telegram Desktop", "Telegram.exe")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}
