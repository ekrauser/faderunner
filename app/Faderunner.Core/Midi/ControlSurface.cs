using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Midi;

/// <summary>One lever and its button in the Controls mode.</summary>
/// <param name="Lever">The controller number its lever sends, 0 to 119.</param>
/// <param name="Button">The one its button sends.</param>
public sealed record MidiControl(string Name, int Lever, int Button)
{
    /// <summary>The last controller number a program may be sent: 120 to 127 are channel mode messages.</summary>
    public const int MaxNumber = 119;
}

/// <summary>What the Controls mode sends: a MIDI channel, 1 to 16, and five controls, the last on the master fader.</summary>
public sealed record MidiSettings
{
    public const int DefaultChannel = 16;

    /// <summary>
    /// Channel 16, controllers 20 to 24 and 25 to 29. The Mackie Control's tables have nothing on
    /// that channel, so a program that listens to both hears two different things.
    /// </summary>
    public static readonly IReadOnlyList<MidiControl> DefaultControls =
        Enumerable.Range(1, ProtocolConstants.Channels).Select(n => new MidiControl("Control " + n, 19 + n, 24 + n)).ToArray();

    public int Channel { get; init; } = DefaultChannel;

    public IReadOnlyList<MidiControl> Controls { get; init; } = DefaultControls;

    public MidiSettings With(int index, MidiControl control) =>
        this with { Controls = Controls.Select((old, i) => i == index ? control : old).ToArray() };

    public bool Equals(MidiSettings? other) =>
        other is not null && Channel == other.Channel && Controls.SequenceEqual(other.Controls);

    public override int GetHashCode() => HashCode.Combine(Channel, Controls[0]);
}

/// <summary>
/// Five plain MIDI controllers, for a program that learns them: an amp simulator. Nothing
/// comes back from such a program, so what each has sent last is what it shows.
/// </summary>
public sealed class ControlSurface
{
    private readonly Action<byte[]> send;
    private readonly Control[] controls;
    private MidiSettings settings = new();

    /// <param name="send">Takes whole messages for the program.</param>
    public ControlSurface(Action<byte[]> send)
    {
        this.send = send;
        controls = Enumerable.Range(0, ProtocolConstants.Channels).Select(i => new Control(this, i)).ToArray();
        IFaderSource[] faders = [controls[^1], .. controls[..^1]];
        Mode = new DedicatedMode("controls", "Controls", faders)
        {
            NeedsBoard = true,
            Pressed = (_, isLong) => isLong ? PressResult.Taken : PressResult.NotTaken, // held, a button does nothing
        };
    }

    /// <summary>The mode in which controls 1 to 4 are on faders 1 to 4, and 5 is on the master fader.</summary>
    public DedicatedMode Mode { get; }

    /// <summary>What each control's lever sent last, 0 to 127; null while it has sent nothing.</summary>
    public IReadOnlyList<int?> LastSent => controls.Select(c => c.Sent).ToArray();

    public void Configure(MidiSettings wanted)
    {
        if (wanted == settings)
        {
            return;
        }
        settings = wanted;
        foreach (Control control in controls)
        {
            control.Tell();
        }
    }

    /// <summary>
    /// The controller value for a lever: 128 of them over its travel. The one it has stays
    /// until the lever is more than a whole step from its middle, half a step past its edge, so
    /// that a lever held on an edge does not send two values in turn. The two ends are always reached.
    /// </summary>
    public static int ToValue(double volume, int? had)
    {
        double exact = Math.Clamp(volume, 0.0, 1.0) * 127.0;
        bool atEnd = exact is <= 0.0 or >= 127.0;
        return had is int value && !atEnd && Math.Abs(exact - value) <= 1.0
            ? value
            : (int)Math.Round(exact, MidpointRounding.AwayFromZero);
    }

    private void SendControl(int number, int value) =>
        send([(byte)(0xB0 + settings.Channel - 1), (byte)number, (byte)value]);

    private sealed class Control(ControlSurface surface, int index) : IFaderSource
    {
        private double volume;
        private bool on;

        private MidiControl Its => surface.settings.Controls[index];

        public int? Sent { get; private set; }

        public string Id => "control:" + (index + 1);

        public SlotKind Kind => SlotKind.Controller;

        public string Title => "Control " + (index + 1);

        /// <summary>Muted is what the board calls a button that is on.</summary>
        public SourceState? State => new(string.IsNullOrWhiteSpace(Its.Name) ? Title : Its.Name, volume, on);

        public event Action? Changed;

        public void Tell() => Changed?.Invoke();

        public void SetVolume(double wanted)
        {
            volume = wanted;
            int value = ToValue(wanted, Sent);
            if (value != Sent)
            {
                Sent = value;
                surface.SendControl(Its.Lever, value);
            }
        }

        public void SetMuted(bool muted)
        {
            on = muted;
            surface.SendControl(Its.Button, on ? 0x7F : 0x00);
            Changed?.Invoke();
        }
    }
}
