using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using GameTtsOverlay.Core.Logging;

namespace GameTtsOverlay.Infrastructure.Tts;

/// <summary>
/// Manages the lifecycle of the isolated CPU-only Python Piper ONNX sidecar worker:
/// startup, /health readiness polling, crash watchdog restarts, and leak-free shutdown via Job Objects.
/// </summary>
public sealed class PiperProcessManager : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly IAppLogger _logger;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private WindowsJobObject? _jobObject;
    private Process? _process;
    private CancellationTokenSource? _watchdogCts;
    private Task? _watchdogTask;

    private int _port = 5058;
    private string _defaultVoice = "ru_RU-dmitri-medium";
    private string? _customPythonPath;
    private string? _customScriptPath;
    private bool _stopping;
    private bool _disposed;

    public PiperProcessManager(HttpClient? httpClient = null, IAppLogger? logger = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _logger = logger ?? NullAppLogger.Instance;
    }

    public event Action<SileroWorkerStatus>? StatusChanged;

    public SileroWorkerStatus CurrentStatus { get; private set; } =
        new(SileroWorkerState.Stopped, "cpu", null, "Piper остановлен");

    public int? LastWorkerPid { get; private set; }

    public Uri BaseUri => new($"http://127.0.0.1:{_port}/");

    public void Configure(
        int port,
        string defaultVoice = "ru_RU-dmitri-medium",
        string? customPythonPath = null,
        string? customScriptPath = null)
    {
        _port = port is > 0 and <= 65535 ? port : 5058;
        _defaultVoice = string.IsNullOrWhiteSpace(defaultVoice) ? "ru_RU-dmitri-medium" : defaultVoice.Trim();
        _customPythonPath = customPythonPath;
        _customScriptPath = customScriptPath;
    }

    public async Task EnsureStartedAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_process is { HasExited: false } && await IsHealthyAsync(cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            await StartInternalAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task RestartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _logger.Info("PiperWorker", "Manual Piper worker restart requested.");
            await StopProcessOnlyAsync().ConfigureAwait(false);
            await StartInternalAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync()
    {
        if (_disposed) return;

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _stopping = true;
            if (_watchdogCts is not null)
            {
                await _watchdogCts.CancelAsync().ConfigureAwait(false);
            }

            if (_watchdogTask is not null)
            {
                try
                {
                    await _watchdogTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
                catch
                {
                }
                _watchdogTask = null;
            }

            await StopProcessOnlyAsync().ConfigureAwait(false);
            UpdateStatus(new SileroWorkerStatus(SileroWorkerState.Stopped, "cpu", null, "Piper остановлен"));
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task StartInternalAsync(CancellationToken cancellationToken)
    {
        _stopping = false;
        await StopProcessOnlyAsync().ConfigureAwait(false);

        var (pythonExe, scriptPath, modelsDir) = ResolveWorkerPaths();
        _logger.Info("PiperWorker", $"Starting Piper ONNX sidecar (port={_port}, defaultVoice={_defaultVoice}, python={pythonExe})");
        UpdateStatus(new SileroWorkerStatus(SileroWorkerState.Starting, "cpu", null, "Запуск Piper ONNX воркера..."));

        _jobObject ??= new WindowsJobObject();

        var psi = new ProcessStartInfo
        {
            FileName = pythonExe,
            Arguments = $"\"{scriptPath}\" --host 127.0.0.1 --port {_port} --models-dir \"{modelsDir}\" --default-voice \"{_defaultVoice}\"",
            WorkingDirectory = Path.GetDirectoryName(scriptPath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUNBUFFERED"] = "1";

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var stderrLines = new Queue<string>(16);

        process.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            lock (stderrLines)
            {
                if (stderrLines.Count >= 16) stderrLines.Dequeue();
                stderrLines.Enqueue(e.Data);
            }
        };

        if (!process.Start())
        {
            throw new InvalidOperationException($"Не удалось запустить процесс Python: {pythonExe}");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            _jobObject.AssignProcess(process);
        }
        catch
        {
            TryKillProcess(process);
            throw;
        }

        _process = process;
        LastWorkerPid = process.Id;

        var sw = Stopwatch.StartNew();
        var health = await WaitForReadyAsync(process, stderrLines, cancellationToken).ConfigureAwait(false);
        sw.Stop();

        var voiceCount = health.AvailableVoices?.Count ?? 0;
        var msg = $"Piper ONNX готов (CPU, голосов: {voiceCount})";

        _logger.Info("PiperWorker", $"Piper worker ready (pid={process.Id}, voices={voiceCount}, warmup={sw.ElapsedMilliseconds}ms)");
        UpdateStatus(new SileroWorkerStatus(SileroWorkerState.Ready, "cpu", null, msg));

        StartWatchdog();
    }

    private async Task<PiperHealthResponse> WaitForReadyAsync(
        Process process,
        Queue<string> stderrLines,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (process.HasExited)
            {
                string tail;
                lock (stderrLines)
                {
                    tail = string.Join(Environment.NewLine, stderrLines);
                }

                var msg = $"Piper воркер завершился с кодом {process.ExitCode}. {tail}".Trim();
                _logger.Error("PiperWorker", msg);
                UpdateStatus(new SileroWorkerStatus(SileroWorkerState.Faulted, "cpu", null, msg));
                throw new InvalidOperationException(msg);
            }

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(2));
                using var response = await _httpClient.GetAsync(new Uri(BaseUri, "health"), cts.Token).ConfigureAwait(false);
                var payload = await response.Content.ReadFromJsonAsync<PiperHealthResponse>(cancellationToken: cts.Token).ConfigureAwait(false);

                if (payload is not null)
                {
                    if (payload.Ready)
                    {
                        return payload;
                    }

                    if (!string.IsNullOrWhiteSpace(payload.Error))
                    {
                        UpdateStatus(new SileroWorkerStatus(SileroWorkerState.Faulted, "cpu", null, payload.Error));
                        throw new InvalidOperationException($"Ошибка инициализации Piper ONNX: {payload.Error}");
                    }
                }
            }
            catch (HttpRequestException)
            {
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }

            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        }

        UpdateStatus(new SileroWorkerStatus(SileroWorkerState.Faulted, "cpu", null, "Таймаут ожидания готовности Piper воркера."));
        throw new TimeoutException("Piper воркер не ответил на /health за отведённое время.");
    }

    private void StartWatchdog()
    {
        _watchdogCts?.Cancel();
        _watchdogCts?.Dispose();
        _watchdogCts = new CancellationTokenSource();
        var token = _watchdogCts.Token;

        _watchdogTask = Task.Run(async () =>
        {
            var retryDelayMs = 1000;
            while (!token.IsCancellationRequested && !_stopping && !_disposed)
            {
                try
                {
                    await Task.Delay(3000, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (_stopping || _disposed || token.IsCancellationRequested) break;

                var proc = _process;
                var alive = proc is { HasExited: false } && await IsHealthyAsync(token).ConfigureAwait(false);
                if (alive)
                {
                    retryDelayMs = 1000;
                    continue;
                }

                if (_stopping || _disposed) break;

                _logger.Warn("PiperWorker", "Piper worker unhealthy or exited unexpectedly; attempting watchdog restart.");
                UpdateStatus(new SileroWorkerStatus(
                    SileroWorkerState.Restarting,
                    "cpu",
                    null,
                    "Piper воркер упал, перезапуск..."));

                try
                {
                    await Task.Delay(retryDelayMs, token).ConfigureAwait(false);
                    await EnsureStartedAsync(token).ConfigureAwait(false);
                    retryDelayMs = 1000;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    UpdateStatus(new SileroWorkerStatus(
                        SileroWorkerState.Faulted,
                        "cpu",
                        null,
                        $"Ошибка перезапуска Piper: {ex.Message}"));
                    retryDelayMs = Math.Min(retryDelayMs * 2, 10000);
                }
            }
        }, token);
    }

    private async Task<bool> IsHealthyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(2));
            using var response = await _httpClient.GetAsync(new Uri(BaseUri, "health"), cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            var payload = await response.Content.ReadFromJsonAsync<PiperHealthResponse>(cancellationToken: cts.Token).ConfigureAwait(false);
            return payload?.Ready == true;
        }
        catch
        {
            return false;
        }
    }

    private async Task StopProcessOnlyAsync()
    {
        var proc = _process;
        _process = null;
        if (proc is null) return;

        try
        {
            if (!proc.HasExited)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
                    await _httpClient.PostAsync(new Uri(BaseUri, "shutdown"), null, cts.Token).ConfigureAwait(false);
                    await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            if (!proc.HasExited)
            {
                TryKillProcess(proc);
            }
        }
        finally
        {
            proc.Dispose();
        }
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(2000);
            }
        }
        catch
        {
        }
    }

    private (string PythonExe, string ScriptPath, string ModelsDir) ResolveWorkerPaths()
    {
        var workerRoot = FindWorkerRoot();
        var scriptPath = !string.IsNullOrWhiteSpace(_customScriptPath)
            ? _customScriptPath
            : Path.Combine(workerRoot, "piper_worker.py");

        if (!File.Exists(scriptPath))
        {
            throw new FileNotFoundException($"Не найден скрипт Piper воркера: {scriptPath}");
        }

        var pythonExe = !string.IsNullOrWhiteSpace(_customPythonPath)
            ? _customPythonPath
            : Path.Combine(workerRoot, ".venv", "Scripts", "python.exe");

        if (!File.Exists(pythonExe))
        {
            throw new FileNotFoundException(
                $"Не найден Python в виртуальном окружении: {pythonExe}. Скачайте Piper в Настройках или запустите setup.ps1.");
        }

        var modelsDir = Path.Combine(Path.GetDirectoryName(scriptPath)!, "models", "piper");
        Directory.CreateDirectory(modelsDir);
        return (pythonExe, scriptPath, modelsDir);
    }

    private string FindWorkerRoot()
    {
        if (!string.IsNullOrWhiteSpace(_customScriptPath) && File.Exists(_customScriptPath))
        {
            return Path.GetDirectoryName(_customScriptPath)!;
        }

        foreach (var startDir in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            if (string.IsNullOrWhiteSpace(startDir)) continue;
            var dir = new DirectoryInfo(startDir);
            for (var depth = 0; depth < 8 && dir is not null; depth++)
            {
                var candidate = Path.Combine(dir.FullName, "worker");
                if (File.Exists(Path.Combine(candidate, "piper_worker.py")))
                {
                    return candidate;
                }

                dir = dir.Parent;
            }
        }

        throw new DirectoryNotFoundException(
            "Не найдена папка worker/ со скриптом piper_worker.py.");
    }

    private void UpdateStatus(SileroWorkerStatus status)
    {
        CurrentStatus = status;
        StatusChanged?.Invoke(status);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopping = true;

        try
        {
            _watchdogCts?.Cancel();
        }
        catch
        {
        }

        if (_process is not null)
        {
            TryKillProcess(_process);
            _process.Dispose();
            _process = null;
        }

        _jobObject?.Dispose();
        _jobObject = null;

        _watchdogCts?.Dispose();
        _lifecycleLock.Dispose();
    }

    private sealed class PiperHealthResponse
    {
        [JsonPropertyName("ready")]
        public bool Ready { get; set; }

        [JsonPropertyName("error")]
        public string? Error { get; set; }

        [JsonPropertyName("available_voices")]
        public List<string>? AvailableVoices { get; set; }
    }
}
