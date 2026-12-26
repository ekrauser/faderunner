using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Faderunner.Core.Link;
using Faderunner.Core.Loading;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Tests;

/// <summary>
/// The PC's side of a firmware load, against the pretend loader (SimulatedLoader), which is
/// written from docs/loader.md and behaves as the board's does: flash that erases a page at
/// a time, a load in order, a check of the whole image at the end. The line between the two
/// can drop, damage and repeat what is sent, and the board can go away at any point.
/// firmware/stm32/test/test_loader.c holds the board's own loader to the same lines.
/// </summary>
public class LoaderClientTests
{
    private const int Space = SimulatedLoader.Space;
    private const int Page = SimulatedLoader.Page;

    // ---- Images ------------------------------------------------------------------------

    internal static byte[] MakeImage(int length, int seed, string version = "0.2.0", uint baseAddress = SimulatedLoader.Base) =>
        SimulatedLoader.MakeImage(length, seed, version, baseAddress);

    internal static void Seal(byte[] image) => SimulatedLoader.Seal(image);

    private static string Framed(string body) => SimulatedLoader.Framed(body);

    private static LoaderClient Client(SimulatedLoader loader) => new(loader) { WaitReads = 3 };

    // ---- The lines, word for word ------------------------------------------------------

    /// <summary>
    /// The same lines firmware/stm32/test/test_loader.c holds the board's loader to. If
    /// the pretend loader here and the real one ever part ways, one of the two tests fails.
    /// </summary>
    [Theory]
    [InlineData("INFO*01C6", "INFO,1,1.0,8004000,1B800,100,NOFW,NONE,*15E8")]
    [InlineData("INFO*01C7", "ERR,LINE*E95F")]
    [InlineData("INFO", "ERR,LINE*E95F")]
    [InlineData("info*01C6", "ERR,LINE*E95F")]
    [InlineData("RUN*A472", "ERR,NOFW,NONE*3E07")]
    [InlineData("END*1C42", "ERR,NOLOAD*5BE1")]
    [InlineData("DATA,0,0102*A07F", "ERR,NOLOAD*5BE1")]
    [InlineData("BEGIN,2800*553B", "OK,BEGIN*B755")]
    [InlineData("CHIP*282D", "OK,CHIP*200B")]
    public void The_pretend_loader_answers_as_the_boards_does(string line, string answer)
    {
        Assert.Equal(answer, Framed(new SimulatedLoader().Handle(line)));
    }

    [Fact]
    public void Info_is_asked_and_read_as_the_doc_has_it()
    {
        var loader = new SimulatedLoader();
        MakeImage(0x2800, 3).CopyTo(loader.Flash, 0);
        loader.Why = "ASKED";

        LoaderInfo info = Client(loader).Info();

        Assert.Equal(["INFO"], loader.Heard);
        Assert.Equal(new LoaderInfo(1, "1.0", 0x08004000, 0x1B800, 256, "ASKED", "OK", "0.2.0"), info);
        // The answer the board's loader gives in the same state, in test_loader.c.
        Assert.Equal("INFO,1,1.0,8004000,1B800,100,ASKED,OK,0.2.0*3E82", Framed(loader.Handle("INFO*01C6")));
    }

    // ---- Loads -----------------------------------------------------------------------------

    [Theory]
    [InlineData(FirmwareImage.MinBytes)]
    [InlineData(0x100)]
    [InlineData(0x7FC)]
    [InlineData(0x800)]
    [InlineData(0x804)]
    [InlineData(0xB434)]
    [InlineData(Space)]
    public void An_image_is_loaded_whole(int length)
    {
        var loader = new SimulatedLoader();
        byte[] image = MakeImage(length, 1);
        var seen = new List<(int Done, int Of)>();

        Client(loader).Load(FirmwareImage.Parse(image), (done, of) => seen.Add((done, of)));

        Assert.True(loader.Flash.AsSpan(0, length).SequenceEqual(image));
        Assert.True(loader.ImageChecksOut);
        Assert.Equal((length + Page - 1) / Page, loader.Erases);
        Assert.Equal("INFO", loader.Heard[0]);
        Assert.Equal($"BEGIN,{length:X}", loader.Heard[1]);
        Assert.Equal("END", loader.Heard[^1]);
        Assert.All(loader.Heard.Skip(2).SkipLast(1), body => Assert.StartsWith("DATA,", body));
        Assert.Equal((length + 255) / 256, loader.Heard.Count - 3);
        Assert.Equal((length, length), seen[^1]);
        Assert.Equal(seen.OrderBy(s => s.Done), seen);
    }

    [Fact]
    public void Run_starts_what_was_loaded()
    {
        var loader = new SimulatedLoader();
        LoaderClient client = Client(loader);
        client.Load(FirmwareImage.Parse(MakeImage(0x3000, 2)));

        Assert.True(client.Run());
        Assert.True(loader.Ran);
    }

    [Fact]
    public void Run_with_nothing_to_run_says_so()
    {
        var loader = new SimulatedLoader();
        var failure = Assert.Throws<LoaderException>(() => Client(loader).Run());
        Assert.Contains("NONE", failure.Message);
        Assert.False(loader.Ran);
    }

    [Fact]
    public void The_board_restarting_under_run_is_not_an_error()
    {
        var loader = new SimulatedLoader { GoneAtLine = 0 };
        Assert.False(Client(loader).Run());
    }

    [Fact]
    public void The_chips_own_loader_can_be_asked_for()
    {
        var loader = new SimulatedLoader();
        Assert.True(Client(loader).EnterChipLoader());
        Assert.True(loader.WentToChipLoader);
    }

    // ---- The wrong file ------------------------------------------------------------------

    [Fact]
    public void An_image_for_another_address_is_not_sent()
    {
        var loader = new SimulatedLoader();
        byte[] old = MakeImage(0x3000, 5, "0.1.9");
        old.CopyTo(loader.Flash, 0);
        var image = FirmwareImage.Parse(MakeImage(0x3000, 6, baseAddress: 0x08000000));

        var failure = Assert.Throws<LoaderException>(() => Client(loader).Load(image));

        Assert.Contains("0x08000000", failure.Message);
        Assert.Equal(["INFO"], loader.Heard);
        Assert.Equal(0, loader.Erases);
        Assert.True(loader.Flash.AsSpan(0, old.Length).SequenceEqual(old));
    }

    [Fact]
    public void An_image_too_big_for_the_board_is_not_sent()
    {
        var loader = new SimulatedLoader();
        var image = FirmwareImage.Parse(MakeImage(Space + 4, 6));

        Assert.Throws<LoaderException>(() => Client(loader).Load(image));
        Assert.Equal(["INFO"], loader.Heard);
    }

    [Fact]
    public void A_loader_that_speaks_another_protocol_is_not_loaded_through()
    {
        var loader = new SimulatedLoader { ProtocolVersion = 2 };
        var failure = Assert.Throws<LoaderException>(() => Client(loader).Load(FirmwareImage.Parse(MakeImage(0x1000, 1))));
        Assert.Contains("version 2", failure.Message);
        Assert.Equal(["INFO"], loader.Heard);
    }

    [Fact]
    public void A_file_the_loader_refuses_leaves_the_old_firmware_alone()
    {
        // What the loader does with a first block that is not firmware, if a PC that
        // makes no checks of its own sends one: the stack's start is outside RAM, which
        // this app's own check of the file does not look at.
        var loader = new SimulatedLoader();
        byte[] old = MakeImage(0x3000, 5, "0.1.9");
        old.CopyTo(loader.Flash, 0);
        byte[] file = MakeImage(0x2000, 7);
        BinaryPrimitives.WriteUInt32LittleEndian(file, 0x08001000);
        Seal(file);

        var failure = Assert.Throws<LoaderException>(() => Client(loader).Load(FirmwareImage.Parse(file)));

        Assert.Contains("VECTORS", failure.Message);
        Assert.Equal(0, loader.Erases);
        Assert.True(loader.Flash.AsSpan(0, old.Length).SequenceEqual(old));
        Assert.True(loader.ImageChecksOut);
    }

    // ---- A line that drops, damages and repeats ---------------------------------------

    public static TheoryData<bool, LineFate> EveryFault()
    {
        var data = new TheoryData<bool, LineFate>();
        foreach (bool request in new[] { true, false })
        {
            foreach (LineFate fate in new[] { LineFate.Lost, LineFate.Damaged, LineFate.Twice })
            {
                data.Add(request, fate);
            }
        }
        return data;
    }

    /// <summary>Each line of a load in turn, and each answer, lost, damaged or sent twice.</summary>
    [Theory]
    [MemberData(nameof(EveryFault))]
    public void One_fault_anywhere_in_a_load_is_ridden_out(bool request, LineFate fate)
    {
        byte[] image = MakeImage(0x1C08, 11);
        var clean = new SimulatedLoader();
        Client(clean).Load(FirmwareImage.Parse(image));
        int lines = clean.LinesSent;

        for (int at = 0; at < lines; at++)
        {
            int target = at;
            var loader = new SimulatedLoader();
            if (request)
            {
                loader.Request = n => n == target ? fate : LineFate.Arrives;
            }
            else
            {
                loader.Reply = n => n == target ? fate : LineFate.Arrives;
            }
            LoaderClient client = Client(loader);

            client.Load(FirmwareImage.Parse(image));

            Assert.True(loader.Flash.AsSpan(0, image.Length).SequenceEqual(image), $"line {at}");
            Assert.True(loader.ImageChecksOut);
            Assert.True(client.Run());
            // A page is erased once: nothing was written twice.
            Assert.Equal((image.Length + Page - 1) / Page, loader.Erases);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void A_line_that_loses_one_message_in_ten_still_loads(int seed)
    {
        byte[] image = MakeImage(0x3A04, seed);
        var random = new Random(seed);
        LineFate[] fates = [LineFate.Lost, LineFate.Damaged, LineFate.Twice];
        var loader = new SimulatedLoader
        {
            Request = _ => random.Next(10) == 0 ? fates[random.Next(3)] : LineFate.Arrives,
            Reply = _ => random.Next(10) == 0 ? fates[random.Next(3)] : LineFate.Arrives,
            ReadChunk = 1 + seed,
        };

        Client(loader).Load(FirmwareImage.Parse(image));

        Assert.True(loader.Flash.AsSpan(0, image.Length).SequenceEqual(image));
        Assert.True(loader.ImageChecksOut);
    }

    [Fact]
    public void A_loader_that_says_nothing_is_given_up_on()
    {
        var loader = new SimulatedLoader { Silent = true };
        var client = new LoaderClient(loader) { WaitReads = 2, Attempts = 4 };

        var failure = Assert.Throws<LoaderException>(() => client.Load(FirmwareImage.Parse(MakeImage(0x1000, 1))));

        Assert.Contains("INFO", failure.Message);
        Assert.Equal(4, loader.LinesSent);
    }

    [Fact]
    public void Noise_on_the_line_is_not_taken_for_an_answer()
    {
        var loader = new SimulatedLoader { Reply = n => n == 0 ? LineFate.Damaged : LineFate.Arrives };
        LoaderInfo info = Client(loader).Info();
        Assert.Equal(1, info.Protocol);
        Assert.Equal(2, loader.LinesSent);
    }

    // ---- Flash that does not do as it is told -----------------------------------------

    [Fact]
    public void A_page_that_fails_is_written_again()
    {
        byte[] image = MakeImage(0x2404, 13);
        var loader = new SimulatedLoader { FailErases = 2, BadWrites = 2 };
        var said = new List<string>();

        new LoaderClient(loader, said.Add) { WaitReads = 3 }.Load(FirmwareImage.Parse(image));

        Assert.True(loader.Flash.AsSpan(0, image.Length).SequenceEqual(image));
        Assert.True(loader.ImageChecksOut);
        Assert.Contains(said, text => text.Contains("could not write the page", StringComparison.Ordinal));
    }

    [Fact]
    public void Flash_that_never_erases_ends_the_load_and_starts_nothing()
    {
        var loader = new SimulatedLoader { FailErases = int.MaxValue };
        LoaderClient client = Client(loader);

        var failure = Assert.Throws<LoaderException>(() => client.Load(FirmwareImage.Parse(MakeImage(0x2404, 13))));

        Assert.Contains("sent the load back", failure.Message);
        Assert.False(loader.ImageChecksOut);
        Assert.Throws<LoaderException>(() => client.Run());
        Assert.False(loader.Ran);
    }

    // ---- A load cut off --------------------------------------------------------------------

    /// <summary>
    /// The board unplugged at each line of a load in turn. What is in flash never checks
    /// out as firmware unless it is the whole image, and the load can be run again.
    /// </summary>
    [Fact]
    public void A_load_cut_off_at_any_line_can_be_run_again()
    {
        byte[] old = MakeImage(0x2C00, 21, "0.1.9");
        byte[] image = MakeImage(0x1E10, 22);
        var clean = new SimulatedLoader();
        Client(clean).Load(FirmwareImage.Parse(image));
        int lines = clean.LinesSent;
        int data = (image.Length + 255) / 256;

        for (int cut = 0; cut < lines; cut++)
        {
            var loader = new SimulatedLoader();
            old.CopyTo(loader.Flash, 0);
            loader.GoneAtLine = cut;

            Assert.Throws<IOException>(() => Client(loader).Load(FirmwareImage.Parse(image)));

            // Lines 0 and 1 are INFO and BEGIN, which touch nothing; the last is END.
            if (cut <= 2)
            {
                Assert.True(loader.Flash.AsSpan(0, old.Length).SequenceEqual(old), $"cut at {cut}");
                Assert.True(loader.ImageChecksOut);
            }
            else if (cut < 2 + data)
            {
                Assert.False(loader.ImageChecksOut, $"cut at {cut}");
            }
            else
            {
                Assert.True(loader.Flash.AsSpan(0, image.Length).SequenceEqual(image));
            }

            // The PC's cable back in with the board still powered: the same loader,
            // left in the middle of a load.
            loader.PluggedBackIn();
            Client(loader).Load(FirmwareImage.Parse(image));
            Assert.True(loader.Flash.AsSpan(0, image.Length).SequenceEqual(image));
            Assert.True(loader.ImageChecksOut);
        }
    }

    [Fact]
    public void A_loader_that_restarts_in_the_middle_gets_the_load_from_the_start()
    {
        // The board loses power for a moment and comes back in its loader: the next
        // block is answered ERR,NOLOAD, and the load begins again by itself.
        byte[] image = MakeImage(0x1404, 31);
        var first = new SimulatedLoader();
        var second = new SimulatedLoader();
        var port = new SwitchingPort(first, second, switchAtLine: 6);

        new LoaderClient(port) { WaitReads = 3 }.Load(FirmwareImage.Parse(image));

        Assert.True(second.Flash.AsSpan(0, image.Length).SequenceEqual(image));
        Assert.True(second.ImageChecksOut);
        Assert.Equal(2, second.Heard.Count(body => body.StartsWith("BEGIN", StringComparison.Ordinal)) + first.Heard.Count(body => body.StartsWith("BEGIN", StringComparison.Ordinal)));
    }

    /// <summary>One loader up to a line, another from then on: a board that restarted.</summary>
    private sealed class SwitchingPort(SimulatedLoader first, SimulatedLoader second, int switchAtLine) : IDevicePort
    {
        private int lines;

        private SimulatedLoader Now => lines > switchAtLine ? second : first;

        public string Name => "COM-FAKE";

        public int Read(byte[] buffer) => Now.Read(buffer);

        public void Write(byte[] data)
        {
            lines++;
            Now.Write(data);
        }

        public void Dispose()
        {
        }
    }
}
