using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LumenTelegram.Models;
using LumenTelegram.Services;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace LumenTelegram;

public partial class MainWindow : Window
{
    private readonly ProxyEngineManager _engine;
    private readonly SettingsStore _settingsStore;
    private readonly AppSettings _settings;
    private readonly StartupManager _startupManager = new();
    private readonly TelegramService _telegram = new();
    private readonly bool _background;
    private readonly List<string> _logs = [];
    private readonly string _logFilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LumenTelegram", "lumen.log");
    private readonly DispatcherTimer _toastTimer;
    private System.Windows.Forms.NotifyIcon? _notifyIcon;
    private bool _initializing = true;
    private bool _allowClose;
    private bool _isBusy;
    private bool _isTesting;

    public MainWindow(ProxyEngineManager engine, SettingsStore settingsStore, AppSettings settings, bool background)
    {
        _engine = engine;
        _settingsStore = settingsStore;
        _settings = settings;
        _background = background;
        InitializeComponent();

        HostTextBox.Text = settings.Host;
        PortTextBox.Text = settings.Port.ToString();
        SecretTextBox.Text = settings.Secret;
        ProxyLinkTextBox.Text = TelegramService.BuildProxyLink(settings);
        EndpointText.Text = $"{settings.Host}:{settings.Port}";
        AutoStartToggle.IsChecked = settings.RunAtStartup;
        AutoConnectToggle.IsChecked = settings.AutoConnect;
        TrayToggle.IsChecked = settings.MinimizeToTray;
        CloudflareToggle.IsChecked = settings.UseCloudflareFallback;
        Http2Toggle.IsChecked = settings.UseHttp2;
        TelegramInstallStatus.Text = _telegram.IsInstalled ? "Telegram Desktop найден" : "Telegram Desktop не найден · откроется страница загрузки";

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            Toast.Visibility = Visibility.Collapsed;
        };
        _engine.LogReceived += AddLog;
        _engine.UnexpectedExit += () => Dispatcher.BeginInvoke(() =>
        {
            UpdateVisualState();
            ShowToast("Прокси остановился. Проверьте журнал работы.");
        });

        UpdateVisualState();
        SetActiveNavigation(DashboardNav);
        _initializing = false;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        CreateTrayIcon();
        AddLog("Lumen Telegram 1.0.0 запущен.");
        AddLog("Движок tg-ws-proxy 1.12.0 готов.");
        if (_background)
        {
            HideToTray();
        }
        if (_settings.AutoConnect)
        {
            await StartEngineAsync();
        }
    }

    private async Task StartEngineAsync()
    {
        if (_isBusy || _engine.IsRunning)
        {
            return;
        }
        SetBusy(true, "Запускаем прокси…");
        try
        {
            await _engine.StartAsync(_settings);
        }
        catch (Exception ex)
        {
            AddLog($"Ошибка запуска: {ex.Message}");
            ShowToast(ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task StopEngineAsync()
    {
        if (_isBusy)
        {
            return;
        }
        SetBusy(true, "Останавливаем прокси…");
        try
        {
            await Task.Run(_engine.Stop);
        }
        catch (Exception ex)
        {
            AddLog($"Ошибка остановки: {ex.Message}");
            ShowToast(ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void PowerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.IsRunning)
        {
            await StopEngineAsync();
        }
        else
        {
            await StartEngineAsync();
        }
    }

    private void SetBusy(bool busy, string? message = null)
    {
        _isBusy = busy;
        PowerButton.IsEnabled = !busy;
        ConnectButton.IsEnabled = !busy;
        if (busy && message is not null)
        {
            StatusText.Text = message;
            HeroTitle.Text = "Настраиваем соединение";
            HeroDescription.Text = "Локальный MTProto WebSocket-мост запускается.";
            StatusDot.Fill = Brush("#FFF2B86B");
        }
        else
        {
            UpdateVisualState();
        }
    }

    private void UpdateVisualState()
    {
        var running = _engine.IsRunning;
        StatusText.Text = running ? "Прокси активен" : "Прокси отключён";
        HeroTitle.Text = running ? "Можно подключать Telegram" : "Всё готово к запуску";
        HeroDescription.Text = running
            ? "Локальный прокси работает. Нажмите «Подключить Telegram» и подтвердите добавление прокси."
            : "Запустите локальный прокси, затем добавьте его в Telegram Desktop одной кнопкой.";
        SidebarStatusText.Text = running ? "Работает" : "Остановлен";
        SidebarStatusDot.Fill = running ? Brush("#FF42D6B5") : Brush("#FF69778A");
        StatusDot.Fill = running ? Brush("#FF42D6B5") : Brush("#FF9AA7B8");
        PowerButton.Background = running ? Brush("#FF229ED9") : Brush("#FF4C6F8B");
        PowerButton.IsEnabled = !_isBusy;
        ConnectButton.IsEnabled = !_isBusy;
    }

    private void Navigation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string page)
        {
            return;
        }
        DashboardPage.Visibility = page == "Dashboard" ? Visibility.Visible : Visibility.Collapsed;
        ConnectionPage.Visibility = page == "Connection" ? Visibility.Visible : Visibility.Collapsed;
        LogsPage.Visibility = page == "Logs" ? Visibility.Visible : Visibility.Collapsed;
        AboutPage.Visibility = page == "About" ? Visibility.Visible : Visibility.Collapsed;
        (PageTitle.Text, PageSubtitle.Text) = page switch
        {
            "Connection" => ("Подключение", "Параметры MTProto-прокси и транспорт"),
            "Logs" => ("Журнал", "Диагностика и события"),
            "About" => ("О программе", "Информация и компоненты"),
            _ => ("Главная", "Управление Telegram-соединением")
        };
        SetActiveNavigation(button);
    }

    private void SetActiveNavigation(Button active)
    {
        foreach (var button in new[] { DashboardNav, ConnectionNav, LogsNav, AboutNav })
        {
            var selected = ReferenceEquals(button, active);
            button.Background = selected ? Brush("#FF19374B") : System.Windows.Media.Brushes.Transparent;
            button.Foreground = selected ? Brush("#FF8ED8FF") : Brush("#FF8D99AB");
        }
    }

    private void AutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }
        var desired = AutoStartToggle.IsChecked == true;
        AutoStartToggle.IsEnabled = false;
        try
        {
            _startupManager.SetEnabled(desired);
            _settings.RunAtStartup = desired;
            SaveSettings();
            AddLog(desired ? "Автозапуск Windows включён." : "Автозапуск Windows отключён.");
            ShowToast(desired ? "Lumen Telegram будет запускаться вместе с Windows." : "Автозапуск отключён.");
        }
        catch (Exception ex)
        {
            _initializing = true;
            AutoStartToggle.IsChecked = !desired;
            _initializing = false;
            ShowToast(ex.Message);
        }
        finally
        {
            AutoStartToggle.IsEnabled = true;
        }
    }

    private void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }
        _settings.AutoConnect = AutoConnectToggle.IsChecked == true;
        _settings.MinimizeToTray = TrayToggle.IsChecked == true;
        SaveSettings();
    }

    private async void Transport_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }
        _settings.UseCloudflareFallback = CloudflareToggle.IsChecked == true;
        _settings.UseHttp2 = Http2Toggle.IsChecked == true;
        SaveSettings();
        AddLog("Параметры транспорта обновлены.");
        if (_engine.IsRunning && !_isBusy)
        {
            await StopEngineAsync();
            await StartEngineAsync();
        }
    }

    private void SaveSettings()
    {
        try
        {
            _settingsStore.Save(_settings);
        }
        catch (Exception ex)
        {
            AddLog($"Не удалось сохранить настройки: {ex.Message}");
        }
    }

    private async void ConnectTelegram_Click(object sender, RoutedEventArgs e)
    {
        if (!_engine.IsRunning)
        {
            await StartEngineAsync();
        }
        if (!_engine.IsRunning)
        {
            return;
        }
        try
        {
            _telegram.Connect(_settings);
            AddLog("Ссылка подключения открыта в Telegram Desktop.");
            ShowToast("Подтвердите добавление MTProto-прокси в Telegram Desktop.");
        }
        catch (Exception ex)
        {
            AddLog($"Не удалось открыть Telegram: {ex.Message}");
            ShowToast("Не удалось открыть ссылку. Скопируйте её на странице «Подключение».");
        }
    }

    private void OpenTelegram_Click(object sender, RoutedEventArgs e) => _telegram.OpenTelegram();

    private void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(TelegramService.BuildProxyLink(_settings));
        ShowToast("Ссылка подключения скопирована.");
    }

    private async void TestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isTesting)
        {
            return;
        }
        _isTesting = true;
        TestButton.IsEnabled = false;
        LocalTestStatus.Text = "Проверяем…";
        LocalTestStatus.Foreground = Brush("#FFF2B86B");
        var available = await _engine.CheckEndpointAsync(_settings);
        LocalTestStatus.Text = available ? $"Порт {_settings.Port} отвечает" : "Локальный прокси недоступен";
        LocalTestStatus.Foreground = available ? Brush("#FF42D6B5") : Brush("#FFFF7D87");
        AddLog(available ? "Локальный порт прокси доступен." : "Локальный порт прокси недоступен.");
        _isTesting = false;
        TestButton.IsEnabled = true;
    }

    private void OpenUpstream_Click(object sender, RoutedEventArgs e) => OpenUrl("https://github.com/Flowseal/tg-ws-proxy");

    private static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    private void AddLog(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => AddLog(message));
            return;
        }
        _logs.Add($"[{DateTime.Now:HH:mm:ss}] {message}");
        if (_logs.Count > 500)
        {
            _logs.RemoveAt(0);
        }
        LogTextBox.Text = string.Join(Environment.NewLine, _logs);
        LogTextBox.ScrollToEnd();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_logFilePath)!);
            File.AppendAllText(_logFilePath, _logs[^1] + Environment.NewLine);
        }
        catch
        {
        }
    }

    private void ClearLogs_Click(object sender, RoutedEventArgs e)
    {
        _logs.Clear();
        LogTextBox.Clear();
    }

    private void CopyLogs_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(LogTextBox.Text);
        ShowToast("Журнал скопирован.");
    }

    private void ShowToast(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ShowToast(message));
            return;
        }
        ToastText.Text = message;
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _settings.MinimizeToTray)
        {
            Dispatcher.BeginInvoke(HideToTray);
        }
    }

    private void HideToTray()
    {
        ShowInTaskbar = false;
        Hide();
    }

    private void RestoreWindow()
    {
        ShowInTaskbar = true;
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void CreateTrayIcon()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Открыть Lumen Telegram", null, (_, _) => Dispatcher.Invoke(RestoreWindow));
        menu.Items.Add("Telegram Desktop", null, (_, _) => Dispatcher.Invoke(_telegram.OpenTelegram));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => Dispatcher.Invoke(ExitApplication));
        _notifyIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "Lumen Telegram — локальный прокси",
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Visible = true,
            ContextMenuStrip = menu
        };
        _notifyIcon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreWindow);
    }

    private void ExitApplication()
    {
        _allowClose = true;
        Close();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose && _settings.MinimizeToTray)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        _notifyIcon?.Dispose();
        _engine.Dispose();
        SaveSettings();
    }

    private static SolidColorBrush Brush(string color) => new((Color)ColorConverter.ConvertFromString(color));
}
