using Faderunner.Core.Protocol;

namespace Faderunner.Core.Mixing;

/// <summary>The rules the engine runs by. All of it can change while it runs.</summary>
public sealed record MixerSettings
{
    /// <summary>Program to fader, 1 to 4.</summary>
    public IReadOnlyDictionary<string, int> Pins { get; init; } = new Dictionary<string, int>();

    public IReadOnlyCollection<string> Ignored { get; init; } = [];

    /// <summary>Fader, 1 to 4, to a source's id. A fader that is not listed takes programs.</summary>
    public IReadOnlyDictionary<int, string> Faders { get; init; } = new Dictionary<int, string>();

    /// <summary>A source's id to the name its display shows instead of its own.</summary>
    public IReadOnlyDictionary<string, string> Names { get; init; } = new Dictionary<string, string>();

    public LedLook Led { get; init; } = LedLook.Default;

    /// <summary>Send the level meters to the device.</summary>
    public bool Meters { get; init; } = true;

    /// <summary>Send what a program is playing to the device, as its display's second line.</summary>
    public bool NowPlaying { get; init; } = true;
}

/// <summary>One fader as a window shows it.</summary>
/// <param name="SourceId">What it holds, by id; null for nothing.</param>
/// <param name="Kind">What it holds, by kind. For a light, <paramref name="Muted"/> is off; for a controller, its button is on.</param>
public sealed record FaderView(
    int Channel, bool Assigned, string Name, int Level, bool Muted, bool Touched, string? SourceId,
    LedMode Led, int LedBrightness, int MeterLeft, int MeterRight, SlotKind Kind = SlotKind.Program)
{
    /// <summary>The display's second line: what the program is playing, a track's value, or empty.</summary>
    public string Text { get; init; } = string.Empty;
}

/// <summary>One program that has an audio session.</summary>
/// <param name="Fader">The fader it is on, 1 to 4, or 0.</param>
/// <param name="MayUse">Which of faders 1 to 4 it may be put on by hand; the first is fader 1.</param>
public sealed record ProgramView(string Key, string Name, bool Playing, int Fader, IReadOnlyList<bool> MayUse);

/// <summary>A mode there is.</summary>
/// <param name="Problem">Why it does not work now, in a sentence; null if it can be switched to.</param>
public sealed record ModeView(string Id, string Name, string? Problem = null);

/// <summary>Everything a window needs, taken at one moment on the engine's thread and safe to read on any.</summary>
public sealed record MixerSnapshot(
    bool Connected,
    string? Firmware,
    string? DeviceProblem,
    string Mode,
    IReadOnlyList<ModeView> Modes,
    bool MasterIsMic,
    string? OutputName,
    string? MicName,
    IReadOnlyList<FaderView> Faders,
    IReadOnlyList<ProgramView> Programs);
