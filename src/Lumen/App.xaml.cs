using System.IO;
using System.Threading;
using System.Windows;
using Lumen.Services;

namespace Lumen;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstance;

    private void Application_Startup(object sender, StartupEventArgs e)
    {
        _singleInstance = new Mutex(true, @"Local\Lumen.Desktop.SingleInstance", out var isFirstInstance);
        if (!isFirstInstance)
        {
            Shutdown();
            return;
        }

        try
        {
            var settingsStore = new SettingsStore();
            var settings = settingsStore.Load();
            settingsStore.Save(settings);
            var engine = new EngineManager();
            var window = new MainWindow(engine, settingsStore, settings, e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase));
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            var logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumen", "startup-error.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            File.WriteAllText(logPath, ex.ToString());
            System.Windows.MessageBox.Show($"Lumen не удалось запустить.\n\n{ex.Message}\n\nПодробности: {logPath}", "Lumen", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.ReleaseMutex();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
