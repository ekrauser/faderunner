using Faderunner.Core.Protocol;

namespace Faderunner.Core.Mixing;

/// <summary>The sources behind Windows audio. The engine feeds them from its audio events and meter readings.</summary>
internal abstract class WindowsSource(string id, string title, SlotKind kind) : IFaderSource
{
    public string Id { get; } = id;

    public string Title { get; } = title;

    public SlotKind Kind { get; } = kind;

    public SourceState? State { get; private set; }

    public StereoPeak Peak { get; set; }

    public event Action? Changed;

    public void Report(SourceState? state)
    {
        State = state;
        Changed?.Invoke();
    }

    public void SetVolume(double volume)
    {
        // Taken as done. Windows says so itself a moment later, or says where it ended up.
        if (State is SourceState state)
        {
            State = state with { Volume = volume };
        }
        WriteVolume(volume);
    }

    /// <summary>Windows is told; the state follows when Windows reports the change.</summary>
    public abstract void SetMuted(bool muted);

    protected abstract void WriteVolume(double volume);
}

internal sealed class OutputSource(IAudioControl audio) : WindowsSource(SourceIds.Output, "Master", SlotKind.Output)
{
    public override void SetMuted(bool muted) => audio.SetMasterMute(muted);

    protected override void WriteVolume(double volume) => audio.SetMasterVolume(volume);
}

internal sealed class MicSource(IAudioControl audio) : WindowsSource(SourceIds.Microphone, "Microphone", SlotKind.Microphone)
{
    public override void SetMuted(bool muted) => audio.SetMicMute(muted);

    protected override void WriteVolume(double volume) => audio.SetMicVolume(volume);
}

internal sealed class ProgramSource(IAudioControl audio, string key) : WindowsSource(key, key, SlotKind.Program)
{
    /// <summary>One of its sessions is playing.</summary>
    public bool Active { get; set; }

    public override void SetMuted(bool muted) => audio.SetAppMute(Id, muted);

    protected override void WriteVolume(double volume) => audio.SetAppVolume(Id, volume);
}

/// <summary>What a fader can be given in the settings, besides the id of an added source.</summary>
public static class SourceIds
{
    /// <summary>Programs, by the allocator's rules. What every program fader has unless it is told otherwise.</summary>
    public const string Programs = "programs";

    public const string Output = "output";

    public const string Microphone = "microphone";

    /// <summary>Nothing: the fader stays empty.</summary>
    public const string Nothing = "nothing";

    /// <summary>How the id of every light starts: lights are named by their Home Assistant entity ID.</summary>
    public const string LightPrefix = "light.";

    /// <summary>
    /// True for the id of a light, whether or not Home Assistant offers it now. A fader given
    /// such an id is that light's and nothing else's: without the light it is empty.
    /// </summary>
    public static bool IsLight(string id) => id.StartsWith(LightPrefix, StringComparison.OrdinalIgnoreCase);
}
