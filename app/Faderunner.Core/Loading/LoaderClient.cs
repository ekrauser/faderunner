using System.Globalization;
using System.Text;
using Faderunner.Core.Link;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Loading;

/// <summary>Why a load did not go through, in words for a person.</summary>
public sealed class LoaderException(string message) : Exception(message);

/// <summary>What the loader says about itself and about what is in the board's flash.</summary>
/// <param name="Protocol">The version of the loader's protocol.</param>
/// <param name="Loader">The loader's own version.</param>
/// <param name="BaseAddress">Where firmware starts in flash.</param>
/// <param name="Space">How many bytes firmware may take.</param>
/// <param name="Block">The most bytes it takes in one line.</param>
/// <param name="Why">ASKED when the firmware sent the board here, NOFW when nothing in flash checks out, HUNG when the firmware's watchdog ended three starts in a row.</param>
/// <param name="Image">OK when the firmware in flash checks out; otherwise which check fails.</param>
/// <param name="Version">What the firmware in flash calls itself, if it has a header.</param>
public sealed record LoaderInfo(
    int Protocol, string Loader, uint BaseAddress, uint Space, int Block, string Why, string Image, string Version);

/// <summary>
/// The PC's side of the loader's protocol (docs/loader.md): one line out, one line back,
/// each `body*crc` with the app protocol's CRC-16. Every line can be sent again without
/// harm, so a line or an answer that goes missing costs a wait and nothing else: a block
/// that is already in flash is acknowledged again, and every answer about a block says
/// where the loader stands, which is where this goes on from.
/// firmware/stm32/test/test_loader.c holds a pretend PC with these same rules.
/// </summary>
public sealed class LoaderClient(IDevicePort port, Action<string>? log = null)
{
    public const int Protocol = 1;

    private readonly byte[] buffer = new byte[256];
    private readonly Queue<string[]> waiting = new();
    private readonly StringBuilder line = new();

    /// <summary>
    /// Reads that bring nothing before a line is sent again. A read waits a quarter of a
    /// second on the real port, so this is 2 s; a page erase is 40 ms and the check of a
    /// whole image under 100 ms.
    /// </summary>
    public int WaitReads { get; init; } = 8;

    /// <summary>How many times one line is sent before giving up.</summary>
    public int Attempts { get; init; } = 8;

    /// <summary>How many times in one load the loader may send this back to an earlier block.</summary>
    public int Setbacks { get; init; } = 40;

    /// <summary>How many times a load is started over from its first block.</summary>
    public int Restarts { get; init; } = 3;

    public LoaderInfo Info()
    {
        string[] reply = Request("INFO", r => r.Length == 9 && r[0] == "INFO");
        try
        {
            return new LoaderInfo(Hex(reply[1]), reply[2], (uint)Hex(reply[3]), (uint)Hex(reply[4]), Hex(reply[5]),
                reply[6], reply[7], reply[8]);
        }
        catch (FormatException)
        {
            throw new LoaderException("the loader's answer to INFO made no sense: " + string.Join(',', reply));
        }
    }

    /// <summary>
    /// Sends the image and has the loader check it. Returns when the loader has said the
    /// image in flash is whole. <paramref name="progress"/> is told how many bytes are in, and
    /// of how many.
    /// </summary>
    public void Load(FirmwareImage image, Action<int, int>? progress = null)
    {
        LoaderInfo info = Info();
        if (info.Protocol != Protocol)
        {
            throw new LoaderException(
                $"the loader speaks version {info.Protocol} of its protocol and this app speaks {Protocol}");
        }
        if (image.BaseAddress != info.BaseAddress)
        {
            throw new LoaderException(
                $"the image is built to start at 0x{image.BaseAddress:X8} and this board's firmware starts at 0x{info.BaseAddress:X8}");
        }
        int length = image.Bytes.Length;
        if (length > info.Space)
        {
            throw new LoaderException($"the image is {length} bytes and the board has room for {info.Space}");
        }
        int block = Math.Min(info.Block, 256) & ~1;
        if (block < FirmwareImage.HeaderAt + FirmwareImage.HeaderBytes)
        {
            // The first block has to carry the header whole.
            throw new LoaderException($"the loader takes {info.Block} bytes a line, too few to send a header in");
        }

        string why = "the loader did not take the image";
        for (int restart = 0; restart < Restarts; restart++)
        {
            string[] reply = Request($"BEGIN,{length:X}", r => r is ["OK", "BEGIN"] or ["ERR", "SIZE"]);
            if (reply[0] == "ERR")
            {
                throw new LoaderException($"the loader refused an image of {length} bytes");
            }

            int at = 0;
            int setbacks = 0;
            bool again = false;
            while (!again)
            {
                if (at == length)
                {
                    reply = Request("END", r => r is ["OK", "END"] or ["ERR", "IMAGE", ..] or ["ERR", "NOLOAD"]
                        || (r is ["ERR", "SHORT", _] && IsHex(r[2])));
                    if (reply[0] == "OK")
                    {
                        return;
                    }
                    if (reply[1] == "SHORT")
                    {
                        at = Stand(reply[2], length, ref setbacks);
                        continue;
                    }
                    why = reply[1] == "IMAGE"
                        ? $"what the loader wrote did not check out ({string.Join(',', reply[2..])})"
                        : "the loader lost the load";
                    again = true;
                    continue;
                }

                int count = Math.Min(block, length - at);
                int next = at + count;
                reply = Request(
                    $"DATA,{at:X},{Convert.ToHexString(image.Bytes, at, count)}",
                    r => r is ["OK", "DATA", _] ? IsHex(r[2]) && Hex(r[2]) == next
                        : r is ["ERR", "FILE", ..] or ["ERR", "NOLOAD"]
                            || (r is ["ERR", "SEQ" or "FLASH" or "SIZE", _] && IsHex(r[2])));
                switch (reply[1])
                {
                    case "DATA":
                        at = next;
                        progress?.Invoke(at, length);
                        break;
                    case "FILE":
                        throw new LoaderException(
                            $"the loader refused the file as firmware for this board ({string.Join(',', reply[2..])}). Nothing was erased");
                    case "NOLOAD":
                        why = "the loader lost the load";
                        again = true;
                        break;
                    default:
                        // SEQ, FLASH, SIZE: where the loader stands. FLASH is a page that
                        // did not erase or did not read back; it is written again.
                        if (reply[1] == "FLASH")
                        {
                            log?.Invoke($"The loader could not write the page at 0x{Hex(reply[2]):X}; sending it again.");
                        }
                        at = Stand(reply[2], length, ref setbacks);
                        break;
                }
            }
            log?.Invoke($"Starting the load over: {why}.");
        }
        throw new LoaderException($"the load was started {Restarts} times and did not go through: {why}");
    }

    /// <summary>
    /// Tells the loader to start the firmware. True when it said it would; false when the
    /// port went away before an answer was read, which is what the board restarting looks
    /// like. Throws when the loader has nothing it will start.
    /// </summary>
    public bool Run() => Leave("RUN", r => r is ["OK", "RUN"] or ["ERR", "NOFW", ..]);

    /// <summary>Tells the loader to restart the board into the chip's own loader. As <see cref="Run"/>.</summary>
    public bool EnterChipLoader() => Leave("CHIP", r => r is ["OK", "CHIP"]);

    private bool Leave(string body, Func<string[], bool> fits)
    {
        string[] reply;
        try
        {
            reply = Request(body, fits);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
        if (reply[0] == "ERR")
        {
            throw new LoaderException(
                $"the loader has no firmware it will start ({string.Join(',', reply[2..])})");
        }
        return true;
    }

    /// <summary>Where the loader says it stands, as the place to go on from.</summary>
    private int Stand(string offset, int length, ref int setbacks)
    {
        int at = Hex(offset);
        if (at < 0 || at > length)
        {
            throw new LoaderException($"the loader says it stands at 0x{at:X}, outside the image");
        }
        if (++setbacks > Setbacks)
        {
            throw new LoaderException($"the loader sent the load back {Setbacks} times; it stands at 0x{at:X}");
        }
        return at;
    }

    /// <summary>One to seven hex digits: every offset and size in the protocol fits.</summary>
    private static bool IsHex(string text) => text.Length is > 0 and <= 7 && text.All(Uri.IsHexDigit);

    private static int Hex(string text) =>
        text.Length is > 0 and <= 8 && text.All(Uri.IsHexDigit)
            ? (int)uint.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : throw new FormatException();

    /// <summary>
    /// Sends a line until an answer comes that fits it. An answer that does not fit is one
    /// to an earlier line, sent twice, and is passed over.
    /// </summary>
    private string[] Request(string body, Func<string[], bool> fits)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(body);
        byte[] framed = Encoding.ASCII.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"{body}*{Crc16.Compute(bytes):X4}\n"));
        for (int attempt = 0; attempt < Attempts; attempt++)
        {
            port.Write(framed);
            for (int empty = 0; empty < WaitReads;)
            {
                string[]? reply = Next(out bool quiet);
                if (reply is null)
                {
                    // Part of a line is not silence: only a read that brought nothing counts.
                    empty += quiet ? 1 : 0;
                    continue;
                }
                if (reply is ["ERR", "LINE"])
                {
                    break; // the line did not arrive whole: send it again now
                }
                if (fits(reply))
                {
                    return reply;
                }
            }
        }
        string verb = body.Split(',')[0];
        throw new LoaderException($"the loader did not answer {verb}, sent {Attempts} times");
    }

    /// <summary>
    /// The next whole line from the loader, cut at its commas, or null when a read brought
    /// none. <paramref name="quiet"/> says the read brought no bytes at all.
    /// </summary>
    private string[]? Next(out bool quiet)
    {
        quiet = false;
        if (waiting.TryDequeue(out string[]? ready))
        {
            return ready;
        }
        int count = port.Read(buffer);
        quiet = count == 0;
        for (int i = 0; i < count; i++)
        {
            char c = (char)buffer[i];
            if (c != '\n')
            {
                if (line.Length < 200)
                {
                    line.Append(c);
                }
                continue;
            }
            string text = line.ToString().TrimEnd('\r');
            line.Clear();
            // The body, a star, four hex digits. Anything else is noise.
            if (text.Length >= 6 && text[^5] == '*'
                && ushort.TryParse(text.AsSpan(text.Length - 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort crc)
                && crc == Crc16.Compute(Encoding.ASCII.GetBytes(text[..^5])))
            {
                waiting.Enqueue(text[..^5].Split(','));
            }
        }
        return waiting.TryDequeue(out ready) ? ready : null;
    }
}
