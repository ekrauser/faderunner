namespace Faderunner.Core.Midi;

/// <summary>
/// Cuts a stream of MIDI bytes into messages, wherever the stream itself was cut. It keeps
/// up running status, lets a real-time byte in the middle of a message pass by, and drops
/// what it cannot place: data with no status before it, as when a program was already
/// talking when the app came.
/// </summary>
public sealed class MidiReader
{
    /// <summary>The longest SysEx kept, F0 and F7 included. The Logic Control's longest is 107. A longer one is dropped whole.</summary>
    public const int MaxSysEx = 256;

    private readonly List<byte> sysEx = new(MaxSysEx);
    private readonly byte[] data = new byte[2];
    private bool inSysEx;
    private byte status;
    private int have;

    /// <summary>Each whole message in what came, in order. System messages other than SysEx are left out.</summary>
    public IEnumerable<byte[]> Read(IReadOnlyList<byte> bytes)
    {
        foreach (byte b in bytes)
        {
            if (Take(b) is byte[] message)
            {
                yield return message;
            }
        }
    }

    /// <summary>Forgets a message that was under way.</summary>
    public void Reset()
    {
        inSysEx = false;
        sysEx.Clear();
        status = 0;
        have = 0;
    }

    private byte[]? Take(byte b)
    {
        if (b >= 0xF8)
        {
            return null; // clock and the like: may come anywhere, and ends nothing
        }
        if (b == 0xF0)
        {
            Reset();
            inSysEx = true;
            sysEx.Add(b);
            return null;
        }
        if (inSysEx)
        {
            if (b < 0x80)
            {
                if (sysEx.Count <= MaxSysEx)
                {
                    sysEx.Add(b);
                }
                return null;
            }
            inSysEx = false; // F7 ends it; any other status cuts it off, and what there was of it is lost
            if (b == 0xF7)
            {
                sysEx.Add(b);
                return sysEx.Count <= MaxSysEx ? [.. sysEx] : null;
            }
        }
        if (b >= 0xF0)
        {
            status = 0;
            return null;
        }
        if (b >= 0x80)
        {
            status = b;
            have = 0;
            return null;
        }
        if (status == 0)
        {
            return null;
        }
        data[have++] = b;
        int wanted = (status & 0xF0) is 0xC0 or 0xD0 ? 1 : 2;
        if (have < wanted)
        {
            return null;
        }
        have = 0;
        return wanted == 1 ? [status, data[0]] : [status, data[0], data[1]];
    }
}
