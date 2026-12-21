using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Lumen.Models;

namespace Lumen.Services;

public sealed class TelegramProxyEngineManager : IDisposable
{
    private const string ResourceName = "Lumen.Resources.telegram-engine.zip";
    private Process? _process;
    private bool _stopping;
    private string _lastMessage = string.Empty;

    public TelegramProxyEngineManager()
    {
        EngineDirectory = ExtractEngine();
    }

    public string EngineDirectory { get; }
    public bool IsRunning => _process is { HasExited: false };
    public event Action<string>? LogReceived;
    public event Action? UnexpectedExit;

    public async Task StartAsync(AppSettings settings)
    {
        if (IsRunning)
        {
            return;
        }

        EnsurePortAvailable(settings);
        _process?.Dispose();
        _lastMessage = string.Empty;
        var logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumen", "telegram-proxy.log");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(EngineDirectory, "TgWsCore.exe"),
            WorkingDirectory = EngineDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add("--host");
        startInfo.ArgumentList.Add(settings.TelegramHost);
        startInfo.ArgumentList.Add("--port");
        startInfo.ArgumentList.Add(settings.TelegramPort.ToString());
        startInfo.ArgumentList.Add("--secret");
        startInfo.ArgumentList.Add(settings.TelegramSecret);
        startInfo.ArgumentList.Add("--log-file");
        startInfo.ArgumentList.Add(logPath);
        if (!settings.TelegramUseCloudflareFallback)
        {
            startInfo.ArgumentList.Add("--no-cfproxy");
        }
        if (!settings.TelegramUseHttp2)
        {
            startInfo.ArgumentList.Add("--no-h2");
        }

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, args) => ForwardOutput(args.Data);
        process.ErrorDataReceived += (_, args) => ForwardOutput(args.Data);
        process.Exited += (_, _) =>
        {
            if (!ReferenceEquals(_process, process))
            {
                return;
            }

            _process = null;
            if (!_stopping)
            {
                LogReceived?.Invoke("Прокси неожиданно завершил работу.");
                UnexpectedExit?.Invoke();
            }
        };

        try
        {
            if (!EngineJob.Start(process))
            {
                throw new InvalidOperationException("Не удалось запустить локальный прокси.");
            }
        }
        catch
        {
            process.Dispose();
            throw;
        }

        _process = process;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        LogReceived?.Invoke($"Запуск MTProto WebSocket-прокси на {settings.TelegramHost}:{settings.TelegramPort}.");
        await Task.Delay(1600);
        if (process.HasExited)
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(_lastMessage) ? "Движок прокси завершил работу." : _lastMessage);
        }

        LogReceived?.Invoke("Локальный прокси готов к подключению.");
    }

    public void Stop()
    {
        var process = _process;
        if (process is null)
        {
            return;
        }

        _stopping = true;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                process.WaitForExit(5000);
            }
            LogReceived?.Invoke("Локальный прокси остановлен.");
        }
        finally
        {
            _process = null;
            _stopping = false;
            process.Dispose();
        }
    }

    public async Task<bool> CheckEndpointAsync(AppSettings settings)
    {
        try
        {
            using var client = new TcpClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await client.ConnectAsync(settings.TelegramHost, settings.TelegramPort, timeout.Token);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose() => Stop();

    private static void EnsurePortAvailable(AppSettings settings)
    {
        if (!IPAddress.TryParse(settings.TelegramHost, out var address))
        {
            throw new InvalidOperationException("Локальный адрес должен быть IP-адресом.");
        }

        var listener = new TcpListener(address, settings.TelegramPort);
        try
        {
            listener.Start();
        }
        catch (SocketException)
        {
            throw new InvalidOperationException($"Порт {settings.TelegramPort} уже занят. Остановите другой Telegram-прокси и повторите запуск.");
        }
        finally
        {
            listener.Stop();
        }
    }

    private static string ExtractEngine()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var hashStream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Встроенный движок отсутствует.");
        var version = Convert.ToHexString(SHA256.HashData(hashStream))[..16].ToLowerInvariant();
        var target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumen", "engine", version);
        if (File.Exists(Path.Combine(target, "TgWsCore.exe")))
        {
            return target;
        }

        Directory.CreateDirectory(target);
        using var stream = assembly.GetManifestResourceStream(ResourceName)!;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }
            var destination = Path.GetFullPath(Path.Combine(target, entry.FullName));
            if (!destination.StartsWith(Path.GetFullPath(target) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Некорректный путь во встроенном архиве.");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, true);
        }
        return target;
    }

    private void ForwardOutput(string? message)
    {
        if (string.IsNullOrWhiteSpace(message) || message.Contains("Secret:", StringComparison.OrdinalIgnoreCase) || message.Contains("tg://proxy?", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        _lastMessage = message.Trim();
        LogReceived?.Invoke(_lastMessage);
    }
}
