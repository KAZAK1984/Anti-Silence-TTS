using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace GameTtsOverlay.Infrastructure.Audio;

internal static class SampleProviderHelper
{
    public static ISampleProvider EnsureFormat(ISampleProvider source, WaveFormat targetFormat)
    {
        var current = source;

        if (current.WaveFormat.Channels != targetFormat.Channels)
        {
            if (current.WaveFormat.Channels == 1 && targetFormat.Channels == 2)
            {
                current = new MonoToStereoSampleProvider(current);
            }
            else if (current.WaveFormat.Channels == 2 && targetFormat.Channels == 1)
            {
                current = new StereoToMonoSampleProvider(current);
            }
            else
            {
                var mux = new MultiplexingSampleProvider([current], targetFormat.Channels);
                for (var ch = 0; ch < targetFormat.Channels; ch++)
                {
                    mux.ConnectInputToOutput(ch % current.WaveFormat.Channels, ch);
                }
                current = mux;
            }
        }

        if (current.WaveFormat.SampleRate != targetFormat.SampleRate)
        {
            current = new WdlResamplingSampleProvider(current, targetFormat.SampleRate);
        }

        return current;
    }
}
