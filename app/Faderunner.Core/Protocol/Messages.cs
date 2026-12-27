namespace Faderunner.Core.Protocol;

/// <summary>One protocol message. See docs/protocol.md.</summary>
public abstract record Message;

/// <summary>What a button LED does. The numbers are the ones on the wire.</summary>
public enum LedMode
{
    /// <summary>
    /// Lit while the channel is muted, and for a light or a controller while it is on. The state after the
    /// handshake and after every <see cref="Slot"/>.
    /// </summary>
    FollowMute = 0,
    Off = 1,
    On = 2,
    /// <summary>1 Hz.</summary>
    BlinkSlow = 3,
    /// <summary>4 Hz.</summary>
    BlinkFast = 4,
    /// <summary>Fades up and down over 2 s.</summary>
    Pulse = 5,
}

/// <summary>
/// What a channel holds. The numbers are the ones on the wire. A light is off where the
/// others are muted, lights its button while it is on, and has no level meter. A track is a
/// music program's channel strip: it is shown without a percentage, since the scale is the
/// program's. A controller is a plain MIDI controller: no level meter, and what the others
/// call muted is its button switched on.
/// </summary>
public enum SlotKind
{
    Program = 0,
    Output = 1,
    Microphone = 2,
    Light = 3,
    Track = 4,
    Controller = 5,
}

// PC to device

/// <summary>Sent by the app on connect. The device answers with <see cref="DeviceHello"/>.</summary>
public sealed record Hello(int ProtocolVersion) : Message;

/// <summary>
/// Everything about one channel: sent after the handshake and on reassignment. It puts the
/// channel's LED back to following the mute at full brightness and clears its second line.
/// On the wire the kind is before the name, which is the last field.
/// </summary>
public sealed record Slot(int Channel, bool Assigned, int Level, bool Muted, string Name, SlotKind Kind = SlotKind.Program) : Message;

/// <summary>The level changed in Windows.</summary>
public sealed record Level(int Channel, int Value) : Message;

/// <summary>The mute changed in Windows, or a light went on or off: muted is off.</summary>
public sealed record Mute(int Channel, bool Muted) : Message;

/// <summary>What a button LED does, and how bright it is when lit (0 to 100).</summary>
public sealed record Led(int Channel, LedMode Mode, int Brightness) : Message;

/// <summary>
/// The level meters: a left and a right bar, 0 to 100, for every channel. Sent about 30
/// times a second while anything is sounding.
/// </summary>
public sealed record Meter : Message
{
    private readonly int[] bars;

    /// <param name="bars">Left then right for channel 0, then channel 1, and so on: ten values.</param>
    public Meter(params int[] bars)
    {
        if (bars.Length != ProtocolConstants.MeterBars)
        {
            throw new ArgumentException($"A meter message carries {ProtocolConstants.MeterBars} bars", nameof(bars));
        }
        this.bars = (int[])bars.Clone();
    }

    public IReadOnlyList<int> Bars => bars;

    public int Left(int channel) => bars[channel * 2];

    public int Right(int channel) => bars[channel * 2 + 1];

    public bool Equals(Meter? other) => other is not null && bars.AsSpan().SequenceEqual(other.bars);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (int bar in bars)
        {
            hash.Add(bar);
        }
        return hash.ToHashCode();
    }

    public override string ToString() => "Meter { " + string.Join(",", bars) + " }";
}

/// <summary>A channel's second line of text, for what is playing. Empty clears it.</summary>
public sealed record SecondLine(int Channel, string Text) : Message;

public sealed record Ping : Message;

// Device to PC

public sealed record DeviceHello(int ProtocolVersion, string Firmware, int Channels) : Message;

/// <summary>A finger went on or came off a fader.</summary>
public sealed record Touch(int Channel, bool Touched) : Message;

/// <summary>Where a touched fader is.</summary>
public sealed record Position(int Channel, int Value) : Message;

/// <summary>A button went down or came up. What a press means is decided by the app.</summary>
public sealed record Button(int Channel, bool Pressed) : Message;

public sealed record Pong : Message;

/// <summary>Free text for the app's log. Never parsed.</summary>
public sealed record Log(string Text) : Message;

// Both ways

/// <summary>
/// MIDI, between the app and the program that has the board's MIDI port open. The app sends
/// whole messages, which the board passes on whole or not at all. The other way a message may
/// run over several of these.
/// </summary>
public sealed record MidiBytes : Message
{
    private readonly byte[] bytes;

    public MidiBytes(params byte[] bytes)
    {
        if (bytes.Length is 0 or > ProtocolConstants.MaxMidiBytes)
        {
            throw new ArgumentException($"A MIDI line carries 1 to {ProtocolConstants.MaxMidiBytes} bytes", nameof(bytes));
        }
        this.bytes = (byte[])bytes.Clone();
    }

    public ReadOnlySpan<byte> Bytes => bytes;

    public bool Equals(MidiBytes? other) => other is not null && bytes.AsSpan().SequenceEqual(other.bytes);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(bytes);
        return hash.ToHashCode();
    }

    public override string ToString() => "MidiBytes { " + Convert.ToHexString(bytes) + " }";
}

public static class ProtocolConstants
{
    public const int Version = 4;
    public const int Channels = 5;
    public const int MasterChannel = 0;
    public const int MaxLevel = 1000;
    public const int MaxNameBytes = 24;
    public const int MaxSecondLineBytes = 64;
    public const int MaxLineBytes = 96;
    public const int MaxMeter = 100;
    /// <summary>In one line: two hex digits each.</summary>
    public const int MaxMidiBytes = 42;
    public const int MeterBars = Channels * 2;
    public const int MaxBrightness = 100;

    /// <summary>The bottom of the meter scale. A peak this far below full scale, or further, draws nothing.</summary>
    public const double MeterFloorDb = -48.0;

    public static int ToLevel(double volume) =>
        (int)Math.Round(Math.Clamp(volume, 0.0, 1.0) * MaxLevel, MidpointRounding.AwayFromZero);

    public static double ToVolume(int level) =>
        Math.Clamp(level, 0, MaxLevel) / (double)MaxLevel;

    /// <summary>
    /// A peak sample value, 0.0 to 1.0 as Windows reports it, as a bar length: even steps
    /// in decibels from <see cref="MeterFloorDb"/> up to full scale.
    /// </summary>
    public static int ToMeter(double peak)
    {
        if (!(peak > 0.0))
        {
            return 0;
        }
        double db = 20.0 * Math.Log10(Math.Min(peak, 1.0));
        double fraction = Math.Clamp(1.0 - db / MeterFloorDb, 0.0, 1.0);
        return (int)Math.Round(fraction * MaxMeter, MidpointRounding.AwayFromZero);
    }

    /// <summary>The peak that <see cref="ToMeter"/> draws as this much of a bar, 0.0 to 1.0: for a source that is told bars and not peaks.</summary>
    public static double PeakOfBar(double fraction) =>
        fraction > 0.0 ? Math.Pow(10.0, (1.0 - Math.Min(fraction, 1.0)) * MeterFloorDb / 20.0) : 0.0;
}
