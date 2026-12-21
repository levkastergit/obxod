using System.Text;
using System.Threading;
using System.Windows;
using Lumen.Services;

namespace Lumen;

public partial class MainWindow
{
    private CancellationTokenSource? _measurement;

    private async void Measure_Click(object sender, RoutedEventArgs e)
    {
        if (_measurement != null) { _measurement.Cancel(); return; }
        if (_closing || _isBusy || _isTesting || _vpnBusy || !RevoIdleTestButton.IsEnabled)
        {
            ShowToast("Дождитесь окончания текущей проверки.");
            return;
        }
        if (_lastVpn?.ExitId.Length > 0)
        {
            ShowToast("Отключите VPN и нажмите «Обновить» перед замером.");
            return;
        }
        if (System.Windows.MessageBox.Show(this,
            "Отключите сторонний VPN и приостановите другие загрузки.\n\nLumen временно выключит обход, включит выбранную стратегию и снова выключит обход. Затем вернёт исходный режим. Во время проверки соединения могут прерваться.\n\n18 загрузок по 16 МиБ с Tailscale и Microsoft. Файлы не сохраняются. Начать?",
            "Замер скорости · 288 МиБ", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        using var cancel = _measurement = new CancellationTokenSource();
        var token = cancel.Token;
        var original = _engine.IsRunning;
        var strategy = SelectedStrategy;
        var report = new StringBuilder();
        report.AppendLine($"Lumen {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)} · {strategy.DisplayName} · исходно обход {(original ? "вкл" : "выкл")}");
        report.AppendLine($"MTU 1492 в настройках: {(_settings.MtuCompatibility ? "да" : "нет")} · Tailscale Exit Node: {(_lastVpn == null ? "нет данных" : "выкл")}");
        report.AppendLine("16 МиБ · Мбит/с с подключением (до первого байта)");
        SpeedReport.Text = report.ToString();
        SpeedReport.Visibility = Visibility.Visible;
        CopySpeedButton.Visibility = Visibility.Collapsed;
        MeasureButton.Content = "Отменить";
        SetBusy(true);
        RevoIdleTestButton.IsEnabled = false;
        int step = 0;
        async Task Switch(bool enabled)
        {
            if (enabled)
            {
                if (_settings.MtuCompatibility) await _networkCompatibility.ApplyAsync(_settings);
                if (!_engine.IsRunning) await _engine.StartAsync(strategy);
            }
            else
            {
                await Task.Run(_engine.Stop);
                await _networkCompatibility.RestoreAsync(_settings);
            }
            UpdateVisualState();
        }
        try
        {
            foreach (var phase in new[] { "Без обхода", "С обходом", "После остановки" })
            {
                token.ThrowIfCancellationRequested();
                bool active = phase == "С обходом";
                SpeedStatus.Text = phase + " · переключение…";
                await Switch(active);
                await Task.Delay(750, token);
                report.AppendLine($"— {phase} —");
                foreach (var url in SpeedProbe.Targets)
                {
                    var host = new Uri(url).Host;
                    var samples = new List<SpeedProbe.Sample>();
                    for (int i = 0; i < 3; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!active && EngineManager.HasConflicts())
                            throw new InvalidOperationException("Обнаружен другой winws. Остановите его перед замером.");
                        SpeedStatus.Text = $"{++step}/18 · {phase} · {host}";
                        var sample = await SpeedProbe.Download(url, token);
                        if (_engine.IsRunning != active) throw new InvalidOperationException("Состояние обхода изменилось.");
                        samples.Add(sample);
                    }
                    report.AppendLine($"{host} · {SpeedProbe.Summary(samples)}");
                    SpeedReport.Text = report.ToString();
                    SpeedReport.ScrollToEnd();
                }
            }
            SpeedStatus.Text = "Замер завершён";
        }
        catch (OperationCanceledException) { SpeedStatus.Text = "Замер отменён"; report.AppendLine(SpeedStatus.Text); }
        catch (Exception ex)
        {
            SpeedStatus.Text = "Замер прерван";
            report.AppendLine($"Ошибка замера · {ex.GetType().Name}");
            AddLog(ex.Message);
            ShowToast(ex.Message);
        }
        finally
        {
            MeasureButton.IsEnabled = false;
            try { await Switch(original && !_closing); }
            catch (Exception ex)
            {
                await RestoreIfStoppedAsync();
                SpeedStatus.Text = "Не удалось восстановить режим";
                report.AppendLine(SpeedStatus.Text);
                AddLog(ex.Message);
                ShowToast(ex.Message);
            }
            _measurement = null;
            RevoIdleTestButton.IsEnabled = true;
            SetBusy(false);
            SpeedReport.Text = report.ToString().TrimEnd();
            MeasureButton.IsEnabled = true;
            MeasureButton.Content = "Замер";
            CopySpeedButton.Visibility = Visibility.Visible;
        }
    }

    private void CopySpeed_Click(object sender, RoutedEventArgs e)
    {
        try { System.Windows.Clipboard.SetText(SpeedReport.Text); ShowToast("Отчёт скопирован"); }
        catch (Exception) { ShowToast("Выделите отчёт и нажмите Ctrl+C."); }
    }
}
