using System.Diagnostics;

namespace Lumen.Services;

public sealed class StartupManager
{
    private const string TaskName = "Lumen DPI Bypass";

    public async Task SetEnabledAsync(bool enabled)
    {
        var executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("Не удалось определить путь к приложению.");

        using var process = new Process { StartInfo = CreateInfo("schtasks.exe") };
        if (enabled)
        {
            process.StartInfo.ArgumentList.Add("/Create");
            process.StartInfo.ArgumentList.Add("/TN");
            process.StartInfo.ArgumentList.Add(TaskName);
            process.StartInfo.ArgumentList.Add("/SC");
            process.StartInfo.ArgumentList.Add("ONLOGON");
            process.StartInfo.ArgumentList.Add("/RL");
            process.StartInfo.ArgumentList.Add("HIGHEST");
            process.StartInfo.ArgumentList.Add("/TR");
            process.StartInfo.ArgumentList.Add($"\"{executable}\" --background");
            process.StartInfo.ArgumentList.Add("/F");
        }
        else
        {
            process.StartInfo.ArgumentList.Add("/Delete");
            process.StartInfo.ArgumentList.Add("/TN");
            process.StartInfo.ArgumentList.Add(TaskName);
            process.StartInfo.ArgumentList.Add("/F");
        }

        process.Start();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0 && enabled)
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "Планировщик Windows отклонил команду." : error.Trim());
        }
    }

    private static ProcessStartInfo CreateInfo(string fileName) => new(fileName)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };
}
