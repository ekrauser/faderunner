using System.Text;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Midi;

/// <summary>
/// The app's end of a Mackie Control: a music program writes names, levels, mutes and meters
/// for eight channel strips and a master, and this keeps them. The first four strips and the
/// master are sources for the board's faders.
///
/// The byte tables are Apple's, "Logic 7 Dedicated Control Surface Support" (2004),
/// Appendix B and C. Numbers here are theirs.
/// Not thread-safe: everything on the engine's thread, as for any source.
/// </summary>
public sealed class MackieSurface
{
    /// <summary>The strips a program writes for.</summary>
    public const int Strips = 8;

    /// <summary>The strips that are on faders, and how far the master's button steps.</summary>
    public const int Shown = ProtocolConstants.Channels - 1;

    /// <summary>Characters to a strip in each row of the surface's display, which has 56.</summary>
    private const int Cell = 7;
    private const int Row = Strips * Cell;

    private const byte MuteNote = 0x10;
    private const byte ChannelLeft = 0x30;
    private const byte ChannelRight = 0x31;
    private const byte TouchNote = 0x68;

    /// <summary>The least time between two levels that are passed on for a fader: 50 a second. A guess: nothing has been measured with a program.</summary>
    public static readonly TimeSpan LevelInterval = TimeSpan.FromMilliseconds(20);

    /// <summary>A full meter falls to nothing in this long, by the manual ("1.8 seconds to fall from 100% to 0%").</summary>
    public static readonly TimeSpan MeterFall = TimeSpan.FromSeconds(1.8);

    /// <summary>How long after a hand's last word an older level may still come in from the program. A guess, not measured.</summary>
    public static readonly TimeSpan StripSettle = TimeSpan.FromMilliseconds(250);

    private readonly MidiReader reader = new();
    private readonly Action<byte[]> send;
    private readonly char[] display = new char[2 * Row];
    private readonly Strip[] strips = new Strip[Strips + 1];
    private DateTimeOffset clock = DateTimeOffset.MinValue;

    /// <param name="send">Takes whole messages for the program, <see cref="ProtocolConstants.MaxMidiBytes"/> bytes at most.</param>
    public MackieSurface(Action<byte[]> send)
    {
        this.send = send;
        Array.Fill(display, ' ');
        for (int i = 0; i < strips.Length; i++)
        {
            strips[i] = new Strip(this, i);
        }
        IFaderSource[] faders = [strips[Strips], .. strips.Take(Shown)];
        Mode = new DedicatedMode("daw", "DAW", faders) { NeedsBoard = true, Pressed = OnPressed };
    }

    /// <summary>The mode in which a program's strips 1 to 4 and its master are on the faders.</summary>
    public DedicatedMode Mode { get; }

    /// <summary>A program has written to the surface since the board came.</summary>
    public bool Heard { get; private set; }

    /// <summary>What it called the strips that are on faders. A strip with no name is not in use.</summary>
    public IReadOnlyList<string> Names => strips.Take(Shown).Select(s => s.Name).ToArray();

    /// <summary>Nothing is known any more: the board, and the program's port with it, went.</summary>
    public void Forget()
    {
        reader.Reset();
        Heard = false;
        Blank();
    }

    /// <summary>What a program sent, cut anywhere.</summary>
    public void Receive(IReadOnlyList<byte> bytes, DateTimeOffset now)
    {
        clock = now;
        foreach (byte[] message in reader.Read(bytes))
        {
            On(message);
        }
        // Once for all that came together: a change of bank is one change to a fader.
        foreach (Strip strip in strips)
        {
            strip.Tell();
        }
    }

    /// <summary>Call often: passes on the last of a run of levels, and lets the meters fall.</summary>
    public void Tick(DateTimeOffset now)
    {
        clock = now;
        foreach (Strip strip in strips)
        {
            strip.Tell();
        }
    }

    private void On(byte[] m)
    {
        switch (m[0])
        {
            case 0xF0:
                OnSysEx(m);
                break;
            case >= 0xE0 and <= 0xE0 + Strips:
                Heard = true;
                strips[m[0] - 0xE0].Volume = ToVolume(m[1], m[2]);
                break;
            case 0x90 when m[1] is >= MuteNote and < MuteNote + Strips:
                Heard = true;
                strips[m[1] - MuteNote].Muted = m[2] != 0; // 7F on, 01 flashing
                break;
            case 0xD0 when m[1] >> 4 < Strips:
                Heard = true;
                strips[m[1] >> 4].Meter(m[1] & 0x0F, clock);
                break;
            case 0x90 or 0xB0:
                Heard = true; // the lights, knobs and clock of a whole surface: none of them are here
                break;
        }
    }

    private void OnSysEx(byte[] m)
    {
        // F0 00 00 66 <model> <what> ... F7. The model is 10 in the manual, 14 from REAPER.
        if (m.Length < 7 || m[1] != 0x00 || m[2] != 0x00 || m[3] != 0x66 || m[4] is not (0x10 or 0x14))
        {
            return;
        }
        Heard = true;
        ReadOnlySpan<byte> rest = m.AsSpan(6, m.Length - 7);
        switch (m[5])
        {
            case 0x12 when rest.Length > 0: // the display: where, then the characters, on into the lower row
                for (int i = 1; i < rest.Length && rest[0] + i - 1 < display.Length; i++)
                {
                    display[rest[0] + i - 1] = rest[i] is >= 0x20 and < 0x7F ? (char)rest[i] : ' ';
                }
                break;
            case 0x61: // faders to minimum
                foreach (Strip strip in strips)
                {
                    strip.Volume = 0;
                }
                break;
            case 0x62: // all lights off
                foreach (Strip strip in strips)
                {
                    strip.Muted = false;
                }
                break;
            case 0x0F or 0x63: // go offline, reset
                Heard = false;
                Blank();
                break;
        }
    }

    private void Blank()
    {
        Array.Fill(display, ' ');
        foreach (Strip strip in strips)
        {
            strip.Volume = 0;
            strip.Muted = false;
            strip.Meter(0x0F, clock);
            strip.Tell(atOnce: true);
        }
    }

    private string Written(int row, int strip) => new string(display, row * Row + strip * Cell, Cell).Trim();

    /// <summary>
    /// The master's button: the four tracks after these, or held, the four before. A program
    /// steps its own eight strips by a bank of eight or by one, so it is told by one, four times.
    /// </summary>
    private PressResult OnPressed(int channel, bool isLong)
    {
        if (channel != ProtocolConstants.MasterChannel)
        {
            return isLong ? PressResult.Taken : PressResult.NotTaken; // a strip's is its mute; held, it does nothing
        }
        byte note = isLong ? ChannelLeft : ChannelRight;
        send([.. Enumerable.Repeat(Press(note), Shown).SelectMany(press => press)]);
        return PressResult.NewHands;
    }

    private static byte[] Press(byte note) => [0x90, note, 0x7F, 0x90, note, 0x00];

    /// <summary>
    /// The 14 bits of a fader's place, low seven first, from the board's thousandths. The way
    /// back gives the same thousandth.
    /// </summary>
    public static (byte Low, byte High) ToWire(double volume)
    {
        int place = (int)Math.Round(Math.Clamp(volume, 0.0, 1.0) * 0x3FFF, MidpointRounding.AwayFromZero);
        return ((byte)(place & 0x7F), (byte)(place >> 7));
    }

    public static double ToVolume(byte low, byte high) => ((high << 7) | low) / (double)0x3FFF;

    /// <summary>One of the eight strips, or the master.</summary>
    private sealed class Strip(MackieSurface surface, int index) : IFaderSource
    {
        private bool IsMaster => index == Strips;

        private string text = string.Empty;
        private DateTimeOffset levelTold = DateTimeOffset.MinValue;
        private double bar;
        private DateTimeOffset barAt = DateTimeOffset.MinValue;

        /// <summary>Where the program has the fader. <see cref="State"/> follows it at <see cref="LevelInterval"/>.</summary>
        public double Volume { get; set; }

        public bool Muted { get; set; }

        public string Name => IsMaster ? "Master" : surface.Written(0, index);

        public string Id => IsMaster ? "daw:master" : "daw:" + (index + 1);

        public SlotKind Kind => SlotKind.Track;

        public string Title => IsMaster ? "Master" : "Track " + (index + 1);

        public SourceState? State { get; private set; }

        public string Text => text;

        public TimeSpan Settle => StripSettle;

        public StereoPeak Peak
        {
            get
            {
                double left = bar - (surface.clock - barAt) / MeterFall;
                double peak = ProtocolConstants.PeakOfBar(left);
                return new StereoPeak(peak, peak); // the protocol has one bar for a strip
            }
        }

        public event Action? Changed;

        /// <param name="level">0 to C is nothing to full, E sets the overload mark and F clears it.</param>
        public void Meter(int level, DateTimeOffset now)
        {
            double fallen = Math.Max(0.0, bar - (now - barAt) / MeterFall);
            if (level == 0x0F)
            {
                bar = surface.Heard ? fallen : 0.0;
            }
            else
            {
                bar = Math.Max(fallen, Math.Min(level, 0x0C) / (double)0x0C);
            }
            barAt = now;
        }

        /// <summary>Raises <see cref="Changed"/> if there is something new. A level alone waits its turn.</summary>
        public void Tell(bool atOnce = false)
        {
            bool there = surface.Heard && Name.Length > 0;
            string line = there && !IsMaster ? surface.Written(1, index) : string.Empty;
            SourceState? now = there ? new SourceState(Name, Volume, Muted) : null;
            if (now is SourceState next && State is SourceState last && next.Volume != last.Volume
                && !atOnce && surface.clock - levelTold < LevelInterval)
            {
                now = next with { Volume = last.Volume };
            }
            if (now == State && line == text)
            {
                return;
            }
            if (now?.Volume != State?.Volume)
            {
                levelTold = surface.clock;
            }
            State = now;
            text = line;
            Changed?.Invoke();
        }

        public void SetVolume(double volume)
        {
            // Taken as done: a program that has something else to say says it, and one that agrees may say nothing.
            Volume = volume;
            if (State is SourceState state)
            {
                State = state with { Volume = volume };
            }
            (byte low, byte high) = ToWire(volume);
            surface.send([(byte)(0xE0 + index), low, high]);
        }

        /// <summary>The program is told of the button and not of a mute: its answer is what lights it. The master has none.</summary>
        public void SetMuted(bool muted)
        {
            if (!IsMaster)
            {
                surface.send(Press((byte)(MuteNote + index)));
            }
        }

        public void SetTouched(bool touched) =>
            surface.send([0x90, (byte)(TouchNote + index), touched ? (byte)0x7F : (byte)0x00]);
    }
}
