using System.Globalization;
using System.Text;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Midi;

/// <summary>
/// A music program that does not exist, for the tests and --demo: a mix of twelve tracks that
/// drives a Mackie Control in the bytes of Apple's Logic Control manual, running status
/// included. It answers a mute press with the light, steps its strips on the channel keys,
/// and moves on its own faders only what a hand is not on.
///
/// It is kinder than a real program in one way: <see cref="WriteAll"/> writes the whole
/// surface again whenever it is asked, where a real one may not know that the board was away.
/// </summary>
public sealed class PretendProgram(Action<byte[]> send)
{
    public sealed class Track(string name, double level, double loudness)
    {
        public string Name { get; } = name;

        public double Level { get; set; } = level;

        public bool Muted { get; set; }

        public double Loudness { get; } = loudness;
    }

    private const byte Model = 0x14; // what REAPER sends; the manual's own is 10
    private static readonly TimeSpan MeterEvery = TimeSpan.FromMilliseconds(100);

    private readonly MidiReader reader = new();
    private readonly bool[] touched = new bool[MackieSurface.Strips + 1];
    private readonly Random random = new(7);
    private DateTimeOffset metersAt = DateTimeOffset.MinValue;

    public IReadOnlyList<Track> Tracks { get; } =
    [
        new("Drums", 0.74, 0.9), new("Bass", 0.66, 0.75), new("Rhythm", 0.58, 0.6), new("Lead", 0.62, 0.7),
        new("Keys", 0.45, 0.4), new("Vocals", 0.78, 0.8), new("Backing", 0.4, 0.45), new("Strings", 0.35, 0.3),
        new("Room", 0.3, 0.35), new("Reverb", 0.25, 0.3), new("Delay", 0.2, 0.25), new("Click", 0.5, 0.0),
    ];

    public Track Master { get; } = new("Master", 0.75, 0.0);

    /// <summary>The track on the first strip.</summary>
    public int First { get; private set; }

    /// <summary>Controller messages that came: channel 1 to 16, number, value.</summary>
    public List<(int Channel, int Number, int Value)> Learned { get; } = [];

    public bool IsTouched(int strip) => touched[strip];

    public void WriteAll()
    {
        WriteNames();
        for (int strip = 0; strip <= MackieSurface.Strips; strip++)
        {
            WriteLevel(strip);
        }
        // One status byte, then the notes: running status, as the manual says a program sends.
        var lights = new List<byte> { 0x90 };
        for (int strip = 0; strip < MackieSurface.Strips; strip++)
        {
            lights.AddRange([(byte)(0x10 + strip), At(strip) is { Muted: true } ? (byte)0x7F : (byte)0x00]);
        }
        send([.. lights]);
    }

    /// <summary>Moves a fader in the program, as its own mouse or automation would.</summary>
    public void Automate(int track, double level)
    {
        Tracks[track].Level = level;
        int strip = track - First;
        if (strip is >= 0 and < MackieSurface.Strips && !touched[strip])
        {
            WriteLevel(strip);
            WriteValue(strip);
        }
    }

    /// <summary>The meters of the tracks that sound.</summary>
    public void Tick(DateTimeOffset now)
    {
        if (now - metersAt < MeterEvery)
        {
            return;
        }
        metersAt = now;
        var meters = new List<byte> { 0xD0 };
        for (int strip = 0; strip < MackieSurface.Strips; strip++)
        {
            if (At(strip) is Track track && track.Loudness > 0 && !track.Muted)
            {
                int level = (int)Math.Round(12 * track.Loudness * (0.55 + 0.45 * random.NextDouble()));
                meters.Add((byte)(strip << 4 | level));
            }
        }
        if (meters.Count > 1)
        {
            send([.. meters]);
        }
    }

    /// <summary>What the surface sent.</summary>
    public void Receive(IReadOnlyList<byte> bytes)
    {
        foreach (byte[] m in reader.Read(bytes))
        {
            switch (m[0])
            {
                case >= 0xE0 and <= 0xE8 when (m[0] == 0xE8 ? Master : At(m[0] - 0xE0)) is Track moved:
                    moved.Level = MackieSurface.ToVolume(m[1], m[2]);
                    WriteValue(m[0] - 0xE0);
                    break;
                case 0x90 when m[1] is >= 0x68 and <= 0x70:
                    touched[m[1] - 0x68] = m[2] != 0;
                    if (m[2] == 0)
                    {
                        WriteLevel(m[1] - 0x68);
                    }
                    break;
                case 0x90 when m[1] is >= 0x10 and <= 0x17 && m[2] != 0 && At(m[1] - 0x10) is Track pressed:
                    pressed.Muted = !pressed.Muted;
                    send([0x90, m[1], pressed.Muted ? (byte)0x7F : (byte)0x00]);
                    break;
                case 0x90 when m[1] is 0x30 or 0x31 && m[2] != 0:
                    First = Math.Clamp(First + (m[1] == 0x31 ? 1 : -1), 0, Tracks.Count - MackieSurface.Shown);
                    WriteAll();
                    break;
                case >= 0xB0 and <= 0xBF:
                    Learned.Add((m[0] - 0xB0 + 1, m[1], m[2]));
                    break;
            }
        }
    }

    /// <summary>What a fader stands at in decibels, in the few characters a strip has.</summary>
    public static string Decibels(double level) =>
        level <= 0.001 ? "-inf" : (40 * Math.Log10(level / 0.75)).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) is var number && number.Length <= 4
            ? number + "dB"
            : number;

    private Track? At(int strip) => First + strip < Tracks.Count ? Tracks[First + strip] : null;

    private void WriteNames()
    {
        var both = new StringBuilder();
        foreach (Func<Track, string> cell in new Func<Track, string>[] { t => t.Name, t => Decibels(t.Level) })
        {
            for (int strip = 0; strip < MackieSurface.Strips; strip++)
            {
                both.Append((At(strip) is Track track ? cell(track) : string.Empty).PadRight(7));
            }
        }
        WriteText(0x00, both.ToString(0, 56)); // a row at a time: 100 characters are the most in one message
        WriteText(0x38, both.ToString(56, 56));
    }

    private void WriteValue(int strip)
    {
        if (strip < MackieSurface.Strips && At(strip) is Track track)
        {
            WriteText(0x38 + 7 * strip, Decibels(track.Level).PadRight(7));
        }
    }

    private void WriteText(int where, string text) =>
        send([0xF0, 0x00, 0x00, 0x66, Model, 0x12, (byte)where, .. Encoding.ASCII.GetBytes(text), 0xF7]);

    private void WriteLevel(int strip)
    {
        (byte low, byte high) = MackieSurface.ToWire(strip == MackieSurface.Strips ? Master.Level : At(strip)?.Level ?? 0);
        send([(byte)(0xE0 + strip), low, high]);
    }
}
