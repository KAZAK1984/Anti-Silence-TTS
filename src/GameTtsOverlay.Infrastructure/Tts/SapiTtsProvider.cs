using System.Diagnostics;
using System.Speech.Synthesis;
using GameTtsOverlay.Core.Abstractions;
using GameTtsOverlay.Core.Caching;
using GameTtsOverlay.Core.Logging;
using GameTtsOverlay.Core.Models;
using GameTtsOverlay.Core.Normalization;

namespace GameTtsOverlay.Infrastructure.Tts;

public sealed record SapiVoiceInfo(string Name, string Culture, string Gender);

/// <summary>
/// Full Windows SAPI offline TTS provider backed by System.Speech.
/// Requires zero Python, zero GPU VRAM, and starts instantaneously.
/// </summary>
public sealed class SapiTtsProvider : ITtsProvider
{
    private readonly TtsLruCache? _cache;
    private readonly IAppLogger _logger;

    public SapiTtsProvider(TtsLruCache? cache = null, IAppLogger? logger = null)
    {
        _cache = cache;
        _logger = logger ?? NullAppLogger.Instance;
    }

    public TtsProviderKind Kind => TtsProviderKind.WindowsSapi;
    public string DisplayName => "Windows SAPI (System.Speech)";
    public bool IsImplemented => true;

    public static IReadOnlyList<SapiVoiceInfo> GetInstalledVoices(string? languageFilter = null)
    {
        var result = new List<SapiVoiceInfo>();
        try
        {
            using var synth = new SpeechSynthesizer();
            foreach (var voice in synth.GetInstalledVoices())
            {
                if (!voice.Enabled) continue;
                var info = voice.VoiceInfo;
                result.Add(new SapiVoiceInfo(
                    info.Name,
                    info.Culture?.Name ?? string.Empty,
                    info.Gender.ToString()));
            }
        }
        catch
        {
            return result;
        }

        if (!string.IsNullOrWhiteSpace(languageFilter))
        {
            var lang = languageFilter.Trim().ToLowerInvariant();
            var matched = result
                .Where(v => v.Culture.StartsWith(lang, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matched.Count > 0)
            {
                return matched;
            }
        }

        return result;
    }

    public async Task<byte[]> SynthesizeWavAsync(TtsRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var lang = string.IsNullOrWhiteSpace(request.Language) ? "ru" : request.Language.Trim().ToLowerInvariant();
        var preparedText = PrepareText(request.Text, lang, request.Normalize);
        if (string.IsNullOrWhiteSpace(preparedText))
        {
            throw new ArgumentException("После нормализации текст для озвучки оказался пустым.", nameof(request));
        }

        var sampleRate = request.SampleRate is 24000 or 48000 ? request.SampleRate : 48000;
        var speaker = string.IsNullOrWhiteSpace(request.Speaker) ? "default" : request.Speaker.Trim();

        var cacheKey = new TtsCacheKey($"sapi:{preparedText}", lang, speaker, sampleRate);
        if (_cache is not null && _cache.TryGet(cacheKey, out var cachedWav))
        {
            _logger.Info("TTS", $"SAPI cache hit (lang={lang}, voice={speaker}, chars={preparedText.Length}, size={cachedWav.Length / 1024.0:F1}KB)");
            return cachedWav;
        }

        var sw = Stopwatch.StartNew();
        var (wavBytes, resolvedVoice) = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var synth = new SpeechSynthesizer();
            var chosenVoice = SelectBestVoice(synth, speaker, lang);

            using var ms = new MemoryStream();
            synth.SetOutputToWaveStream(ms);
            synth.Rate = 0;
            synth.Volume = 100;

            using var reg = cancellationToken.Register(() =>
            {
                try { synth.SpeakAsyncCancelAll(); } catch { }
            });

            synth.Speak(preparedText);
            synth.SetOutputToNull();

            return (ms.ToArray(), chosenVoice);
        }, cancellationToken).ConfigureAwait(false);

        if (wavBytes.Length < 44 || wavBytes[0] != 'R' || wavBytes[1] != 'I' || wavBytes[2] != 'F' || wavBytes[3] != 'F')
        {
            throw new InvalidDataException("Windows SAPI вернул пустой или некорректный WAV-поток.");
        }

        sw.Stop();
        _cache?.Set(cacheKey, wavBytes);
        _logger.Info("TTS", $"SAPI synthesized WAV (lang={lang}, voice={resolvedVoice}, rate={sampleRate}Hz, chars={preparedText.Length}, elapsed={sw.ElapsedMilliseconds}ms, size={wavBytes.Length / 1024.0:F1}KB)");
        return wavBytes;
    }

    private static string SelectBestVoice(SpeechSynthesizer synth, string requestedSpeaker, string language)
    {
        var enabled = synth.GetInstalledVoices().Where(v => v.Enabled).ToList();
        if (enabled.Count == 0)
        {
            throw new InvalidOperationException("В Windows не установлено ни одного активного голоса SAPI.");
        }

        InstalledVoice? match = null;
        if (!string.IsNullOrWhiteSpace(requestedSpeaker) &&
            !string.Equals(requestedSpeaker, "default", StringComparison.OrdinalIgnoreCase))
        {
            match = enabled.FirstOrDefault(v =>
                        string.Equals(v.VoiceInfo.Name, requestedSpeaker, StringComparison.OrdinalIgnoreCase))
                    ?? enabled.FirstOrDefault(v =>
                        v.VoiceInfo.Name.Contains(requestedSpeaker, StringComparison.OrdinalIgnoreCase));
        }

        match ??= enabled.FirstOrDefault(v =>
            v.VoiceInfo.Culture.Name.StartsWith(language, StringComparison.OrdinalIgnoreCase));

        match ??= enabled[0];

        synth.SelectVoice(match.VoiceInfo.Name);
        return match.VoiceInfo.Name;
    }

    private static string PrepareText(string rawText, string language, bool normalize)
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
            ? RussianTextNormalizer.Normalize(rawText, convertNumbers: true)
            : rawText.Trim();
    }
}
