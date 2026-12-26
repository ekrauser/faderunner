using Faderunner.Core.Protocol;

namespace Faderunner.Core.Mixing;

/// <summary>Something changed in Windows audio. Volumes are 0.0 to 1.0, as Windows reports them.</summary>
public abstract record AudioEvent;

/// <summary>The default output device's volume, mute or identity.</summary>
public sealed record MasterChanged(double Volume, bool Muted, string Name) : AudioEvent;

/// <summary>The default recording device's level, mute or identity.</summary>
public sealed record MicChanged(double Volume, bool Muted, string Name) : AudioEvent;

/// <summary>There is no recording device any more.</summary>
public sealed record MicGone : AudioEvent;

/// <summary>A program appeared, or its volume, mute or playing state changed.</summary>
/// <param name="Key">Stable identity for the program: its executable name.</param>
/// <param name="Active">True while at least one of its sessions is playing.</param>
public sealed record AppChanged(string Key, string Name, double Volume, bool Muted, bool Active) : AudioEvent;

/// <summary>A program's last audio session ended.</summary>
public sealed record AppRemoved(string Key) : AudioEvent;

/// <summary>The default output device changed: every program is gone until reported again.</summary>
public sealed record AudioReset : AudioEvent;

/// <summary>The loudest sample since the last reading, 0.0 to 1.0, for the left and right channels.</summary>
public readonly record struct StereoPeak(double Left, double Right);

/// <summary>
/// One reading of every peak meter, as heard: after the volume that the fader sets.
/// Programs are keyed like <see cref="AppChanged.Key"/>; one that is not listed is silent.
/// </summary>
public sealed record MeterReading(StereoPeak Master, StereoPeak Mic, IReadOnlyDictionary<string, StereoPeak> Apps)
{
    public static readonly MeterReading Silent =
        new(default, default, new Dictionary<string, StereoPeak>());
}

/// <summary>What the engine can change in Windows.</summary>
public interface IAudioControl
{
    void SetMasterVolume(double volume);

    void SetMasterMute(bool muted);

    void SetMicVolume(double volume);

    void SetMicMute(bool muted);

    void SetAppVolume(string key, double volume);

    void SetAppMute(string key, bool muted);
}

/// <summary>The way out to the device.</summary>
public interface IDeviceLink
{
    void Send(Message message);

    /// <summary>Drop the connection so that it is opened again from scratch.</summary>
    void Reset();
}

/// <summary>What one channel currently shows, for the tray and for tests.</summary>
public readonly record struct ChannelSnapshot(
    bool Assigned, string Name, int Level, bool Muted, bool Touched, string? Key, SlotKind Kind = SlotKind.Program);
