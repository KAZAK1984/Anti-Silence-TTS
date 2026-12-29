using System.Windows;
using GameTtsOverlay.Core.Localization;
using GameTtsOverlay.Core.Models;
using GameTtsOverlay.Infrastructure.Tts;

namespace GameTtsOverlay.App;

/// <summary>
/// Synchronizes LocalizationService entries into WPF Application.Current.Resources ("Loc.*")
/// so DynamicResource bindings update live when switching UI language.
/// </summary>
public static class UiLocalizationHelper
{
    public static void ApplyToResources(ResourceDictionary resources)
    {
        foreach (var (key, value) in LocalizationService.Instance.GetAllStrings())
        {
            resources[$"Loc.{key}"] = value;
        }
    }

    public static string L(string key) => LocalizationService.Instance.Get(key);

    public static string LF(string key, params object?[] args) => LocalizationService.Instance.Format(key, args);

    public static string FormatEngineStatus(TtsProviderKind provider, SileroWorkerStatus status)
    {
        if (provider == TtsProviderKind.WindowsSapi)
        {
            return L("Worker.Status.SapiReady");
        }

        if (provider == TtsProviderKind.PiperOnnx)
        {
            return status.State switch
            {
                SileroWorkerState.Ready => L("Worker.Status.PiperReady"),
                SileroWorkerState.Starting => L("Worker.Status.Starting"),
                SileroWorkerState.Restarting => L("Worker.Status.Restarting"),
                SileroWorkerState.Faulted => LF("Worker.Status.Faulted", status.Message),
                _ => L("Worker.Status.Stopped")
            };
        }

        return FormatWorkerStatus(status);
    }

    public static string FormatWorkerStatus(SileroWorkerStatus status)
    {
        var deviceLabel = string.IsNullOrWhiteSpace(status.Device) || status.Device == "unknown"
            ? "CPU"
            : status.Device.ToUpperInvariant();

        return status.State switch
        {
            SileroWorkerState.Ready when !string.IsNullOrWhiteSpace(status.GpuName)
                => LF("Worker.Status.ReadyGpu", deviceLabel, status.GpuName),
            SileroWorkerState.Ready
                => LF("Worker.Status.ReadyCpu", deviceLabel),
            SileroWorkerState.Starting
                => L("Worker.Status.Starting"),
            SileroWorkerState.Restarting
                => L("Worker.Status.Restarting"),
            SileroWorkerState.Faulted
                => LF("Worker.Status.Faulted", status.Message),
            _ => L("Worker.Status.Stopped")
        };
    }
}
