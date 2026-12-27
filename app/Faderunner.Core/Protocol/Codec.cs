using System.Globalization;
using System.Text;

namespace Faderunner.Core.Protocol;

/// <summary>Turns messages into protocol lines and back. See docs/protocol.md.</summary>
public static class Codec
{
    private const int MaxFirmwareBytes = 16;
    private const int MaxLogBytes = ProtocolConstants.MaxLineBytes - 4 - 6; // "LOG," and "*XXXX\n"

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The whole line: body, '*', four hex digits of CRC, newline.</summary>
    public static byte[] Encode(Message message)
    {
        byte[] body = StrictUtf8.GetBytes(Body(message));
        ushort crc = Crc16.Compute(body);
        const string Hex = "0123456789ABCDEF";
        byte[] line = new byte[body.Length + 6];
        body.CopyTo(line, 0);
        line[body.Length] = (byte)'*';
        line[body.Length + 1] = (byte)Hex[(crc >> 12) & 0xF];
        line[body.Length + 2] = (byte)Hex[(crc >> 8) & 0xF];
        line[body.Length + 3] = (byte)Hex[(crc >> 4) & 0xF];
        line[body.Length + 4] = (byte)Hex[crc & 0xF];
        line[body.Length + 5] = (byte)'\n';
        return line;
    }

    /// <summary>The part of the line the CRC covers.</summary>
    public static string Body(Message message) => message switch
    {
        Hello m => FormattableString.Invariant($"HELLO,{m.ProtocolVersion}"),
        DeviceHello m => FormattableString.Invariant(
            $"HELLO,{m.ProtocolVersion},{Clean(m.Firmware, MaxFirmwareBytes, stripComma: true)},{m.Channels}"),
        Slot m => FormattableString.Invariant(
            $"SLOT,{m.Channel},{Flag(m.Assigned)},{ClampLevel(m.Level)},{Flag(m.Muted)},{(int)ValidKind(m.Kind)},{CleanName(m.Name)}"),
        Level m => FormattableString.Invariant($"LVL,{m.Channel},{ClampLevel(m.Value)}"),
        Mute m => FormattableString.Invariant($"MUTE,{m.Channel},{Flag(m.Muted)}"),
        Led m => FormattableString.Invariant(
            $"LED,{m.Channel},{(int)ValidMode(m.Mode)},{Math.Clamp(m.Brightness, 0, ProtocolConstants.MaxBrightness)}"),
        Meter m => "METER," + string.Join(
            ",", m.Bars.Select(bar => Math.Clamp(bar, 0, ProtocolConstants.MaxMeter).ToString(CultureInfo.InvariantCulture))),
        SecondLine m => FormattableString.Invariant($"TEXT,{m.Channel},{CleanSecondLine(m.Text)}"),
        Ping => "PING",
        Pong => "PONG",
        Touch m => FormattableString.Invariant($"TOUCH,{m.Channel},{Flag(m.Touched)}"),
        Position m => FormattableString.Invariant($"POS,{m.Channel},{ClampLevel(m.Value)}"),
        Button m => FormattableString.Invariant($"BTN,{m.Channel},{Flag(m.Pressed)}"),
        MidiBytes m => "MIDI," + Convert.ToHexString(m.Bytes),
        Log m => "LOG," + Clean(m.Text, MaxLogBytes, stripComma: false),
        _ => throw new ArgumentOutOfRangeException(nameof(message), message.GetType().Name, "Unknown message type"),
    };

    /// <summary>A display name as it will arrive at the device: no '*', no control characters, at most 24 bytes.</summary>
    public static string CleanName(string? name) =>
        Clean(name, ProtocolConstants.MaxNameBytes, stripComma: false);

    /// <summary>A second line as it will arrive at the device: no '*', no control characters, at most 64 bytes.</summary>
    public static string CleanSecondLine(string? text) =>
        Clean(text, ProtocolConstants.MaxSecondLineBytes, stripComma: false);

    /// <summary>Decodes one line, without its newline. False for anything malformed.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> line, out Message? message)
    {
        message = null;
        if (line.Length > 0 && line[^1] == (byte)'\r')
        {
            line = line[..^1];
        }
        if (line.Length < 6 || line.Length >= ProtocolConstants.MaxLineBytes)
        {
            return false;
        }

        int star = line.LastIndexOf((byte)'*');
        if (star <= 0 || line.Length - star - 1 != 4)
        {
            return false;
        }
        ReadOnlySpan<byte> body = line[..star];
        if (!TryParseHex4(line[(star + 1)..], out ushort crc) || Crc16.Compute(body) != crc)
        {
            return false;
        }

        string text;
        try
        {
            text = StrictUtf8.GetString(body);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        int comma = text.IndexOf(',');
        string type = comma < 0 ? text : text[..comma];
        string rest = comma < 0 ? string.Empty : text[(comma + 1)..];
        bool hasFields = comma >= 0;

        switch (type)
        {
            case "HELLO":
            {
                string[] f = rest.Split(',');
                if (f.Length == 1 && TryInt(f[0], 0, 999, out int v1))
                {
                    message = new Hello(v1);
                    return true;
                }
                if (f.Length == 3 && TryInt(f[0], 0, 999, out int v3) && TryInt(f[2], 1, 64, out int channels))
                {
                    message = new DeviceHello(v3, f[1], channels);
                    return true;
                }
                return false;
            }
            case "SLOT":
            {
                // The name is the last field and may contain commas.
                string[] f = rest.Split(',', 6);
                if (f.Length == 6 && TryChannel(f[0], out int ch) && TryFlag(f[1], out bool assigned)
                    && TryLevel(f[2], out int level) && TryFlag(f[3], out bool muted)
                    && TryInt(f[4], 0, (int)SlotKind.Controller, out int kind))
                {
                    message = new Slot(ch, assigned, level, muted, f[5], (SlotKind)kind);
                    return true;
                }
                return false;
            }
            case "LVL":
            {
                string[] f = rest.Split(',');
                if (f.Length == 2 && TryChannel(f[0], out int ch) && TryLevel(f[1], out int level))
                {
                    message = new Level(ch, level);
                    return true;
                }
                return false;
            }
            case "MUTE":
            {
                string[] f = rest.Split(',');
                if (f.Length == 2 && TryChannel(f[0], out int ch) && TryFlag(f[1], out bool muted))
                {
                    message = new Mute(ch, muted);
                    return true;
                }
                return false;
            }
            case "TOUCH":
            {
                string[] f = rest.Split(',');
                if (f.Length == 2 && TryChannel(f[0], out int ch) && TryFlag(f[1], out bool touched))
                {
                    message = new Touch(ch, touched);
                    return true;
                }
                return false;
            }
            case "POS":
            {
                string[] f = rest.Split(',');
                if (f.Length == 2 && TryChannel(f[0], out int ch) && TryLevel(f[1], out int level))
                {
                    message = new Position(ch, level);
                    return true;
                }
                return false;
            }
            case "BTN":
            {
                string[] f = rest.Split(',');
                if (f.Length == 2 && TryChannel(f[0], out int ch) && TryFlag(f[1], out bool pressed))
                {
                    message = new Button(ch, pressed);
                    return true;
                }
                return false;
            }
            case "LED":
            {
                string[] f = rest.Split(',');
                if (f.Length == 3 && TryChannel(f[0], out int ch) && TryInt(f[1], 0, (int)LedMode.Pulse, out int mode)
                    && TryInt(f[2], 0, ProtocolConstants.MaxBrightness, out int brightness))
                {
                    message = new Led(ch, (LedMode)mode, brightness);
                    return true;
                }
                return false;
            }
            case "METER":
            {
                string[] f = rest.Split(',');
                if (f.Length != ProtocolConstants.MeterBars)
                {
                    return false;
                }
                int[] bars = new int[f.Length];
                for (int i = 0; i < f.Length; i++)
                {
                    if (!TryInt(f[i], 0, ProtocolConstants.MaxMeter, out bars[i]))
                    {
                        return false;
                    }
                }
                message = new Meter(bars);
                return true;
            }
            case "TEXT":
            {
                // The text is the last field and may contain commas; empty clears the line.
                string[] f = rest.Split(',', 2);
                if (f.Length == 2 && TryChannel(f[0], out int ch)
                    && StrictUtf8.GetByteCount(f[1]) <= ProtocolConstants.MaxSecondLineBytes)
                {
                    message = new SecondLine(ch, f[1]);
                    return true;
                }
                return false;
            }
            case "PING":
                if (!hasFields)
                {
                    message = new Ping();
                    return true;
                }
                return false;
            case "PONG":
                if (!hasFields)
                {
                    message = new Pong();
                    return true;
                }
                return false;
            case "MIDI":
                if (rest.Length is > 0 and <= 2 * ProtocolConstants.MaxMidiBytes && rest.Length % 2 == 0
                    && rest.All(char.IsAsciiHexDigit))
                {
                    message = new MidiBytes(Convert.FromHexString(rest));
                    return true;
                }
                return false;
            case "LOG":
                message = new Log(rest);
                return true;
            default:
                return false;
        }
    }

    private static string Flag(bool value) => value ? "1" : "0";

    private static LedMode ValidMode(LedMode mode) =>
        mode is >= LedMode.FollowMute and <= LedMode.Pulse
            ? mode
            : throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown LED mode");

    private static SlotKind ValidKind(SlotKind kind) =>
        kind is >= SlotKind.Program and <= SlotKind.Controller
            ? kind
            : throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind of channel");

    private static int ClampLevel(int level) => Math.Clamp(level, 0, ProtocolConstants.MaxLevel);

    private static bool TryInt(string s, int min, int max, out int value) =>
        int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;

    private static bool TryChannel(string s, out int channel) =>
        TryInt(s, 0, ProtocolConstants.Channels - 1, out channel);

    private static bool TryLevel(string s, out int level) =>
        TryInt(s, 0, ProtocolConstants.MaxLevel, out level);

    private static bool TryFlag(string s, out bool value)
    {
        value = s == "1";
        return s is "0" or "1";
    }

    private static bool TryParseHex4(ReadOnlySpan<byte> hex, out ushort value)
    {
        value = 0;
        if (hex.Length != 4)
        {
            return false;
        }
        int acc = 0;
        foreach (byte b in hex)
        {
            int digit = b switch
            {
                >= (byte)'0' and <= (byte)'9' => b - '0',
                >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
                >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
                _ => -1,
            };
            if (digit < 0)
            {
                return false;
            }
            acc = (acc << 4) | digit;
        }
        value = (ushort)acc;
        return true;
    }

    /// <summary>Drops '*', control characters and optionally commas, then cuts to a byte budget on a character boundary.</summary>
    private static string Clean(string? text, int maxBytes, bool stripComma)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }
        var sb = new StringBuilder(text.Length);
        int bytes = 0;
        foreach (Rune rune in text.Trim().EnumerateRunes())
        {
            if (Rune.IsControl(rune) || rune.Value == '*' || (stripComma && rune.Value == ','))
            {
                continue;
            }
            int size = rune.Utf8SequenceLength;
            if (bytes + size > maxBytes)
            {
                break;
            }
            bytes += size;
            sb.Append(rune.ToString());
        }
        return sb.ToString().TrimEnd();
    }
}
