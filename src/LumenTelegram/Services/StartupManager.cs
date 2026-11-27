using Microsoft.Win32;

namespace LumenTelegram.Services;

public sealed class StartupManager
{
    private const string ValueName = "LumenTelegram";

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true)
            ?? throw new InvalidOperationException("Не удалось открыть настройки автозапуска Windows.");
        if (enabled)
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Не удалось определить путь к приложению.");
            key.SetValue(ValueName, $"\"{executable}\" --background");
        }
        else
        {
            key.DeleteValue(ValueName, false);
        }
    }
}
