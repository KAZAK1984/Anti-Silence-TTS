namespace GameTtsOverlay.Infrastructure.Audio;

public sealed record AudioDeviceInfo(
    string Id,
    string FriendlyName,
    bool IsDefault,
    bool IsVirtualCable);
