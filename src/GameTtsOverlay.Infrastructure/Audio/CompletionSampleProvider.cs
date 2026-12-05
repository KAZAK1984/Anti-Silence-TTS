using NAudio.Wave;

namespace GameTtsOverlay.Infrastructure.Audio;

/// <summary>
/// Wraps a finite ISampleProvider (such as a WAV stream) and signals a TaskCompletionSource
/// when playback reaches EOF or is aborted.
/// </summary>
internal sealed class CompletionSampleProvider : ISampleProvider, IDisposable
{
    private readonly ISampleProvider _inner;
    private readonly IDisposable[] _ownedResources;
    private readonly TaskCompletionSource _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _aborted;
    private int _disposed;

    public CompletionSampleProvider(ISampleProvider inner, params IDisposable[] ownedResources)
    {
        _inner = inner;
        _ownedResources = ownedResources;
    }

    public WaveFormat WaveFormat => _inner.WaveFormat;
    public Task Completion => _tcs.Task;

    public int Read(float[] buffer, int offset, int count)
    {
        if (Volatile.Read(ref _aborted) == 1)
        {
            DisposeResourcesOnce();
            _tcs.TrySetCanceled();
            return 0;
        }

        int read;
        try
        {
            read = _inner.Read(buffer, offset, count);
        }
        catch (Exception ex)
        {
            DisposeResourcesOnce();
            _tcs.TrySetException(ex);
            return 0;
        }

        if (read < count)
        {
            DisposeResourcesOnce();
            _tcs.TrySetResult();
        }

        return read;
    }

    public void Abort()
    {
        if (Interlocked.Exchange(ref _aborted, 1) == 0)
        {
            _tcs.TrySetCanceled();
        }
    }

    public void Dispose()
    {
        Abort();
        DisposeResourcesOnce();
    }

    private void DisposeResourcesOnce()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var resource in _ownedResources)
        {
            try
            {
                resource.Dispose();
            }
            catch
            {
            }
        }
    }
}
