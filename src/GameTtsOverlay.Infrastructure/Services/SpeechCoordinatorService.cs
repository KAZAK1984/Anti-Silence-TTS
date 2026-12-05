using System.Threading.Channels;
using GameTtsOverlay.Core.Abstractions;
using GameTtsOverlay.Core.Models;
using GameTtsOverlay.Infrastructure.Audio;
using GameTtsOverlay.Infrastructure.Input;

namespace GameTtsOverlay.Infrastructure.Services;

/// <summary>
/// Coordinates the async speech pipeline: FIFO queue -> ITtsProvider -> PttController -> AudioMixerService.
/// </summary>
public sealed class SpeechCoordinatorService : IAsyncDisposable
{
    private readonly Channel<SpeechJob> _queue = Channel.CreateUnbounded<SpeechJob>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly IReadOnlyDictionary<TtsProviderKind, ITtsProvider> _providers;
    private readonly AudioMixerService _audioMixer;
    private readonly PttController _pttController;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly object _currentJobLock = new();
    private readonly Task _workerTask;

    private AppSettings _settings;
    private CancellationTokenSource? _currentJobCts;
    private bool _disposed;

    public SpeechCoordinatorService(
        IEnumerable<ITtsProvider> providers,
        AudioMixerService audioMixer,
        PttController pttController,
        AppSettings initialSettings)
    {
        _providers = providers.ToDictionary(p => p.Kind);
        _audioMixer = audioMixer;
        _pttController = pttController;
        _settings = initialSettings.Clone();
        _workerTask = Task.Run(ProcessQueueAsync);
    }

    public event Action<string>? SpeechError;
    public event Action<bool>? SpeakingStateChanged;

    public bool IsSpeaking { get; private set; }

    public void UpdateSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings.Clone();
    }

    public void EnqueueSpeak(string text)
    {
        if (_disposed || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var snapshot = _settings;
        var req = new TtsRequest(
            text.Trim(),
            snapshot.Language,
            snapshot.Speaker,
            snapshot.SampleRate,
            snapshot.NormalizeText);

        _queue.Writer.TryWrite(new SpeechJob(snapshot.Provider, req));
    }

    public void StopAll()
    {
        // Drain pending items from the queue.
        while (_queue.Reader.TryRead(out _))
        {
        }

        lock (_currentJobLock)
        {
            try
            {
                _currentJobCts?.Cancel();
            }
            catch
            {
            }
        }

        _audioMixer.StopCurrentPlayback();
        _pttController.ForceRelease();
    }

    private async Task ProcessQueueAsync()
    {
        try
        {
            await foreach (var job in _queue.Reader.ReadAllAsync(_shutdownCts.Token).ConfigureAwait(false))
            {
                using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token);
                lock (_currentJobLock)
                {
                    _currentJobCts = jobCts;
                }

                try
                {
                    IsSpeaking = true;
                    SpeakingStateChanged?.Invoke(true);

                    if (!_providers.TryGetValue(job.ProviderKind, out var provider))
                    {
                        throw new InvalidOperationException($"Провайдер {job.ProviderKind} не зарегистрирован.");
                    }

                    var wavBytes = await provider.SynthesizeWavAsync(job.Request, jobCts.Token).ConfigureAwait(false);
                    await _pttController.ExecuteWithPttAsync(
                        ct => _audioMixer.PlayWavAsync(wavBytes, ct),
                        jobCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected on emergency stop or shutdown.
                }
                catch (Exception ex)
                {
                    SpeechError?.Invoke(ex.Message);
                }
                finally
                {
                    IsSpeaking = false;
                    SpeakingStateChanged?.Invoke(false);
                    lock (_currentJobLock)
                    {
                        if (ReferenceEquals(_currentJobCts, jobCts))
                        {
                            _currentJobCts = null;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        _queue.Writer.TryComplete();
        StopAll();
        await _shutdownCts.CancelAsync().ConfigureAwait(false);

        try
        {
            await _workerTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
        catch
        {
        }

        _shutdownCts.Dispose();
    }

    private sealed record SpeechJob(TtsProviderKind ProviderKind, TtsRequest Request);
}
