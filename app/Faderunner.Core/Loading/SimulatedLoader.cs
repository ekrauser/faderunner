using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Faderunner.Core.Link;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Loading;

/// <summary>What the line does to one message on its way.</summary>
public enum LineFate
{
    Arrives,
    Lost,
    Damaged,
    Twice,
}

/// <summary>
/// Stands in for the board's loader and its serial port, for the tests and for running the
/// app with no board. It is written from docs/loader.md and behaves as the board's does:
/// flash that erases a page at a time, a load in order, a check of the whole image at the
/// end. The line to it can drop, damage and repeat what is sent, and the board can go away
/// at any point. firmware/stm32/test/test_loader.c holds the board's own loader to the
/// same lines as LoaderClientTests holds this one.
/// </summary>
public sealed class SimulatedLoader : IDevicePort
{
    /// <summary>Where firmware starts in the board's flash, how much of it there is, and the size of a page.</summary>
    public const uint Base = 0x08004000;
    public const int Space = 0x1B800;
    public const int Page = 0x800;

    private readonly object gate = new();
    private readonly Queue<byte> toPc = new();
    private readonly StringBuilder line = new();
    private bool loading;
    private bool done;
    private int length;
    private int next;
    private int replies;
    private bool gone;

    public byte[] Flash { get; } = Enumerable.Repeat((byte)0xFF, Space).ToArray();
    public string Why { get; set; } = "NOFW";
    public int ProtocolVersion { get; set; } = 1;
    public int Erases { get; private set; }
    public int Writes { get; private set; }
    public List<string> Heard { get; } = [];
    public bool Ran { get; private set; }
    public bool WentToChipLoader { get; private set; }

    /// <summary>What happens to the n-th line the PC sends, counted from 0.</summary>
    public Func<int, LineFate> Request { get; set; } = _ => LineFate.Arrives;

    /// <summary>What happens to the n-th answer.</summary>
    public Func<int, LineFate> Reply { get; set; } = _ => LineFate.Arrives;

    /// <summary>The board goes away when the PC sends its n-th line: the port throws from then on.</summary>
    public int GoneAtLine { get; set; } = -1;

    /// <summary>This many erases report a fault.</summary>
    public int FailErases { get; set; }

    /// <summary>This many writes leave a bit wrong.</summary>
    public int BadWrites { get; set; }

    /// <summary>The loader is there and says nothing.</summary>
    public bool Silent { get; set; }

    /// <summary>How many bytes a read hands over at most: a line arrives in pieces.</summary>
    public int ReadChunk { get; set; } = 7;

    /// <summary>How long the loader takes over each block, so that a load can be watched.</summary>
    public TimeSpan BlockTime { get; set; } = TimeSpan.Zero;

    /// <summary>
    /// The loader has said it will restart the chip, into the firmware (false) or into the
    /// chip's own loader (true). Raised while the line is being taken, before its answer
    /// can be read.
    /// </summary>
    public event Action<bool>? Leaving;

    public int LinesSent { get; private set; }

    public string Name => "COM-FAKE";

    public bool ImageChecksOut => Check(Flash, out _) == "OK";

    /// <summary>What the image in flash calls itself, or an empty string if there is no header.</summary>
    public string Version
    {
        get
        {
            Check(Flash, out string version);
            return version;
        }
    }

    /// <summary>A pretend firmware image that passes every check: a header, made-up bytes, the checksum.</summary>
    public static byte[] MakeImage(int length, int seed, string version = "0.2.0", uint baseAddress = Base)
    {
        byte[] image = new byte[length];
        new Random(seed).NextBytes(image);
        BinaryPrimitives.WriteUInt32LittleEndian(image, 0x20003FF0);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(4), (baseAddress + 0xE0) | 1);
        Span<byte> header = image.AsSpan(FirmwareImage.HeaderAt, FirmwareImage.HeaderBytes);
        header.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(header, FirmwareImage.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], FirmwareImage.BoardId);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], baseAddress);
        Encoding.ASCII.GetBytes(version).CopyTo(header[16..]);
        Seal(image);
        return image;
    }

    /// <summary>Writes an image's length into its header and its checksum onto its end.</summary>
    public static void Seal(byte[] image)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(FirmwareImage.HeaderAt + 12), (uint)image.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(image.Length - 4), Crc32.Compute(image.AsSpan(0, image.Length - 4)));
    }

    /// <summary>A line's body with its checksum, as it goes over the port.</summary>
    public static string Framed(string body) =>
        string.Create(CultureInfo.InvariantCulture, $"{body}*{Crc16.Compute(Encoding.ASCII.GetBytes(body)):X4}");

    /// <summary>The board is plugged in again, as it was left: in the middle of a load, if it was.</summary>
    public void PluggedBackIn()
    {
        lock (gate)
        {
            gone = false;
            GoneAtLine = -1;
            toPc.Clear();
            line.Clear();
        }
    }

    /// <summary>The chip has been reset: the loader starts afresh, and a load that was under way is forgotten.</summary>
    public void Restart()
    {
        lock (gate)
        {
            PluggedBackIn();
            loading = false;
            done = false;
            length = 0;
            next = 0;
            Ran = false;
            WentToChipLoader = false;
        }
    }

    public void Dispose()
    {
    }

    public int Read(byte[] buffer)
    {
        lock (gate)
        {
            if (gone)
            {
                throw new IOException("The serial port went away.");
            }
            int count = Math.Min(Math.Min(buffer.Length, ReadChunk), toPc.Count);
            for (int i = 0; i < count; i++)
            {
                buffer[i] = toPc.Dequeue();
            }
            return count;
        }
    }

    public void Write(byte[] data)
    {
        lock (gate)
        {
            if (!gone && GoneAtLine >= 0 && LinesSent >= GoneAtLine)
            {
                gone = true;
            }
            if (gone)
            {
                throw new IOException("The serial port went away.");
            }
            LineFate fate = Request(LinesSent++);
            if (fate == LineFate.Lost)
            {
                return;
            }
            if (fate == LineFate.Damaged)
            {
                data = (byte[])data.Clone();
                data[data.Length / 2] ^= 0x04;
            }
            Take(data);
            if (fate == LineFate.Twice)
            {
                Take(data);
            }
        }
    }

    private void Take(byte[] data)
    {
        foreach (byte b in data)
        {
            if (b != (byte)'\n')
            {
                line.Append((char)b);
                continue;
            }
            string text = line.ToString().TrimEnd('\r');
            line.Clear();
            if (text.Length == 0 || Silent)
            {
                continue;
            }
            string answer = Handle(text);
            if (BlockTime > TimeSpan.Zero && answer.StartsWith("OK,DATA", StringComparison.Ordinal))
            {
                Thread.Sleep(BlockTime);
            }
            Send(answer);
            if (answer is "OK,RUN" or "OK,CHIP")
            {
                Leaving?.Invoke(answer == "OK,CHIP");
            }
        }
    }

    private void Send(string body)
    {
        LineFate fate = Reply(replies++);
        if (fate == LineFate.Lost)
        {
            return;
        }
        byte[] framed = Encoding.ASCII.GetBytes(Framed(body) + "\r\n");
        if (fate == LineFate.Damaged)
        {
            framed[1] ^= 0x10;
        }
        for (int copy = 0; copy < (fate == LineFate.Twice ? 2 : 1); copy++)
        {
            foreach (byte b in framed)
            {
                toPc.Enqueue(b);
            }
        }
    }

    /// <summary>One line, checksum and all, to the answer's body: the loader's protocol.</summary>
    public string Handle(string text)
    {
        if (text.Length < 6 || text[^5] != '*'
            || !ushort.TryParse(text.AsSpan(text.Length - 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort crc)
            || crc != Crc16.Compute(Encoding.ASCII.GetBytes(text[..^5])))
        {
            return "ERR,LINE";
        }
        string body = text[..^5];
        Heard.Add(body);
        string[] f = body.Split(',');
        switch (f)
        {
            case ["INFO"]:
                string image = Check(Flash, out string version);
                return $"INFO,{ProtocolVersion:X},1.0,{Base:X},{Space:X},100,{Why},{image},{version}";
            case ["BEGIN", var size] when IsHex(size):
                long wanted = long.Parse(size, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                if (wanted < FirmwareImage.MinBytes || wanted > Space || wanted % 4 != 0)
                {
                    return "ERR,SIZE";
                }
                loading = true;
                done = false;
                length = (int)wanted;
                next = 0;
                return "OK,BEGIN";
            case ["DATA", var offset, var hex] when IsHex(offset) && hex.Length % 2 == 0 && hex.Length <= 512 && hex.All(Uri.IsHexDigit):
                return Data(long.Parse(offset, NumberStyles.HexNumber, CultureInfo.InvariantCulture), Convert.FromHexString(hex));
            case ["END"]:
                if (done)
                {
                    return "OK,END";
                }
                if (!loading)
                {
                    return "ERR,NOLOAD";
                }
                if (next != length)
                {
                    return $"ERR,SHORT,{next:X}";
                }
                string result = Check(Flash, out _);
                loading = false;
                if (result != "OK")
                {
                    return "ERR,IMAGE," + result;
                }
                done = true;
                return "OK,END";
            case ["RUN"]:
                string runnable = Check(Flash, out _);
                if (runnable != "OK")
                {
                    return "ERR,NOFW," + runnable;
                }
                Ran = true;
                return "OK,RUN";
            case ["CHIP"]:
                WentToChipLoader = true;
                return "OK,CHIP";
            default:
                return "ERR,LINE";
        }
    }

    private static bool IsHex(string text) => text.Length is > 0 and <= 8 && text.All(Uri.IsHexDigit);

    private string Data(long offset, byte[] bytes)
    {
        if (!loading)
        {
            return "ERR,NOLOAD";
        }
        int n = bytes.Length;
        if (n == 0 || n % 2 != 0 || offset % 2 != 0 || offset > length || n > length - offset)
        {
            return $"ERR,SIZE,{next:X}";
        }
        int at = (int)offset;
        if (at + n <= next)
        {
            return Flash.AsSpan(at, n).SequenceEqual(bytes) ? $"OK,DATA,{next:X}" : $"ERR,SEQ,{next:X}";
        }
        if (at != next)
        {
            return $"ERR,SEQ,{next:X}";
        }
        if (at == 0)
        {
            byte[] first = Enumerable.Repeat((byte)0xFF, Space).ToArray();
            bytes.CopyTo(first, 0);
            int said = 0;
            string header = n < FirmwareImage.HeaderAt + FirmwareImage.HeaderBytes ? "NONE" : CheckHeader(first, out _, out said);
            if (header == "OK" && said != length)
            {
                header = "LENGTH";
            }
            if (header != "OK")
            {
                return "ERR,FILE," + header;
            }
        }
        for (int i = 0; i < n;)
        {
            int page = (at + i) / Page * Page;
            int part = Math.Min(n - i, page + Page - (at + i));
            bool ok = true;
            if (at + i == page)
            {
                Erases++;
                if (FailErases > 0)
                {
                    FailErases--;
                    ok = false;
                }
                else
                {
                    Flash.AsSpan(page, Page).Fill(0xFF);
                }
            }
            else
            {
                ok = !Flash.AsSpan(at + i, part).ContainsAnyExcept((byte)0xFF);
            }
            if (ok)
            {
                Writes++;
                bytes.AsSpan(i, part).CopyTo(Flash.AsSpan(at + i));
                if (BadWrites > 0)
                {
                    BadWrites--;
                    Flash[at + i] ^= 0x01;
                    ok = false; // found by reading back
                }
            }
            if (!ok)
            {
                next = page;
                return $"ERR,FLASH,{next:X}";
            }
            i += part;
            next = at + i;
        }
        return $"OK,DATA,{next:X}";
    }

    private static string CheckHeader(byte[] flash, out string version, out int length)
    {
        version = string.Empty;
        length = 0;
        ReadOnlySpan<byte> header = flash.AsSpan(FirmwareImage.HeaderAt, FirmwareImage.HeaderBytes);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != FirmwareImage.Magic)
        {
            return "NONE";
        }
        ReadOnlySpan<byte> text = header.Slice(16, 16);
        int end = text.IndexOf((byte)0);
        version = Encoding.ASCII.GetString(text[..(end < 0 ? text.Length : end)]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != FirmwareImage.BoardId)
        {
            return "BOARD";
        }
        if (BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) != Base)
        {
            return "BASE";
        }
        uint said = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        if (said < FirmwareImage.MinBytes || said > Space || said % 4 != 0)
        {
            return "LENGTH";
        }
        length = (int)said;
        uint stack = BinaryPrimitives.ReadUInt32LittleEndian(flash);
        uint entry = BinaryPrimitives.ReadUInt32LittleEndian(flash.AsSpan(4));
        if (stack <= 0x20000000 || stack > 0x20003FF0 || stack % 4 != 0
            || (entry & 1) == 0 || entry < Base + 0xE0 || entry >= Base + said - 4)
        {
            return "VECTORS";
        }
        return "OK";
    }

    private static string Check(byte[] flash, out string version)
    {
        string header = CheckHeader(flash, out version, out int length);
        if (header != "OK")
        {
            return header;
        }
        uint crc = Crc32.Compute(flash.AsSpan(0, length - 4));
        return crc == BinaryPrimitives.ReadUInt32LittleEndian(flash.AsSpan(length - 4)) ? "OK" : "CRC";
    }
}
