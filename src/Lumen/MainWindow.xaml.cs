using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Lumen.Models;
using Lumen.Services;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace Lumen;

public partial class MainWindow : Window
{
    private readonly EngineManager _engine;
    private readonly SettingsStore _settingsStore;
    private readonly AppSettings _settings;
    private readonly StartupManager _startupManager = new();
    private readonly ConnectivityTester _connectivityTester = new();
    private readonly TelegramProxyEngineManager _telegramEngine = new();
    private readonly TelegramService _telegram = new();
    private readonly NetworkCompatibilityManager _networkCompatibility = new();
    private readonly IReadOnlyList<StrategyInfo> _strategies;
    private readonly bool _background;
    private readonly List<string> _logs = [];
    private readonly string _logFilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumen", "lumen.log");
    private readonly DispatcherTimer _toastTimer;
    private System.Windows.Forms.NotifyIcon? _notifyIcon;
    private bool _initializing = true;
    private bool _allowClose;
    private bool _isBusy;
    private bool _isTesting;
    private bool _telegramBusy;
    private bool _telegramTesting;

    public MainWindow(EngineManager engine, SettingsStore settingsStore, AppSettings settings, bool background)
    {
        _engine = engine;
        _settingsStore = settingsStore;
        _settings = settings;
        _background = background;
        InitializeComponent();

        _strategies = _engine.LoadStrategies();
        StrategyList.ItemsSource = _strategies;
        StrategyList.SelectedItem = _strategies.FirstOrDefault(item => item.Id.Equals(_settings.SelectedStrategy, StringComparison.OrdinalIgnoreCase)) ?? _strategies[0];
        AutoStartToggle.IsChecked = _settings.RunAtStartup;
        AutoConnectToggle.IsChecked = _settings.AutoConnect;
        TrayToggle.IsChecked = _settings.MinimizeToTray;
        MtuCompatibilityToggle.IsChecked = _settings.MtuCompatibility;
        TelegramAutoConnectToggle.IsChecked = _settings.TelegramAutoConnect;
        CloudflareToggle.IsChecked = _settings.TelegramUseCloudflareFallback;
        Http2Toggle.IsChecked = _settings.TelegramUseHttp2;
        TelegramHostTextBox.Text = _settings.TelegramHost;
        TelegramPortTextBox.Text = _settings.TelegramPort.ToString();
        TelegramSecretTextBox.Text = _settings.TelegramSecret;
        TelegramProxyLinkTextBox.Text = TelegramService.BuildProxyLink(_settings);
        TelegramEndpointText.Text = $"{_settings.TelegramHost}:{_settings.TelegramPort}";
        TelegramInstallStatus.Text = _telegram.IsInstalled ? "Telegram Desktop найден" : "Telegram Desktop не найден · откроется страница загрузки";

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            Toast.Visibility = Visibility.Collapsed;
        };

        _engine.LogReceived += AddLog;
        _engine.UnexpectedExit += () => Dispatcher.InvokeAsync(async () =>
        {
            if (_isBusy || _closing || _engine.IsRunning) return;
            await StopEngineAsync();
            UpdateVisualState();
            ShowToast("Движок остановился. Попробуйте другую стратегию или проверьте журнал.");
        });
        _telegramEngine.LogReceived += AddLog;
        _telegramEngine.UnexpectedExit += () => Dispatcher.BeginInvoke(() =>
        {
            UpdateTelegramVisualState();
            ShowToast("Telegram-прокси остановился. Проверьте журнал.");
        });

        UpdateStrategyDetails();
        UpdateVisualState();
        UpdateTelegramVisualState();
        SetActiveNavigation(DashboardNav);
        _initializing = false;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        CreateTrayIcon();
        AddLog("Lumen 3.4.2 запущен.");
        AddLog($"Пакет движка: {_engine.EngineDirectory}");
        VpnAddress.Text = _settings.VpnAddress;
        _ = RefreshVpnAsync();

        if (_background)
        {
            HideToTray();
        }

        if (_settings.AutoConnect)
        {
            await StartEngineAsync();
        }
        if (!_closing && _settings.TelegramAutoConnect)
        {
            await StartTelegramEngineAsync();
        }
    }

    private StrategyInfo SelectedStrategy => (StrategyInfo)StrategyList.SelectedItem;

    private async Task StartEngineAsync()
    {
        if (_closing || _isBusy || _engine.IsRunning)
        {
            return;
        }

        SetBusy(true, "Запускаем движок…");
        try
        {
            if (_settings.MtuCompatibility) await _networkCompatibility.ApplyAsync(_settings);
            await _engine.StartAsync(SelectedStrategy);
            AddLog("Обход активирован.");
        }
        catch (Exception ex)
        {
            AddLog($"Ошибка запуска: {ex.Message}");
            await RestoreIfStoppedAsync();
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

        SetBusy(true, "Останавливаем движок…");
        try
        {
            await Task.Run(_engine.Stop);
            await _networkCompatibility.RestoreAsync(_settings);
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
        if (_engine.IsRunning || _networkCompatibility.Applied)
        {
            AutoConnectToggle.IsChecked = false;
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
        MtuCompatibilityToggle.IsEnabled = !busy;
        GameSearchButton.IsEnabled = _search != null || (!busy && !_isTesting && RevoIdleTestButton.IsEnabled);
        SearchButton.IsEnabled = _search != null || (!busy && !_isTesting);
        TestButton.IsEnabled = !_isTesting && !busy;
        PowerButton.IsEnabled = !busy;
        StrategyList.IsEnabled = !busy;
        if (busy && message is not null)
        {
            StatusText.Text = message;
            HeroTitle.Text = "Настраиваем соединение";
            HeroDescription.Text = "Это займёт всего несколько секунд.";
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
        if (running)
        {
            StatusText.Text = "Обход активен";
            HeroTitle.Text = "Обход активирован";
            HeroDescription.Text = "Движок работает. Проверьте доступность YouTube и Discord или откройте сайт в браузере.";
            SidebarStatusText.Text = "Работает";
            SidebarStatusDot.Fill = Brush("#FF42D6B5");
            StatusDot.Fill = Brush("#FF42D6B5");
            PowerButton.Background = Brush("#FF28A88F");
        }
        else
        {
            StatusText.Text = "Обход отключён";
            HeroTitle.Text = "Всё готово к запуску";
            HeroDescription.Text = "Нажмите кнопку, чтобы запустить обход DPI-блокировок для YouTube и Discord.";
            SidebarStatusText.Text = "Остановлен";
            SidebarStatusDot.Fill = Brush("#FF69778A");
            StatusDot.Fill = Brush("#FF9AA7B8");
            PowerButton.Background = Brush("#FF7465E8");
        }

        if (!_engine.IsRunning && _networkCompatibility.Applied)
        {
            StatusText.Text = "MTU не восстановлен";
            HeroTitle.Text = "Повторите отключение";
            HeroDescription.Text = "Нажмите кнопку ещё раз, чтобы восстановить сетевые настройки.";
        }
        PowerButton.IsEnabled = !_isBusy;
        StrategyList.IsEnabled = !_isBusy;
    }

    private async void Navigation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string page)
        {
            return;
        }

        DashboardPage.Visibility = page == "Dashboard" ? Visibility.Visible : Visibility.Collapsed;
        StrategiesPage.Visibility = page == "Strategies" ? Visibility.Visible : Visibility.Collapsed;
        TelegramPage.Visibility = page == "Telegram" ? Visibility.Visible : Visibility.Collapsed;
        RevoIdlePage.Visibility = page == "RevoIdle" ? Visibility.Visible : Visibility.Collapsed;
        LogsPage.Visibility = page == "Logs" ? Visibility.Visible : Visibility.Collapsed;
        AboutPage.Visibility = page == "About" ? Visibility.Visible : Visibility.Collapsed;

        (PageTitle.Text, PageSubtitle.Text) = page switch
        {
            "Strategies" => ("YouTube / Discord", "Стратегии обхода для вашего провайдера"),
            "Telegram" => ("Telegram", "Локальный MTProto WebSocket-прокси"),
            "RevoIdle" => ("Revo Idle", "Диагностика подключения"),
            "Logs" => ("Журнал", "Диагностика и события"),
            "About" => ("О программе", "Информация и компоненты"),
            _ => ("Главная", "Управление соединением")
        };
        SetActiveNavigation(button);
        if (page == "RevoIdle")
        {
            await CheckRevoIdleAsync();
        }
    }

    private void SetActiveNavigation(Button active)
    {
        foreach (var button in new[] { DashboardNav, StrategiesNav, TelegramNav, RevoIdleNav, LogsNav, AboutNav })
        {
            var selected = ReferenceEquals(button, active);
            button.Background = selected ? Brush("#FF292747") : System.Windows.Media.Brushes.Transparent;
            button.Foreground = selected ? Brush("#FFBEB5FF") : Brush("#FF8D99AB");
        }
    }

    private async void StrategyList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || StrategyList.SelectedItem is not StrategyInfo strategy)
        {
            return;
        }

        _settings.SelectedStrategy = strategy.Id;
        SelectedStrategyText.Text = strategy.DisplayName;
        SaveSettings();
        UpdateStrategyDetails();
        AddLog($"Выбрана стратегия: {strategy.DisplayName}.");

        if (_engine.IsRunning && !_isBusy)
        {
            AddLog("Перезапуск движка с новой стратегией.");
            await StopEngineAsync();
            await StartEngineAsync();
        }
    }

    private void UpdateStrategyDetails()
    {
        if (StrategyList.SelectedItem is not StrategyInfo strategy)
        {
            return;
        }

        SelectedStrategyText.Text = strategy.DisplayName;
        StrategyDetailsTitle.Text = strategy.DisplayName;
        StrategyDescription.Text = strategy.Description;
        StrategyFileName.Text = Path.GetFileName(strategy.FilePath);
    }

    private async void AutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }

        var desired = AutoStartToggle.IsChecked == true;
        AutoStartToggle.IsEnabled = false;
        try
        {
            await _startupManager.SetEnabledAsync(desired);
            _settings.RunAtStartup = desired;
            SaveSettings();
            AddLog(desired ? "Автозапуск Windows включён." : "Автозапуск Windows отключён.");
            ShowToast(desired ? "Lumen будет запускаться вместе с Windows." : "Автозапуск отключён.");
        }
        catch (Exception ex)
        {
            _initializing = true;
            AutoStartToggle.IsChecked = !desired;
            _initializing = false;
            AddLog($"Не удалось изменить автозапуск: {ex.Message}");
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
        _settings.TelegramAutoConnect = TelegramAutoConnectToggle.IsChecked == true;
        SaveSettings();
    }

    private async Task StartTelegramEngineAsync()
    {
        if (_telegramBusy || _telegramEngine.IsRunning)
        {
            return;
        }
        _telegramBusy = true;
        TelegramPowerButton.IsEnabled = false;
        TelegramStatusText.Text = "Запускаем прокси…";
        try
        {
            await _telegramEngine.StartAsync(_settings);
            AddLog("Telegram-прокси активирован.");
        }
        catch (Exception ex)
        {
            AddLog($"Ошибка Telegram-прокси: {ex.Message}");
            ShowToast(ex.Message);
        }
        finally
        {
            _telegramBusy = false;
            UpdateTelegramVisualState();
        }
    }

    private async Task StopTelegramEngineAsync()
    {
        if (_telegramBusy)
        {
            return;
        }
        _telegramBusy = true;
        TelegramPowerButton.IsEnabled = false;
        try
        {
            ClosePhone();
            await Task.Run(_telegramEngine.Stop);
        }
        catch (Exception ex)
        {
            AddLog($"Ошибка остановки Telegram-прокси: {ex.Message}");
        }
        finally
        {
            _telegramBusy = false;
            UpdateTelegramVisualState();
        }
    }

    private void UpdateTelegramVisualState()
    {
        var running = _telegramEngine.IsRunning;
        if (!running && _relay != null) ClosePhone();
        PhoneButton.IsEnabled = !_telegramBusy;
        TelegramStatusText.Text = running ? "Прокси активен" : "Прокси отключён";
        TelegramHeroTitle.Text = running ? "Telegram можно подключать" : "Telegram готов к подключению";
        TelegramStatusDot.Fill = running ? Brush("#FF42D6B5") : Brush("#FF9AA7B8");
        TelegramPowerButton.Content = running ? "Остановить прокси" : "Включить прокси";
        TelegramPowerButton.IsEnabled = !_telegramBusy;
        ConnectTelegramButton.IsEnabled = !_telegramBusy;
    }

    private async void TelegramPowerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_telegramEngine.IsRunning)
        {
            await StopTelegramEngineAsync();
        }
        else
        {
            await StartTelegramEngineAsync();
        }
    }

    private async void ConnectTelegram_Click(object sender, RoutedEventArgs e)
    {
        if (!_telegramEngine.IsRunning)
        {
            await StartTelegramEngineAsync();
        }
        if (!_telegramEngine.IsRunning)
        {
            return;
        }
        try
        {
            _telegram.Connect(_settings);
            AddLog("Ссылка Telegram-прокси открыта.");
            ShowToast("Подтвердите добавление прокси в Telegram Desktop.");
        }
        catch (Exception ex)
        {
            AddLog($"Не удалось открыть Telegram: {ex.Message}");
        }
    }

    private void OpenTelegram_Click(object sender, RoutedEventArgs e) => _telegram.OpenTelegram();

    private void CopyTelegramLink_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(TelegramService.BuildProxyLink(_settings));
        ShowToast("Ссылка Telegram-прокси скопирована.");
    }

    private async void TelegramTransport_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }
        _settings.TelegramUseCloudflareFallback = CloudflareToggle.IsChecked == true;
        _settings.TelegramUseHttp2 = Http2Toggle.IsChecked == true;
        SaveSettings();
        if (_telegramEngine.IsRunning && !_telegramBusy)
        {
            await StopTelegramEngineAsync();
            await StartTelegramEngineAsync();
        }
    }

    private async void TelegramTestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_telegramTesting)
        {
            return;
        }
        _telegramTesting = true;
        TelegramTestButton.IsEnabled = false;
        TelegramLocalTestStatus.Text = "Проверяем…";
        var available = await _telegramEngine.CheckEndpointAsync(_settings);
        TelegramLocalTestStatus.Text = available ? $"Порт {_settings.TelegramPort} отвечает" : "Прокси недоступен";
        TelegramLocalTestStatus.Foreground = available ? Brush("#FF42D6B5") : Brush("#FFFF7D87");
        _telegramTesting = false;
        TelegramTestButton.IsEnabled = true;
    }

    private async void MtuCompatibility_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }
        var enabled = MtuCompatibilityToggle.IsChecked == true;
        SetBusy(true);
        try
        {
            if (enabled && _engine.IsRunning)
            {
                await _networkCompatibility.ApplyAsync(_settings);
                AddLog("Совместимость PPPoE включена: MTU 1492.");
            }
            else if (!enabled)
            {
                await _networkCompatibility.RestoreAsync(_settings);
                AddLog($"Совместимость PPPoE отключена. MTU восстановлен: {_settings.MtuOriginal}.");
            }
            _settings.MtuCompatibility = enabled;
            SaveSettings();
            ShowToast(enabled ? "Режим PPPoE действует только при включённом обходе." : "Режим PPPoE отключён.");
        }
        catch (Exception ex)
        {
            _initializing = true;
            MtuCompatibilityToggle.IsChecked = !enabled;
            _initializing = false;
            AddLog($"Ошибка настройки MTU: {ex.Message}");
            ShowToast(ex.Message);
        }
        finally
        {
            await RestoreIfStoppedAsync();
            SetBusy(false);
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

    private async void TestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isTesting)
        {
            return;
        }

        _isTesting = true;
        GameSearchButton.IsEnabled = SearchButton.IsEnabled = false;
        QuickRevo.Text = "Проверяем…";
        QuickRevo.Foreground = Brush("#FFF2B86B");
        TestButton.IsEnabled = false;
        YouTubeStatus.Text = "Проверяем…";
        DiscordStatus.Text = "Проверяем…";
        YouTubeStatus.Foreground = Brush("#FFF2B86B");
        DiscordStatus.Foreground = Brush("#FFF2B86B");
        AddLog("Начата проверка доступа.");

        try
        {
            var youtube = _connectivityTester.CheckAsync("YouTube", "https://www.youtube.com/", CancellationToken.None);
            var discord = _connectivityTester.CheckAsync("Discord", "https://discord.com/", CancellationToken.None);
            var results = await Task.WhenAll(youtube, discord, RevoIdleTester.CheckServerAsync(), RevoIdleTester.CheckTimeAsync());
            ShowGameChecks(results[2], results[3]);
            ShowConnectionResult(YouTubeStatus, results[0]);
            ShowConnectionResult(DiscordStatus, results[1]);
            foreach (var result in results)
            {
                AddLog($"{result.Name}: {(result.IsReachable ? "доступен" : "недоступен")} · {result.Details}");
            }
        }
        finally
        {
            _isTesting = false;
            TestButton.IsEnabled = !_isBusy;
            GameSearchButton.IsEnabled = !_isBusy && RevoIdleTestButton.IsEnabled;
            SearchButton.IsEnabled = !_isBusy;
        }
    }

    private void ShowConnectionResult(TextBlock target, ConnectionResult result)
    {
        target.Text = result.IsReachable ? result.Details : "Нет ответа";
        target.Foreground = result.IsReachable ? Brush("#FF42D6B5") : Brush("#FFFF7D87");
        target.ToolTip = result.Details;
    }

    private async void RevoIdleTestButton_Click(object sender, RoutedEventArgs e) => await CheckRevoIdleAsync();

    private async Task CheckRevoIdleAsync()
    {
        if (_isBusy || _isTesting || !RevoIdleTestButton.IsEnabled)
        {
            return;
        }

        GameSearchButton.IsEnabled = RevoIdleTestButton.IsEnabled = false;
        RevoIdleSummary.Text = "Проверяем соединение…";
        RevoIdleCheckedAt.Text = string.Empty;
        foreach (var status in new[] { RevoServerStatus, RevoTimeStatus })
        {
            status.Text = "Проверяем…";
            status.Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush");
            status.ToolTip = null;
        }

        try
        {
            var results = await Task.WhenAll(RevoIdleTester.CheckServerAsync(), RevoIdleTester.CheckTimeAsync());
            ShowGameChecks(results[0], results[1]);
        }
        finally
        {
            RevoIdleTestButton.IsEnabled = true;
            GameSearchButton.IsEnabled = !_isBusy && !_isTesting;
        }
    }

    private void ShowGameChecks(ConnectionResult server, ConnectionResult time)
    {
        ShowRevoIdleResult(RevoServerStatus, server);
        ShowRevoIdleResult(RevoTimeStatus, time);
        var (label, color, summary) = (server.IsReachable, time.IsReachable) switch
        {
            (true, true) => ("Доступно · 2/2", "#FF42D6B5", "Оба сервиса ответили. Загрузку сохранения проверьте в игре."),
            (true, false) => ("Сбой времени · 1/2", "#FFF2B86B", $"Служба времени — {time.Details}"),
            (false, true) => ("Сбой сервера · 1/2", "#FFF2B86B", $"Игровой сервер — {server.Details}"),
            _ => ("Нет ответа · 0/2", "#FFFF7D87", "Оба сервиса недоступны.")
        };
        QuickRevo.Text = label;
        QuickRevo.Foreground = Brush(color);
        QuickRevo.ToolTip = $"Сервер — {server.Details}\nВремя — {time.Details}";
        RevoIdleSummary.Text = summary;
        RevoIdleCheckedAt.Text = $"Проверено в {DateTime.Now:HH:mm:ss}";
    }

    private void ShowRevoIdleResult(TextBlock status, ConnectionResult result)
    {
        status.Text = result.Details;
        status.ToolTip = result.Name;
        status.Foreground = result.IsReachable ? Brush("#FF42D6B5") : Brush("#FFFF7D87");
        AddLog($"Revo Idle · {result.Name} · {result.Details}");
    }

    private void OpenYouTube_Click(object sender, RoutedEventArgs e) => OpenUrl("https://www.youtube.com/");

    private void OpenUpstream_Click(object sender, RoutedEventArgs e) => OpenUrl("https://github.com/Flowseal/zapret-discord-youtube/");

    private void OpenTelegramUpstream_Click(object sender, RoutedEventArgs e) => OpenUrl("https://github.com/Flowseal/tg-ws-proxy");

    private void OpenUrl(string url)
    {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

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
        ShowToast("Журнал скопирован в буфер обмена.");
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
        menu.Items.Add("Открыть Lumen", null, (_, _) => Dispatcher.Invoke(RestoreWindow));
        menu.Items.Add("YouTube", null, (_, _) => Dispatcher.Invoke(() => OpenUrl("https://www.youtube.com/")));
        menu.Items.Add("Telegram Desktop", null, (_, _) => Dispatcher.Invoke(_telegram.OpenTelegram));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => Dispatcher.Invoke(ExitApplication));

        _notifyIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "Lumen — управление соединением",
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

    private async Task RestoreIfStoppedAsync()
    {
        if (_engine.IsRunning) return;
        try { await _networkCompatibility.RestoreAsync(_settings); }
        catch (Exception ex) { AddLog(ex.Message); ShowToast(ex.Message); }
    }

    private bool _shutdownComplete;
    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_shutdownComplete) return;
        e.Cancel = true;
        if (_closing) return;
        if (!_allowClose && _settings.MinimizeToTray)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        _closing = true;
        _measurement?.Cancel();
        _search?.Cancel();
        IsEnabled = false;
        await Task.Yield();
        try
        {
            while (_isBusy || _telegramBusy || _vpnBusy) await Task.Delay(100);
            await Task.Run(_engine.Stop);
            await _networkCompatibility.RestoreAsync(_settings);
            await ReleaseVpnAsync();
            ClosePhone();
            await Task.Run(_telegramEngine.Stop);
        }
        catch (Exception ex)
        {
            _closing = _allowClose = false;
            IsEnabled = true;
            Show();
            UpdateVisualState();
            AddLog(ex.Message);
            System.Windows.MessageBox.Show("Отключение не завершено. " + ex.Message, "Lumen");
            return;
        }
        _notifyIcon?.Dispose();
        SaveSettings();
        _shutdownComplete = true;
        Close();
    }

    private static SolidColorBrush Brush(string color) => new((Color)ColorConverter.ConvertFromString(color));
}
