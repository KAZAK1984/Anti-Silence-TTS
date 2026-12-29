using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using GameTtsOverlay.Core.Abstractions;
using GameTtsOverlay.Core.Caching;
using GameTtsOverlay.Core.Logging;
using GameTtsOverlay.Core.Models;
using GameTtsOverlay.Core.Normalization;

namespace GameTtsOverlay.Infrastructure.Tts;

/// <summary>
/// Full TTS provider backed by the local GPU/CPU Silero Python HTTP sidecar and an LRU WAV cache.
/// </summary>
public sealed class SileroSidecarTtsProvider : ITtsProvider
{
    private readonly SileroProcessManager _processManager;
    private readonly TtsLruCache _cache;
    private readonly HttpClient _httpClient;
    private readonly IAppLogger _logger;

    public SileroSidecarTtsProvider(
        SileroProcessManager processManager,
        TtsLruCache cache,
        HttpClient? httpClient = null,
        IAppLogger? logger = null)
    {
        _processManager = processManager ?? throw new ArgumentNullException(nameof(processManager));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _logger = logger ?? NullAppLogger.Instance;
    }

    public TtsProviderKind Kind => TtsProviderKind.SileroSidecar;
    public string DisplayName => "Silero GPU Sidecar (v5_ru / v3_en)";
    public bool IsImplemented => true;

    public async Task<byte[]> SynthesizeWavAsync(TtsRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var lang = string.IsNullOrWhiteSpace(request.Language) ? "ru" : request.Language.Trim().ToLowerInvariant();
        var speaker = string.IsNullOrWhiteSpace(request.Speaker)
            ? (lang == "en" ? "en_0" : "aidar")
            : request.Speaker.Trim();
        var sampleRate = request.SampleRate is 8000 or 24000 or 48000 ? request.SampleRate : 48000;

        var useMorphWorker = request.Normalize && lang == "ru";
        var preparedText = PrepareText(request.Text, lang, request.Normalize, keepDigitsForMorphology: useMorphWorker);
        if (string.IsNullOrWhiteSpace(preparedText))
        {
            throw new ArgumentException("После нормализации текст для озвучки оказался пустым.", nameof(request));
        }

        var cacheKey = new TtsCacheKey(preparedText, lang, speaker, sampleRate);
        if (_cache.TryGet(cacheKey, out var cachedWav))
        {
            _logger.Info("TTS", $"Cache hit (lang={lang}, speaker={speaker}, rate={sampleRate}Hz, chars={preparedText.Length}, size={cachedWav.Length / 1024.0:F1}KB)");
            return cachedWav;
        }

        var sw = Stopwatch.StartNew();
        await _processManager.EnsureStartedAsync(cancellationToken).ConfigureAwait(false);

        var body = new
        {
            text = preparedText,
            language = lang,
            speaker,
            sample_rate = sampleRate,
            morph_normalize = useMorphWorker
        };

        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(body);
        using var content = new ByteArrayContent(jsonBytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json")
        {
            CharSet = "utf-8"
        };

        using var response = await _httpClient
            .PostAsync(new Uri(_processManager.BaseUri, "synthesize"), content, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var errText = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            string message;
            try
            {
                using var doc = JsonDocument.Parse(errText);
                message = doc.RootElement.TryGetProperty("error", out var errProp)
                    ? errProp.GetString() ?? errText
                    : errText;
            }
            catch
            {
                message = errText;
            }

            var failMsg = $"Silero синтез вернул {(int)response.StatusCode}: {message}";
            _logger.Error("TTS", $"Model synthesis HTTP error (lang={lang}, speaker={speaker}): {failMsg}");
            throw new InvalidOperationException(failMsg);
        }

        var wavBytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (wavBytes.Length < 44 || wavBytes[0] != 'R' || wavBytes[1] != 'I' || wavBytes[2] != 'F' || wavBytes[3] != 'F')
        {
            _logger.Error("TTS", "Model returned invalid WAV stream.");
            throw new InvalidDataException("Silero воркер вернул некорректный WAV-поток.");
        }

        sw.Stop();
        _cache.Set(cacheKey, wavBytes);
        _logger.Info("TTS", $"Model synthesized WAV (lang={lang}, speaker={speaker}, rate={sampleRate}Hz, chars={preparedText.Length}, elapsed={sw.ElapsedMilliseconds}ms, size={wavBytes.Length / 1024.0:F1}KB)");
        return wavBytes;
    }

    private static string PrepareText(string rawText, string language, bool normalize, bool keepDigitsForMorphology)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return string.Empty;
        }

        if (!normalize)
        {
            return rawText.Trim();
        }

        return language == "ru"
            ? RussianTextNormalizer.Normalize(rawText, convertNumbers: !keepDigitsForMorphology)
            : rawText.Trim();
    }
}
