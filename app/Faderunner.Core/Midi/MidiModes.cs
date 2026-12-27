using Faderunner.Core.Mixing;

namespace Faderunner.Core.Midi;

/// <summary>What there is to show about MIDI.</summary>
/// <param name="ProgramHeard">A program has written to the Mackie Control since the board came.</param>
/// <param name="Tracks">What it calls the strips on faders 1 to 4; empty for one it does not use.</param>
/// <param name="Received">Bytes that came from a program since the board came, of any kind.</param>
/// <param name="LastSent">What each control's lever sent last, or null.</param>
public sealed record MidiSnapshot(bool ProgramHeard, IReadOnlyList<string> Tracks, long Received, IReadOnlyList<int?> LastSent)
{
    public static readonly MidiSnapshot None = new(false, ["", "", "", ""], 0, [null, null, null, null, null]);
}

/// <summary>
/// The two MIDI modes, joined to the engine: DAW, a Mackie Control for a music program, and
/// Controls, five controllers for one that learns them. The Mackie Control keeps up with what
/// the program writes in every mode, so that switching to it shows the tracks at once.
/// Used on the engine's thread.
/// </summary>
public sealed class MidiModes
{
    private long received;

    public MidiModes(MixerEngine engine)
    {
        Daw = new MackieSurface(engine.SendMidi);
        Controls = new ControlSurface(engine.SendMidi);
        engine.AddMode(Daw.Mode);
        engine.AddMode(Controls.Mode);
        engine.MidiReceived += (bytes, now) =>
        {
            received += bytes.Length;
            Daw.Receive(bytes, now);
        };
        engine.DeviceForgotten += () =>
        {
            received = 0;
            Daw.Forget();
        };
    }

    public MackieSurface Daw { get; }

    public ControlSurface Controls { get; }

    public void Configure(MidiSettings settings) => Controls.Configure(settings);

    public void Tick(DateTimeOffset now) => Daw.Tick(now);

    public MidiSnapshot Snapshot() => new(Daw.Heard, Daw.Names, received, Controls.LastSent);
}
