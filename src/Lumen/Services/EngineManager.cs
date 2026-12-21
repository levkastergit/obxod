using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Lumen.Models;

namespace Lumen.Services;

public sealed class EngineManager : IDisposable
{
    private const string ResourceName = "Lumen.Resources.engine.zip";
    private Process? _process;
    private bool _stopping;
    private string _lastEngineMessage = string.Empty;

    public EngineManager()
    {
        EngineDirectory = ExtractEngine();
        EnsureUserLists();
    }

    public string EngineDirectory { get; }
    public string BinDirectory => Path.Combine(EngineDirectory, "bin");
    public bool IsRunning => _process is { HasExited: false };

    public event Action<string>? LogReceived;
    public event Action? UnexpectedExit;

    public IReadOnlyList<StrategyInfo> LoadStrategies()
    {
        var strategies = Directory.GetFiles(EngineDirectory, "general*.bat")
            .Select(path =>
            {
                var id = Path.GetFileNameWithoutExtension(path);
                return new StrategyInfo
                {
                    Id = id,
                    DisplayName = GetDisplayName(id),
                    Description = GetDescription(id),
                    FilePath = path
                };
            })
            .OrderBy(strategy => GetOrder(strategy.Id))
            .ThenBy(strategy => strategy.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (strategies.Length == 0)
        {
            throw new FileNotFoundException("Во встроенном пакете не найдены стратегии.");
        }

        return strategies;
    }

    public async Task StartAsync(StrategyInfo strategy)
    {
        if (IsRunning)
        {
            return;
        }

        if (HasConflicts())
        {
            throw new InvalidOperationException("Обнаружен другой запущенный Zapret. Остановите его перед запуском Lumen.");
        }

        _process?.Dispose();
        _lastEngineMessage = string.Empty;
        var executable = Path.Combine(BinDirectory, "winws2.exe");
        var arguments = BuildArguments(strategy);
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            Arguments = arguments,
            WorkingDirectory = BinDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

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
                LogReceived?.Invoke("Движок неожиданно завершил работу.");
                UnexpectedExit?.Invoke();
            }
        };

        try
        {
            if (!EngineJob.Start(process))
            {
                throw new InvalidOperationException("Windows не смогла запустить движок.");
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
        LogReceived?.Invoke($"Запущена стратегия: {strategy.DisplayName}.");
        await Task.Delay(1200);

        if (process.HasExited)
        {
            var details = string.IsNullOrWhiteSpace(_lastEngineMessage) ? "Проверьте конфликт с другими средствами обхода и антивирусом." : _lastEngineMessage;
            throw new InvalidOperationException($"Движок завершил работу с кодом {process.ExitCode}. {details}");
        }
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
                if (!process.WaitForExit(5000))
                    throw new TimeoutException("Движок ещё работает. Повторите отключение.");
            }

            LogReceived?.Invoke("Движок остановлен.");
        }
        finally
        {
            _stopping = false;
            if (process.HasExited)
            {
                _process = null;
                process.Dispose();
            }
        }
    }

    public void Dispose() => Stop();

    private static string ExtractEngine()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var hashStream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Встроенный движок повреждён или отсутствует.");
        var version = Convert.ToHexString(SHA256.HashData(hashStream))[..16].ToLowerInvariant();
        var target = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Lumen",
            "engine",
            version);
        var executable = Path.Combine(target, "bin", "winws2.exe");
        if (File.Exists(executable))
        {
            return target;
        }

        Directory.CreateDirectory(target);
        using var archiveStream = assembly.GetManifestResourceStream(ResourceName)!;
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read);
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

    private void EnsureUserLists()
    {
        var lists = Path.Combine(EngineDirectory, "lists");
        // Keep application domains separate from user edits, including on existing installs.
        File.WriteAllText(Path.Combine(lists, "list-lumen-revo.txt"), "revo.wsonigaming.com\r\ntailscale.com\r\n");
        var defaults = new Dictionary<string, string>
        {
            ["list-general-user.txt"] = "# Never leave this file empty\r\ndomain.example.abc\r\n",
            ["list-exclude-user.txt"] = "domain.example.abc\r\n",
            ["ipset-exclude-user.txt"] = "203.0.113.113/32\r\n"
        };
        foreach (var (name, contents) in defaults)
        {
            var path = Path.Combine(lists, name);
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                File.WriteAllText(path, contents);
            }
        }
    }

    private string BuildArguments(StrategyInfo strategy)
    {
        var lines = File.ReadAllLines(strategy.FilePath);
        var start = Array.FindIndex(lines, line => line.Contains("winws2.exe", StringComparison.OrdinalIgnoreCase) && line.TrimStart().StartsWith("start ", StringComparison.OrdinalIgnoreCase));
        if (start < 0)
        {
            throw new InvalidOperationException($"Не удалось прочитать стратегию {strategy.DisplayName}.");
        }

        var command = new StringBuilder();
        for (var index = start; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (index > start && line.Length == 0)
            {
                continue;
            }

            if (index == start)
            {
                var marker = line.IndexOf("winws2.exe\"", StringComparison.OrdinalIgnoreCase);
                if (marker < 0)
                {
                    throw new InvalidOperationException($"Некорректная команда в стратегии {strategy.DisplayName}.");
                }

                line = line[(marker + "winws2.exe\"".Length)..];
            }

            var continued = line.EndsWith('^');
            if (continued)
            {
                line = line[..^1];
            }

            command.Append(' ').Append(line.Trim());
            if (!continued)
            {
                break;
            }
        }

        return command.ToString()
            .Replace("--hostlist=\"%LISTS%list-general-user.txt\"",
                "--hostlist=\"%LISTS%list-general-user.txt\" --hostlist=\"%LISTS%list-lumen-revo.txt\"", StringComparison.OrdinalIgnoreCase)
            .Replace("%BIN%", BinDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("%LISTS%", Path.Combine(EngineDirectory, "lists") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("%LUA%", Path.Combine(EngineDirectory, "lua") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("%GameFilterTCP%", "12", StringComparison.OrdinalIgnoreCase)
            .Replace("%GameFilterUDP%", "12", StringComparison.OrdinalIgnoreCase);
    }

    private void ForwardOutput(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        _lastEngineMessage = message.Trim();
        LogReceived?.Invoke(_lastEngineMessage);
    }

    internal static bool HasConflicts()
    {
        foreach (var name in new[] { "winws2", "winws" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    if (!process.HasExited)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static string GetDisplayName(string id)
    {
        if (id.Equals("general", StringComparison.OrdinalIgnoreCase))
        {
            return "Основная";
        }

        var suffix = id["general".Length..].Trim().Trim('(', ')').Trim();
        return suffix
            .Replace("ALT", "ALT ", StringComparison.OrdinalIgnoreCase)
            .Replace("FAKE TLS AUTO", "Fake TLS Auto ", StringComparison.OrdinalIgnoreCase)
            .Replace("SIMPLE FAKE", "Simple Fake ", StringComparison.OrdinalIgnoreCase)
            .Replace("EXP", "Experimental ", StringComparison.OrdinalIgnoreCase)
            .Replace("  ", " ")
            .Trim();
    }

    private static string GetDescription(string id)
    {
        if (id.Equals("general", StringComparison.OrdinalIgnoreCase))
        {
            return "Сбалансированная стратегия для YouTube и Discord. Рекомендуется начать с неё.";
        }

        if (id.Contains("SIMPLE FAKE", StringComparison.OrdinalIgnoreCase))
        {
            return "Более простая подмена пакетов. Может помочь, если основные варианты не работают.";
        }

        if (id.Contains("FAKE TLS AUTO", StringComparison.OrdinalIgnoreCase))
        {
            return "Продвинутая TLS-стратегия с автоматическим формированием обходного трафика.";
        }

        if (id.Contains("EXP", StringComparison.OrdinalIgnoreCase))
        {
            return "Экспериментальный вариант. Используйте, если остальные стратегии не подошли.";
        }

        return "Альтернативные параметры фрагментации и обхода DPI. Эффективность зависит от провайдера.";
    }

    private static int GetOrder(string id)
    {
        if (id.Equals("general", StringComparison.OrdinalIgnoreCase)) return 0;
        if (id.Contains("ALT", StringComparison.OrdinalIgnoreCase) && !id.Contains("FAKE", StringComparison.OrdinalIgnoreCase)) return 1;
        if (id.Contains("SIMPLE FAKE", StringComparison.OrdinalIgnoreCase)) return 2;
        if (id.Contains("FAKE TLS AUTO", StringComparison.OrdinalIgnoreCase)) return 3;
        return 4;
    }
}
