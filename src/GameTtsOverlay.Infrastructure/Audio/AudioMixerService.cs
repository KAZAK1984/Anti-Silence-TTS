using GameTtsOverlay.Core.Models;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace GameTtsOverlay.Infrastructure.Audio;

/// <summary>
/// Manages low-latency WASAPI audio routing:
/// 1) Captures physical microphone and mixes it with TTS WAV output into VB-CABLE Input.
/// 2) Optionally duplicates TTS WAV output to headphones/speakers (Self-Monitor).
/// </summary>
public sealed class AudioMixerService : IDisposable
{
    private readonly object _sync = new();
    private readonly List<(MixingSampleProvider Mixer, CompletionSampleProvider Provider)> _activeInputs = new();

    private MMDeviceEnumerator? _enumerator;
    private WasapiOut? _cableOut;
    private MixingSampleProvider? _cableMixer;

    private WasapiCapture? _micCapture;
    private BufferedWaveProvider? _micBuffer;
    private VolumeSampleProvider? _micVolume;

    private WasapiOut? _monitorOut;
    private MixingSampleProvider? _monitorMixer;

    private AppSettings _settings = new();
    private bool _disposed;

    public bool HasVirtualCable { get; private set; }
    public string ActiveMicName { get; private set; } = "Не активен";
    public string ActiveCableName { get; private set; } = "Не обнаружен (VB-CABLE)";
    public string ActiveMonitorName { get; private set; } = "Не активен";
    public string? LastError { get; private set; }

    public IReadOnlyList<AudioDeviceInfo> GetCaptureDevices()
    {
        var result = new List<AudioDeviceInfo>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            string? defaultId = null;
            try
            {
                using var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                defaultId = def.ID;
            }
            catch
            {
            }

            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (dev)
                {
                    var name = dev.FriendlyName;
                    var isCable = name.Contains("CABLE", StringComparison.OrdinalIgnoreCase) ||
                                  name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase);
                    result.Add(new AudioDeviceInfo(dev.ID, name, dev.ID == defaultId, isCable));
                }
            }
        }
        catch
        {
        }

        return result;
    }

    /// <summary>
    /// Checks whether VB-Audio Virtual Cable (CABLE Output) is currently configured as the Windows
    /// default Communications/Console recording microphone.
    /// </summary>
    public (bool IsCableDefault, string DefaultMicName) GetWindowsDefaultCaptureStatus()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            MMDevice? def = null;
            try
            {
                def = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            }
            catch
            {
                try
                {
                    def = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
                }
                catch
                {
                }
            }

            if (def is null)
            {
                return (false, string.Empty);
            }

            using (def)
            {
                var name = def.FriendlyName;
                var isCable = name.Contains("CABLE", StringComparison.OrdinalIgnoreCase) ||
                              name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase);
                return (isCable, name);
            }
        }
        catch
        {
            return (false, string.Empty);
        }
    }

    public IReadOnlyList<AudioDeviceInfo> GetRenderDevices()
    {
        var result = new List<AudioDeviceInfo>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            string? defaultId = null;
            try
            {
                using var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                defaultId = def.ID;
            }
            catch
            {
            }

            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (dev)
                {
                    var name = dev.FriendlyName;
                    var isCable = name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase) ||
                                  name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase);
                    result.Add(new AudioDeviceInfo(dev.ID, name, dev.ID == defaultId, isCable));
                }
            }
        }
        catch
        {
        }

        return result;
    }

    public void ApplySettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _settings = settings.Clone();
            TeardownAudioLocked();
            InitializeAudioLocked(_settings);
        }
    }

    public void UpdateVolumes(float micVolume, float ttsCableVolume, float selfMonitorVolume)
    {
        lock (_sync)
        {
            _settings.MicVolume = Math.Clamp(micVolume, 0f, 2f);
            _settings.TtsCableVolume = Math.Clamp(ttsCableVolume, 0f, 2f);
            _settings.SelfMonitorVolume = Math.Clamp(selfMonitorVolume, 0f, 2f);

            if (_micVolume is not null)
            {
                _micVolume.Volume = _settings.MicVolume;
            }
        }
    }

    public async Task PlayWavAsync(byte[] wavBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wavBytes);
        if (wavBytes.Length < 44) return;

        var completionTasks = new List<Task>(2);
        var created = new List<(MixingSampleProvider Mixer, CompletionSampleProvider Provider)>(2);
        int latencyTailMs;

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            latencyTailMs = Math.Clamp(_settings.WasapiLatencyMs, 10, 200);

            if (_cableMixer is not null)
            {
                var input = CreateMixerInput(wavBytes, _cableMixer.WaveFormat, _settings.TtsCableVolume);
                _cableMixer.AddMixerInput(input);
                created.Add((_cableMixer, input));
                _activeInputs.Add((_cableMixer, input));
                completionTasks.Add(input.Completion);
            }

            if (_settings.SelfMonitorEnabled && _monitorMixer is not null)
            {
                var input = CreateMixerInput(wavBytes, _monitorMixer.WaveFormat, _settings.SelfMonitorVolume);
                _monitorMixer.AddMixerInput(input);
                created.Add((_monitorMixer, input));
                _activeInputs.Add((_monitorMixer, input));
                completionTasks.Add(input.Completion);
            }
        }

        if (completionTasks.Count == 0)
        {
            throw new InvalidOperationException(
                "Нет активного аудиовыхода (ни VB-CABLE Input, ни Self-Monitor). Проверьте настройки аудио.");
        }

        using var reg = cancellationToken.Register(() =>
        {
            lock (_sync)
            {
                foreach (var (mixer, provider) in created)
                {
                    try
                    {
                        mixer.RemoveMixerInput(provider);
                    }
                    catch
                    {
                    }

                    provider.Abort();
                    _activeInputs.Remove((mixer, provider));
                }
            }
        });

        try
        {
            var expectedDuration = EstimateWavDuration(wavBytes);
            var timeout = expectedDuration + TimeSpan.FromSeconds(5);
            await Task.WhenAll(completionTasks).WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            // Allow the shared-mode WASAPI render buffer to drain before releasing PTT.
            await Task.Delay(latencyTailMs + 15, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                foreach (var (mixer, provider) in created)
                {
                    try
                    {
                        mixer.RemoveMixerInput(provider);
                    }
                    catch
                    {
                    }

                    _activeInputs.Remove((mixer, provider));
                    provider.Dispose();
                }
            }
        }
    }

    public void StopCurrentPlayback()
    {
        lock (_sync)
        {
            foreach (var (mixer, provider) in _activeInputs.ToList())
            {
                try
                {
                    mixer.RemoveMixerInput(provider);
                }
                catch
                {
                }

                provider.Abort();
            }

            _activeInputs.Clear();
        }
    }

    private static TimeSpan EstimateWavDuration(byte[] wavBytes)
    {
        try
        {
            using var ms = new MemoryStream(wavBytes, writable: false);
            using var reader = new WaveFileReader(ms);
            return reader.TotalTime;
        }
        catch
        {
            return TimeSpan.FromSeconds(10);
        }
    }

    private static CompletionSampleProvider CreateMixerInput(byte[] wavBytes, WaveFormat targetFormat, float volume)
    {
        var ms = new MemoryStream(wavBytes, writable: false);
        var reader = new WaveFileReader(ms);
        var formatted = SampleProviderHelper.EnsureFormat(reader.ToSampleProvider(), targetFormat);
        var vol = new VolumeSampleProvider(formatted) { Volume = Math.Clamp(volume, 0f, 2f) };
        return new CompletionSampleProvider(vol, reader, ms);
    }

    private void InitializeAudioLocked(AppSettings settings)
    {
        LastError = null;
        HasVirtualCable = false;
        ActiveMicName = "Отключён";
        ActiveCableName = "Не обнаружен (установите VB-CABLE)";
        ActiveMonitorName = "Отключён";

        try
        {
            _enumerator ??= new MMDeviceEnumerator();
            var latency = Math.Clamp(settings.WasapiLatencyMs, 10, 200);

            // 1. Setup VB-CABLE Input render endpoint
            using var cableDevice = FindRenderDevice(_enumerator, settings.VirtualCableDeviceId, preferVirtualCable: true);
            if (cableDevice is not null)
            {
                HasVirtualCable = true;
                ActiveCableName = cableDevice.FriendlyName;

                var mixFormat = cableDevice.AudioClient.MixFormat;
                var floatFormat = WaveFormat.CreateIeeeFloatWaveFormat(mixFormat.SampleRate, mixFormat.Channels);
                _cableMixer = new MixingSampleProvider(floatFormat) { ReadFully = true };

                _cableOut = new WasapiOut(cableDevice, AudioClientShareMode.Shared, useEventSync: true, latency: latency);
                _cableOut.Init(_cableMixer);
                _cableOut.Play();
            }

            // 2. Setup Physical Microphone Passthrough into CABLE Input
            if (settings.MicPassthroughEnabled && _cableMixer is not null)
            {
                using var micDevice = FindCaptureDevice(_enumerator, settings.PhysicalMicDeviceId);
                if (micDevice is not null)
                {
                    ActiveMicName = micDevice.FriendlyName;
                    _micCapture = new WasapiCapture(micDevice, useEventSync: true, audioBufferMillisecondsLength: latency);
                    _micBuffer = new BufferedWaveProvider(_micCapture.WaveFormat)
                    {
                        DiscardOnBufferOverflow = true,
                        ReadFully = true,
                        BufferDuration = TimeSpan.FromMilliseconds(Math.Max(200, latency * 6))
                    };

                    _micCapture.DataAvailable += OnMicDataAvailable;
                    var formattedMic = SampleProviderHelper.EnsureFormat(_micBuffer.ToSampleProvider(), _cableMixer.WaveFormat);
                    _micVolume = new VolumeSampleProvider(formattedMic)
                    {
                        Volume = Math.Clamp(settings.MicVolume, 0f, 2f)
                    };

                    _cableMixer.AddMixerInput(_micVolume);
                    _micCapture.StartRecording();
                }
                else
                {
                    ActiveMicName = "Микрофон не найден";
                }
            }

            // 3. Setup Self-Monitor output (headphones/speakers)
            if (settings.SelfMonitorEnabled)
            {
                using var monitorDevice = FindRenderDevice(_enumerator, settings.MonitorDeviceId, preferVirtualCable: false);
                if (monitorDevice is not null)
                {
                    ActiveMonitorName = monitorDevice.FriendlyName;
                    var monFormat = monitorDevice.AudioClient.MixFormat;
                    var floatFormat = WaveFormat.CreateIeeeFloatWaveFormat(monFormat.SampleRate, monFormat.Channels);
                    _monitorMixer = new MixingSampleProvider(floatFormat) { ReadFully = true };

                    _monitorOut = new WasapiOut(monitorDevice, AudioClientShareMode.Shared, useEventSync: true, latency: latency);
                    _monitorOut.Init(_monitorMixer);
                    _monitorOut.Play();
                }
                else
                {
                    ActiveMonitorName = "Устройство вывода не найдено";
                }
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    private void OnMicDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded > 0)
        {
            _micBuffer?.AddSamples(e.Buffer, 0, e.BytesRecorded);
        }
    }

    private static MMDevice? FindRenderDevice(MMDeviceEnumerator enumerator, string? explicitId, bool preferVirtualCable)
    {
        var active = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
        MMDevice? chosen = null;

        try
        {
            if (!string.IsNullOrWhiteSpace(explicitId))
            {
                chosen = active.FirstOrDefault(d => d.ID == explicitId);
            }

            if (chosen is null && preferVirtualCable)
            {
                chosen = active.FirstOrDefault(d =>
                    d.FriendlyName.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase));
            }
            else if (chosen is null)
            {
                try
                {
                    var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    if (!def.FriendlyName.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase))
                    {
                        chosen = def;
                    }
                    else
                    {
                        def.Dispose();
                    }
                }
                catch
                {
                }

                chosen ??= active.FirstOrDefault(d =>
                    !d.FriendlyName.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase));
            }

            return chosen;
        }
        finally
        {
            foreach (var dev in active)
            {
                if (!ReferenceEquals(dev, chosen))
                {
                    dev.Dispose();
                }
            }
        }
    }

    private static MMDevice? FindCaptureDevice(MMDeviceEnumerator enumerator, string? explicitId)
    {
        var active = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
        MMDevice? chosen = null;

        try
        {
            if (!string.IsNullOrWhiteSpace(explicitId))
            {
                chosen = active.FirstOrDefault(d => d.ID == explicitId);
            }

            if (chosen is null)
            {
                try
                {
                    var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                    if (!def.FriendlyName.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase))
                    {
                        chosen = def;
                    }
                    else
                    {
                        def.Dispose();
                    }
                }
                catch
                {
                }

                chosen ??= active.FirstOrDefault(d =>
                    !d.FriendlyName.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase));
            }

            return chosen;
        }
        finally
        {
            foreach (var dev in active)
            {
                if (!ReferenceEquals(dev, chosen))
                {
                    dev.Dispose();
                }
            }
        }
    }

    private void TeardownAudioLocked()
    {
        foreach (var (mixer, provider) in _activeInputs.ToList())
        {
            try { mixer.RemoveMixerInput(provider); } catch { }
            provider.Dispose();
        }
        _activeInputs.Clear();

        if (_micCapture is not null)
        {
            _micCapture.DataAvailable -= OnMicDataAvailable;
            try { _micCapture.StopRecording(); } catch { }
            _micCapture.Dispose();
            _micCapture = null;
        }

        _micBuffer = null;
        _micVolume = null;

        if (_cableOut is not null)
        {
            try { _cableOut.Stop(); } catch { }
            _cableOut.Dispose();
            _cableOut = null;
        }
        _cableMixer = null;

        if (_monitorOut is not null)
        {
            try { _monitorOut.Stop(); } catch { }
            _monitorOut.Dispose();
            _monitorOut = null;
        }
        _monitorMixer = null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            TeardownAudioLocked();
            _enumerator?.Dispose();
            _enumerator = null;
        }
    }
}
