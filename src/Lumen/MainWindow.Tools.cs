using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Lumen.Services;
using QRCoder;

namespace Lumen;

public partial class MainWindow
{
    private PhoneRelay? _relay;
    private CancellationTokenSource? _search;
    private bool _closing;

    private void Phone_Click(object sender, RoutedEventArgs e)
    {
        if (PhonePanel.IsVisible)
        {
            ClosePhone();
            return;
        }

        try
        {
            var choices = HomeNetwork.Available().ToArray();
            Networks.ItemsSource = choices;
            Networks.SelectedIndex = 0;
            PhonePanel.Visibility = Visibility.Visible;
            PhoneButton.Content = "Закрыть";
            PhoneHint.Text = choices.Length == 0
                ? "Нет локального IPv4. Подключите ПК к домашнему роутеру и откройте эту панель снова."
                : "Выберите домашнюю сеть. Lumen запустит прокси и разрешит подключения из этой подсети в частном профиле Windows до остановки прокси.";
            Networks.Visibility = ShareButton.Visibility = choices.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            PhonePanel.BringIntoView();
        }
        catch (Exception ex) { ShowToast(ex.Message); }
    }

    private async void Share_Click(object sender, RoutedEventArgs e)
    {
        if (Networks.SelectedItem is not HomeNetwork network || _telegramBusy || _relay != null) return;
        ShareButton.IsEnabled = Networks.IsEnabled = PhoneButton.IsEnabled = false;
        try
        {
            await StartTelegramEngineAsync();
            if (_closing || !_telegramEngine.IsRunning || PhonePanel.Visibility != Visibility.Visible) return;
            if (_settings.TelegramHost != "127.0.0.1" || !HomeNetwork.Available().Contains(network))
                throw new InvalidOperationException("Проверьте адрес сети и локальный прокси 127.0.0.1.");
            var url = $"https://t.me/proxy?server={network.Address}&port={_settings.TelegramPort}&secret=dd{_settings.TelegramSecret}";
            using var qr = QRCodeGenerator.GenerateQrCode(url, QRCodeGenerator.ECCLevel.M);
            using var png = new PngByteQRCode(qr);
            using var stream = new MemoryStream(png.GetGraphic(8));
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            _relay = new PhoneRelay(network, _settings.TelegramPort);
            PhoneQR.Source = bitmap;
            PhoneLink.Text = url;
            PhoneQR.Visibility = PhoneLink.Visibility = Visibility.Visible;
            Networks.Visibility = ShareButton.Visibility = Visibility.Collapsed;
            PhoneButton.Content = "Отключить доступ с телефона";
            PhoneHint.Text = $"Доступ включён · {network.Address}:{_settings.TelegramPort}\nПодключите телефон к тому же роутеру. Наведите камеру на код и подтвердите подключение в Telegram. Не делитесь кодом.";
            PhonePanel.BringIntoView();
        }
        catch (Exception ex) { PhoneHint.Text = ex.Message; }
        finally { ShareButton.IsEnabled = Networks.IsEnabled = PhoneButton.IsEnabled = true; }
    }

    private void ClosePhone()
    {
        try { _relay?.Dispose(); }
        catch (Exception ex) { AddLog($"Не удалось удалить правило брандмауэра Lumen Telegram LAN — {ex.Message}"); }
        _relay = null;
        PhoneQR.Source = null;
        PhoneLink.Clear();
        PhoneQR.Visibility = PhoneLink.Visibility = PhonePanel.Visibility = Visibility.Collapsed;
        PhoneButton.Content = "Подключить телефон";
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        if (_search != null)
        {
            _search.Cancel();
            SearchButton.Content = "Отменяем…";
            SearchButton.IsEnabled = false;
            return;
        }
        if (_isBusy || _isTesting) return;

        using var search = _search = new CancellationTokenSource();
        var original = SelectedStrategy;
        bool running = _engine.IsRunning;
        bool found = false;
        SetBusy(true, "Автопоиск обхода…");
        SearchButton.Content = "Отменить поиск";
        int index = 0;
        try
        {
            foreach (var strategy in _strategies.OrderByDescending(s => s == original))
            {
                search.Token.ThrowIfCancellationRequested();
                SearchInfo.Text = $"{++index} из {_strategies.Count} · {strategy.DisplayName}";
                if (index > 1 && _engine.IsRunning) _engine.Stop();
                try
                {
                    if (!_engine.IsRunning) await _engine.StartAsync(strategy);
                }
                catch (Exception ex)
                {
                    AddLog($"{strategy.DisplayName} — {ex.Message}");
                    if (EngineManager.HasConflicts()) throw;
                    continue;
                }
                search.Token.ThrowIfCancellationRequested();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(search.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                var checks = await Task.WhenAll(
                    _connectivityTester.CheckAsync("YouTube", "https://www.youtube.com/", timeout.Token),
                    _connectivityTester.CheckAsync("Discord", "https://discord.com/api/v10/gateway", timeout.Token));
                search.Token.ThrowIfCancellationRequested();
                ShowConnectionResult(YouTubeStatus, checks[0]);
                ShowConnectionResult(DiscordStatus, checks[1]);
                AddLog($"{strategy.DisplayName} · YouTube — {checks[0].Details} · Discord — {checks[1].Details}");
                if (!_engine.IsRunning || !checks.All(r => r.IsReachable)) continue;
                StrategyList.SelectedItem = strategy;
                _settings.SelectedStrategy = strategy.Id;
                SaveSettings();
                found = true;
                SearchInfo.Text = $"Оба сервиса ответили · {strategy.DisplayName}";
                return;
            }
            SearchInfo.Text = "Не удалось подключиться к обоим сервисам.";
        }
        catch (OperationCanceledException) { SearchInfo.Text = "Поиск отменён."; }
        catch (Exception ex) { SearchInfo.Text = ex.Message; }
        finally
        {
            SearchButton.IsEnabled = false;
            if (!found && !_closing)
            {
                try
                {
                    if (_engine.IsRunning && (!running || index > 1)) _engine.Stop();
                    if (running && !_engine.IsRunning) await _engine.StartAsync(original);
                    YouTubeStatus.Text = DiscordStatus.Text = "Не проверено";
                    YouTubeStatus.Foreground = DiscordStatus.Foreground = Brush("#FF8D99AB");
                    YouTubeStatus.ToolTip = DiscordStatus.ToolTip = null;
                }
                catch (Exception ex) { SearchInfo.Text = $"Не удалось вернуть стратегию. {ex.Message}"; }
            }
            _search = null;
            SearchButton.Content = "Автопоиск обхода";
            SetBusy(false);
        }
    }
}
