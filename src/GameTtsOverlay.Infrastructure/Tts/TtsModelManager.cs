using System.Diagnostics;
using GameTtsOverlay.Core.Logging;
using GameTtsOverlay.Core.Models;

namespace GameTtsOverlay.Infrastructure.Tts;

public sealed record PiperVoiceInfo(
    string VoiceId,
    string Language,
    string DisplayName,
    string Gender,
    int EstimatedMb,
    string OnnxUrl,
    string ConfigUrl);

public sealed record SileroModelInfo(
    string Language,
    string FileName,
    int EstimatedMb,
    string DownloadUrl);

public sealed record TtsAssetStatus(
    TtsProviderKind Provider,
    string Language,
    string SpeakerOrVoice,
    bool IsReadyToUse,
    bool IsVenvReady,
    bool IsPackageInstalled,
    bool IsModelDownloaded,
    string? ModelFilePath,
    long InstalledModelBytes,
    int EstimatedDownloadMb,
    int InstalledModelsCountForProvider,
    string? WorkerDirectory);

/// <summary>
/// Catalog of curated Piper ONNX voices (HuggingFace rhasspy/piper-voices v1.0.0)
/// and Silero PyTorch checkpoints.
/// </summary>
public static class PiperVoiceCatalog
{
    private const string HfBase = "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0";

    public static IReadOnlyList<PiperVoiceInfo> AllVoices { get; } =
    [
        new(
            "ru_RU-dmitri-medium",
            "ru",
            "Dmitri (RU, мужской)",
            "Male",
            63,
            $"{HfBase}/ru/ru_RU/dmitri/medium/ru_RU-dmitri-medium.onnx",
            $"{HfBase}/ru/ru_RU/dmitri/medium/ru_RU-dmitri-medium.onnx.json"),
        new(
            "ru_RU-irina-medium",
            "ru",
            "Irina (RU, женский)",
            "Female",
            63,
            $"{HfBase}/ru/ru_RU/irina/medium/ru_RU-irina-medium.onnx",
            $"{HfBase}/ru/ru_RU/irina/medium/ru_RU-irina-medium.onnx.json"),
        new(
            "ru_RU-ruslan-medium",
            "ru",
            "Ruslan (RU, глубокий мужской)",
            "Male",
            63,
            $"{HfBase}/ru/ru_RU/ruslan/medium/ru_RU-ruslan-medium.onnx",
            $"{HfBase}/ru/ru_RU/ruslan/medium/ru_RU-ruslan-medium.onnx.json"),
        new(
            "ru_RU-denis-medium",
            "ru",
            "Denis (RU, мужской)",
            "Male",
            63,
            $"{HfBase}/ru/ru_RU/denis/medium/ru_RU-denis-medium.onnx",
            $"{HfBase}/ru/ru_RU/denis/medium/ru_RU-denis-medium.onnx.json"),
        new(
            "en_US-lessac-medium",
            "en",
            "Lessac (EN-US, female)",
            "Female",
            63,
            $"{HfBase}/en/en_US/lessac/medium/en_US-lessac-medium.onnx",
            $"{HfBase}/en/en_US/lessac/medium/en_US-lessac-medium.onnx.json"),
        new(
            "en_US-ryan-medium",
            "en",
            "Ryan (EN-US, male)",
            "Male",
            63,
            $"{HfBase}/en/en_US/ryan/medium/en_US-ryan-medium.onnx",
            $"{HfBase}/en/en_US/ryan/medium/en_US-ryan-medium.onnx.json"),
        new(
            "en_GB-alan-medium",
            "en",
            "Alan (EN-GB, male)",
            "Male",
            63,
            $"{HfBase}/en/en_GB/alan/medium/en_GB-alan-medium.onnx",
            $"{HfBase}/en/en_GB/alan/medium/en_GB-alan-medium.onnx.json")
    ];

    public static IReadOnlyList<SileroModelInfo> SileroModels { get; } =
    [
        new("ru", "v5_ru.pt", 145, "https://models.silero.ai/models/tts/ru/v5_ru.pt"),
        new("en", "v3_en.pt", 55, "https://models.silero.ai/models/tts/en/v3_en.pt")
    ];

    public static IReadOnlyList<PiperVoiceInfo> GetVoicesForLanguage(string language)
    {
        var lang = NormalizeLanguage(language);
        return AllVoices
            .Where(v => string.Equals(v.Language, lang, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public static string GetDefaultVoice(string language)
    {
        var lang = NormalizeLanguage(language);
        return lang == "en" ? "en_US-lessac-medium" : "ru_RU-dmitri-medium";
    }

    public static PiperVoiceInfo? FindById(string? voiceId)
    {
        if (string.IsNullOrWhiteSpace(voiceId)) return null;
        return AllVoices.FirstOrDefault(v =>
            string.Equals(v.VoiceId, voiceId.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public static SileroModelInfo GetSileroModel(string language)
    {
        var lang = NormalizeLanguage(language);
        return SileroModels.First(m => string.Equals(m.Language, lang, StringComparison.OrdinalIgnoreCase));
    }

    public static string ResolvePiperVoiceId(string? speaker, string language)
    {
        var found = FindById(speaker);
        if (found is not null)
        {
            return found.VoiceId;
        }

        if (!string.IsNullOrWhiteSpace(speaker) && speaker.Contains('-', StringComparison.Ordinal))
        {
            return speaker.Trim();
        }

        return GetDefaultVoice(language);
    }

    private static string NormalizeLanguage(string? language) =>
        string.Equals(language?.Trim(), "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";
}

/// <summary>
/// Manages local TTS models and Python engine packages for Silero and Piper ONNX:
/// checks installation state, downloads opt-in models/packages with progress, and deletes/uninstalls cleanly.
/// </summary>
public sealed class TtsModelManager
{
    private const int SileroPackageEstimateMb = 2300;
    private const int PiperPackageEstimateMb = 55;

    private readonly IAppLogger _logger;
    private readonly HttpClient _httpClient;

    public TtsModelManager(IAppLogger? logger = null, HttpClient? httpClient = null)
    {
        _logger = logger ?? NullAppLogger.Instance;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
    }

    public string? TryFindWorkerDirectory(string? customScriptPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customScriptPath) && File.Exists(customScriptPath))
        {
            return Path.GetDirectoryName(customScriptPath);
        }

        foreach (var startDir in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            if (string.IsNullOrWhiteSpace(startDir)) continue;
            var dir = new DirectoryInfo(startDir);
            for (var depth = 0; depth < 8 && dir is not null; depth++)
            {
                var candidate = Path.Combine(dir.FullName, "worker");
                if (Directory.Exists(candidate) &&
                    (File.Exists(Path.Combine(candidate, "silero_worker.py")) ||
                     File.Exists(Path.Combine(candidate, "piper_worker.py"))))
                {
                    return candidate;
                }

                dir = dir.Parent;
            }
        }

        return null;
    }

    public TtsAssetStatus GetAssetStatus(
        TtsProviderKind provider,
        string language,
        string speaker,
        string? customPythonPath = null,
        string? customScriptPath = null)
    {
        var lang = string.Equals(language?.Trim(), "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";

        if (provider == TtsProviderKind.WindowsSapi)
        {
            var voices = SapiTtsProvider.GetInstalledVoices(null);
            return new TtsAssetStatus(
                Provider: provider,
                Language: lang,
                SpeakerOrVoice: speaker,
                IsReadyToUse: voices.Count > 0,
                IsVenvReady: true,
                IsPackageInstalled: true,
                IsModelDownloaded: voices.Count > 0,
                ModelFilePath: null,
                InstalledModelBytes: 0,
                EstimatedDownloadMb: 0,
                InstalledModelsCountForProvider: voices.Count,
                WorkerDirectory: null);
        }

        var workerDir = TryFindWorkerDirectory(customScriptPath);
        if (string.IsNullOrWhiteSpace(workerDir))
        {
            var fallbackMb = provider == TtsProviderKind.SileroSidecar
                ? SileroPackageEstimateMb + PiperVoiceCatalog.GetSileroModel(lang).EstimatedMb
                : PiperPackageEstimateMb + 63;

            return new TtsAssetStatus(
                Provider: provider,
                Language: lang,
                SpeakerOrVoice: speaker,
                IsReadyToUse: false,
                IsVenvReady: false,
                IsPackageInstalled: false,
                IsModelDownloaded: false,
                ModelFilePath: null,
                InstalledModelBytes: 0,
                EstimatedDownloadMb: fallbackMb,
                InstalledModelsCountForProvider: 0,
                WorkerDirectory: null);
        }

        var pythonExe = ResolvePythonExe(workerDir, customPythonPath);
        var isVenvReady = File.Exists(pythonExe);
        var isPackageInstalled = isVenvReady && IsPackageInstalledInVenv(pythonExe, provider);

        if (provider == TtsProviderKind.SileroSidecar)
        {
            var sileroModel = PiperVoiceCatalog.GetSileroModel(lang);
            var modelsDir = Path.Combine(workerDir, "models");
            var modelPath = Path.Combine(modelsDir, sileroModel.FileName);
            var modelExists = File.Exists(modelPath);
            var bytes = modelExists ? new FileInfo(modelPath).Length : 0L;
            var count = CountInstalledSileroModels(modelsDir);

            var estMb = 0;
            if (!isPackageInstalled) estMb += SileroPackageEstimateMb;
            if (!modelExists) estMb += sileroModel.EstimatedMb;

            return new TtsAssetStatus(
                Provider: provider,
                Language: lang,
                SpeakerOrVoice: speaker,
                IsReadyToUse: isVenvReady && isPackageInstalled && modelExists,
                IsVenvReady: isVenvReady,
                IsPackageInstalled: isPackageInstalled,
                IsModelDownloaded: modelExists,
                ModelFilePath: modelPath,
                InstalledModelBytes: bytes,
                EstimatedDownloadMb: estMb,
                InstalledModelsCountForProvider: count,
                WorkerDirectory: workerDir);
        }
        else
        {
            var voiceId = PiperVoiceCatalog.ResolvePiperVoiceId(speaker, lang);
            var voiceInfo = PiperVoiceCatalog.FindById(voiceId);
            var piperModelsDir = Path.Combine(workerDir, "models", "piper");
            var onnxPath = Path.Combine(piperModelsDir, $"{voiceId}.onnx");
            var configPath = onnxPath + ".json";
            var modelExists = File.Exists(onnxPath) && File.Exists(configPath);
            var bytes = 0L;
            if (File.Exists(onnxPath)) bytes += new FileInfo(onnxPath).Length;
            if (File.Exists(configPath)) bytes += new FileInfo(configPath).Length;
            var count = CountInstalledPiperVoices(piperModelsDir);

            var estMb = 0;
            if (!isPackageInstalled) estMb += PiperPackageEstimateMb;
            if (!modelExists) estMb += voiceInfo?.EstimatedMb ?? 63;

            return new TtsAssetStatus(
                Provider: provider,
                Language: lang,
                SpeakerOrVoice: voiceId,
                IsReadyToUse: isVenvReady && isPackageInstalled && modelExists,
                IsVenvReady: isVenvReady,
                IsPackageInstalled: isPackageInstalled,
                IsModelDownloaded: modelExists,
                ModelFilePath: onnxPath,
                InstalledModelBytes: bytes,
                EstimatedDownloadMb: estMb,
                InstalledModelsCountForProvider: count,
                WorkerDirectory: workerDir);
        }
    }

    public IReadOnlySet<string> GetDownloadedPiperVoiceIds(string? customScriptPath = null)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var workerDir = TryFindWorkerDirectory(customScriptPath);
        if (string.IsNullOrWhiteSpace(workerDir)) return result;

        var piperDir = Path.Combine(workerDir, "models", "piper");
        if (!Directory.Exists(piperDir)) return result;

        foreach (var onnxPath in Directory.EnumerateFiles(piperDir, "*.onnx"))
        {
            if (File.Exists(onnxPath + ".json"))
            {
                result.Add(Path.GetFileNameWithoutExtension(onnxPath));
            }
        }

        return result;
    }

    public async Task EnsureDownloadedAsync(
        TtsProviderKind provider,
        string language,
        string speaker,
        IProgress<string>? progress = null,
        string? customPythonPath = null,
        string? customScriptPath = null,
        CancellationToken cancellationToken = default)
    {
        if (provider == TtsProviderKind.WindowsSapi)
        {
            return;
        }

        var workerDir = TryFindWorkerDirectory(customScriptPath)
            ?? throw new DirectoryNotFoundException("Папка worker/ не найдена рядом с приложением.");

        var pythonExe = await EnsureVenvExistsAsync(workerDir, customPythonPath, progress, cancellationToken)
            .ConfigureAwait(false);

        if (!IsPackageInstalledInVenv(pythonExe, provider))
        {
            await InstallProviderPackageAsync(pythonExe, provider, progress, cancellationToken).ConfigureAwait(false);
        }

        var lang = string.Equals(language?.Trim(), "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";

        if (provider == TtsProviderKind.SileroSidecar)
        {
            var model = PiperVoiceCatalog.GetSileroModel(lang);
            var modelsDir = Path.Combine(workerDir, "models");
            Directory.CreateDirectory(modelsDir);
            var targetPath = Path.Combine(modelsDir, model.FileName);

            if (!File.Exists(targetPath))
            {
                _logger.Info("Models", $"Downloading Silero model {model.FileName} from {model.DownloadUrl}");
                await DownloadFileAtomicAsync(model.DownloadUrl, targetPath, model.FileName, progress, cancellationToken)
                    .ConfigureAwait(false);
                _logger.Info("Models", $"Downloaded Silero model {model.FileName} ({new FileInfo(targetPath).Length / (1024.0 * 1024.0):F1} MB)");
            }
        }
        else if (provider == TtsProviderKind.PiperOnnx)
        {
            var voiceId = PiperVoiceCatalog.ResolvePiperVoiceId(speaker, lang);
            var info = PiperVoiceCatalog.FindById(voiceId)
                ?? throw new InvalidOperationException($"Неизвестный голос Piper: '{voiceId}'.");

            var piperDir = Path.Combine(workerDir, "models", "piper");
            Directory.CreateDirectory(piperDir);

            var onnxPath = Path.Combine(piperDir, $"{info.VoiceId}.onnx");
            var cfgPath = onnxPath + ".json";

            if (!File.Exists(onnxPath))
            {
                _logger.Info("Models", $"Downloading Piper voice {info.VoiceId}.onnx");
                await DownloadFileAtomicAsync(info.OnnxUrl, onnxPath, $"{info.VoiceId}.onnx", progress, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (!File.Exists(cfgPath))
            {
                await DownloadFileAtomicAsync(info.ConfigUrl, cfgPath, $"{info.VoiceId}.onnx.json", progress, cancellationToken)
                    .ConfigureAwait(false);
            }

            _logger.Info("Models", $"Piper voice ready: {info.VoiceId}");
        }
    }

    public int DeleteModel(
        TtsProviderKind provider,
        string language,
        string speaker,
        string? customScriptPath = null)
    {
        if (provider == TtsProviderKind.WindowsSapi)
        {
            return 0;
        }

        var workerDir = TryFindWorkerDirectory(customScriptPath);
        if (string.IsNullOrWhiteSpace(workerDir))
        {
            return 0;
        }

        var lang = string.Equals(language?.Trim(), "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";

        if (provider == TtsProviderKind.SileroSidecar)
        {
            var model = PiperVoiceCatalog.GetSileroModel(lang);
            var modelsDir = Path.Combine(workerDir, "models");
            var targetPath = Path.Combine(modelsDir, model.FileName);
            TryDeleteFile(targetPath);
            _logger.Info("Models", $"Deleted Silero model: {targetPath}");
            return CountInstalledSileroModels(modelsDir);
        }
        else
        {
            var voiceId = PiperVoiceCatalog.ResolvePiperVoiceId(speaker, lang);
            var piperDir = Path.Combine(workerDir, "models", "piper");
            var onnxPath = Path.Combine(piperDir, $"{voiceId}.onnx");
            var cfgPath = onnxPath + ".json";
            TryDeleteFile(onnxPath);
            TryDeleteFile(cfgPath);
            _logger.Info("Models", $"Deleted Piper voice: {voiceId}");
            return CountInstalledPiperVoices(piperDir);
        }
    }

    public async Task UninstallProviderPackageAsync(
        TtsProviderKind provider,
        IProgress<string>? progress = null,
        string? customPythonPath = null,
        string? customScriptPath = null,
        CancellationToken cancellationToken = default)
    {
        if (provider == TtsProviderKind.WindowsSapi) return;

        var workerDir = TryFindWorkerDirectory(customScriptPath);
        if (string.IsNullOrWhiteSpace(workerDir)) return;

        var pythonExe = ResolvePythonExe(workerDir, customPythonPath);
        if (!File.Exists(pythonExe)) return;

        if (provider == TtsProviderKind.PiperOnnx)
        {
            progress?.Report("Удаление пакетов piper-tts и onnxruntime...");
            _logger.Info("Models", "Uninstalling piper-tts and onnxruntime from worker/.venv");
            await RunProcessAsync(pythonExe, "-m pip uninstall -y piper-tts onnxruntime", workerDir, cancellationToken)
                .ConfigureAwait(false);
        }
        else if (provider == TtsProviderKind.SileroSidecar)
        {
            progress?.Report("Удаление пакета PyTorch (torch)...");
            _logger.Info("Models", "Uninstalling torch from worker/.venv");
            await RunProcessAsync(pythonExe, "-m pip uninstall -y torch", workerDir, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task<string> EnsureVenvExistsAsync(
        string workerDir,
        string? customPythonPath,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var pythonExe = ResolvePythonExe(workerDir, customPythonPath);
        if (File.Exists(pythonExe))
        {
            return pythonExe;
        }

        if (!string.IsNullOrWhiteSpace(customPythonPath))
        {
            throw new FileNotFoundException($"Указанный Python не найден: {customPythonPath}");
        }

        progress?.Report("Создание виртуального окружения Python (worker/.venv)...");
        var (hostExe, hostPrefixArgs) = await FindSystemPythonAsync(cancellationToken).ConfigureAwait(false);
        var venvDir = Path.Combine(workerDir, ".venv");
        var args = string.IsNullOrWhiteSpace(hostPrefixArgs)
            ? $"-m venv \"{venvDir}\""
            : $"{hostPrefixArgs} -m venv \"{venvDir}\"";

        await RunProcessAsync(hostExe, args, workerDir, cancellationToken).ConfigureAwait(false);

        if (!File.Exists(pythonExe))
        {
            throw new InvalidOperationException($"Не удалось создать окружение Python: {pythonExe}");
        }

        return pythonExe;
    }

    private async Task InstallProviderPackageAsync(
        string pythonExe,
        TtsProviderKind provider,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var workDir = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(pythonExe))) ?? AppContext.BaseDirectory;

        if (provider == TtsProviderKind.PiperOnnx)
        {
            progress?.Report("Установка piper-tts и pymorphy3 (~55 МБ)...");
            _logger.Info("Models", "Installing piper-tts and pymorphy3 into worker/.venv");
            await RunProcessAsync(pythonExe, "-m pip install --upgrade piper-tts pymorphy3", workDir, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (provider == TtsProviderKind.SileroSidecar)
        {
            var hasNvidia = await HasNvidiaGpuAsync(cancellationToken).ConfigureAwait(false);
            var torchIndex = hasNvidia
                ? "https://download.pytorch.org/whl/cu128"
                : "https://download.pytorch.org/whl/cpu";

            progress?.Report(hasNvidia
                ? "Установка PyTorch CUDA + зависимостей (~2.3 ГБ, займёт 2-5 мин)..."
                : "Установка PyTorch CPU + зависимостей (~250 МБ)...");

            _logger.Info("Models", $"Installing torch ({(hasNvidia ? "cu128" : "cpu")}) and dependencies into worker/.venv");
            await RunProcessAsync(
                pythonExe,
                $"-m pip install --upgrade torch --index-url {torchIndex}",
                workDir,
                cancellationToken).ConfigureAwait(false);

            await RunProcessAsync(
                pythonExe,
                "-m pip install --upgrade numpy scipy pymorphy3",
                workDir,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task DownloadFileAtomicAsync(
        string url,
        string destinationPath,
        string label,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var tempPath = destinationPath + ".download";
        TryDeleteFile(tempPath);

        try
        {
            using var response = await _httpClient
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength;
            await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long received = 0;
                var lastReportMs = 0L;
                var sw = Stopwatch.StartNew();

                while (true)
                {
                    var read = await contentStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    received += read;

                    if (progress is not null && sw.ElapsedMilliseconds - lastReportMs >= 250)
                    {
                        lastReportMs = sw.ElapsedMilliseconds;
                        if (totalBytes is > 0)
                        {
                            var pct = (int)Math.Clamp(received * 100 / totalBytes.Value, 0, 100);
                            progress.Report($"Скачивание {label}: {pct}% ({received / 1048576.0:F1} / {totalBytes.Value / 1048576.0:F1} МБ)");
                        }
                        else
                        {
                            progress.Report($"Скачивание {label}: {received / 1048576.0:F1} МБ");
                        }
                    }
                }
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            progress?.Report($"Готово: {label}");
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private static async Task<(string Exe, string PrefixArgs)> FindSystemPythonAsync(CancellationToken cancellationToken)
    {
        var candidates = new (string Exe, string Prefix)[]
        {
            ("py", "-3.11"),
            ("py", "-3.12"),
            ("py", "-3.10"),
            ("python", string.Empty)
        };

        foreach (var (exe, prefix) in candidates)
        {
            try
            {
                var verArgs = string.IsNullOrWhiteSpace(prefix) ? "--version" : $"{prefix} --version";
                var (code, output) = await TryRunCommandAsync(exe, verArgs, cancellationToken).ConfigureAwait(false);
                if (code == 0 && output.Contains("Python 3.", StringComparison.OrdinalIgnoreCase))
                {
                    return (exe, prefix);
                }
            }
            catch
            {
            }
        }

        throw new InvalidOperationException(
            "Не найден установленный Python 3.10–3.12. Установите Python с python.org (или используйте Windows SAPI без Python).");
    }

    private static async Task<bool> HasNvidiaGpuAsync(CancellationToken cancellationToken)
    {
        try
        {
            var (code, _) = await TryRunCommandAsync("nvidia-smi", "-L", cancellationToken).ConfigureAwait(false);
            return code == 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(int ExitCode, string Output)> TryRunCommandAsync(
        string exe,
        string args,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var proc = Process.Start(psi);
        if (proc is null) return (-1, string.Empty);

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
        await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        var output = (await stdoutTask.ConfigureAwait(false)) + (await stderrTask.ConfigureAwait(false));
        return (proc.ExitCode, output);
    }

    private static async Task RunProcessAsync(
        string exe,
        string args,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Не удалось запустить: {exe} {args}");

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);

        await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        _ = await stdoutTask.ConfigureAwait(false);

        if (proc.ExitCode != 0)
        {
            var tail = stderr.Length > 600 ? stderr[^600..] : stderr;
            throw new InvalidOperationException($"Команда завершилась с кодом {proc.ExitCode}: {tail.Trim()}");
        }
    }

    private static string ResolvePythonExe(string workerDir, string? customPythonPath) =>
        !string.IsNullOrWhiteSpace(customPythonPath)
            ? customPythonPath
            : Path.Combine(workerDir, ".venv", "Scripts", "python.exe");

    private static bool IsPackageInstalledInVenv(string pythonExe, TtsProviderKind provider)
    {
        var scriptsDir = Path.GetDirectoryName(pythonExe);
        var venvDir = scriptsDir is not null ? Path.GetDirectoryName(scriptsDir) : null;
        if (string.IsNullOrWhiteSpace(venvDir)) return false;

        var sitePackages = Path.Combine(venvDir, "Lib", "site-packages");
        if (!Directory.Exists(sitePackages)) return false;

        return provider switch
        {
            TtsProviderKind.SileroSidecar => File.Exists(Path.Combine(sitePackages, "torch", "__init__.py")),
            TtsProviderKind.PiperOnnx =>
                File.Exists(Path.Combine(sitePackages, "piper_tts", "__init__.py")) ||
                File.Exists(Path.Combine(sitePackages, "piper", "__init__.py")),
            _ => true
        };
    }

    private static int CountInstalledSileroModels(string modelsDir)
    {
        if (!Directory.Exists(modelsDir)) return 0;
        return PiperVoiceCatalog.SileroModels.Count(m => File.Exists(Path.Combine(modelsDir, m.FileName)));
    }

    private static int CountInstalledPiperVoices(string piperModelsDir)
    {
        if (!Directory.Exists(piperModelsDir)) return 0;
        return Directory.EnumerateFiles(piperModelsDir, "*.onnx")
            .Count(onnx => File.Exists(onnx + ".json"));
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
