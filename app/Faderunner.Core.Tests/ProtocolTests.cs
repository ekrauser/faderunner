using System.Text;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Tests;

public class ProtocolTests
{
    private static Message? Decode(byte[] encoded)
    {
        // Encoded lines end in '\n'; the decoder takes the line without it.
        Assert.Equal((byte)'\n', encoded[^1]);
        return Codec.TryDecode(encoded.AsSpan(0, encoded.Length - 1), out Message? message) ? message : null;
    }

    [Fact]
    public void Crc_matches_the_standard_check_value()
    {
        // CRC-16/CCITT-FALSE of "123456789" is 0x29B1.
        Assert.Equal(0x29B1, Crc16.Compute(Encoding.ASCII.GetBytes("123456789")));
    }

    [Fact]
    public void The_example_in_the_protocol_doc_is_right()
    {
        Assert.Equal("LVL,2,575*ECC8\n", Encoding.ASCII.GetString(Codec.Encode(new Level(2, 575))));
    }

    public static TheoryData<Message> EveryMessage => new()
    {
        new Hello(3),
        new DeviceHello(3, "0.4.0", 5),
        new Slot(0, true, 1000, false, "Speakers", SlotKind.Output),
        new Slot(0, true, 700, true, "Microphone (Yeti)", SlotKind.Microphone),
        new Slot(3, true, 425, true, "Firefox"),
        new Slot(4, true, 502, true, "Couch lamp", SlotKind.Light),
        new Slot(4, false, 0, false, ""),
        new Level(2, 575),
        new Mute(1, true),
        new Led(0, LedMode.FollowMute, 100),
        new Led(2, LedMode.BlinkFast, 40),
        new Led(4, LedMode.Pulse, 0),
        new Meter(0, 11, 22, 33, 44, 55, 66, 77, 88, 100),
        new Meter(0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
        new SecondLine(4, "Artist, Title"),
        new SecondLine(1, ""),
        new Ping(),
        new Pong(),
        new Touch(4, true),
        new Position(0, 0),
        new Button(3, true),
        new Button(3, false),
        new Log("touch baseline 412"),
    };

    [Theory]
    [MemberData(nameof(EveryMessage))]
    public void Every_message_survives_a_round_trip(Message message)
    {
        Assert.Equal(message, Decode(Codec.Encode(message)));
    }

    /// <summary>
    /// Lines whole, CRC included. The firmware's tests (firmware/test/host/test_main.c) hold
    /// the same ten lines, so the two encoders agree byte for byte.
    /// </summary>
    [Fact]
    public void The_lines_are_the_ones_the_firmware_writes()
    {
        static string Line(Message message) => Encoding.ASCII.GetString(Codec.Encode(message));

        Assert.Equal("BTN,3,1*6544\n", Line(new Button(3, true)));
        Assert.Equal("LED,2,4,40*5486\n", Line(new Led(2, LedMode.BlinkFast, 40)));
        Assert.Equal("METER,0,11,22,33,44,55,66,77,88,99*A81C\n", Line(new Meter(0, 11, 22, 33, 44, 55, 66, 77, 88, 99)));
        Assert.Equal("TEXT,4,Artist, Title*0181\n", Line(new SecondLine(4, "Artist, Title")));
        Assert.Equal("HELLO,4*29B3\n", Line(new Hello(ProtocolConstants.Version)));
        Assert.Equal("SLOT,0,1,800,0,1,Speakers*FB02\n", Line(new Slot(0, true, 800, false, "Speakers", SlotKind.Output)));
        Assert.Equal("SLOT,4,1,502,1,3,Couch lamp*ED88\n", Line(new Slot(4, true, 502, true, "Couch lamp", SlotKind.Light)));
        Assert.Equal("SLOT,1,1,580,0,4,Drums*335C\n", Line(new Slot(1, true, 580, false, "Drums", SlotKind.Track)));
        Assert.Equal("SLOT,0,1,1000,1,5,Drive*66DC\n", Line(new Slot(0, true, 1000, true, "Drive", SlotKind.Controller)));
        Assert.Equal("MIDI,E04055*26E8\n", Line(new MidiBytes(0xE0, 0x40, 0x55)));
    }

    [Fact]
    public void A_slot_says_what_kind_of_thing_it_holds()
    {
        static string Body(SlotKind kind) => Codec.Body(new Slot(2, true, 300, false, "It", kind));

        Assert.Equal("SLOT,2,1,300,0,0,It", Body(SlotKind.Program));
        Assert.Equal("SLOT,2,1,300,0,1,It", Body(SlotKind.Output));
        Assert.Equal("SLOT,2,1,300,0,2,It", Body(SlotKind.Microphone));
        Assert.Equal("SLOT,2,1,300,0,3,It", Body(SlotKind.Light));
        Assert.Equal("SLOT,2,1,300,0,4,It", Body(SlotKind.Track));
        Assert.Equal("SLOT,2,1,300,0,5,It", Body(SlotKind.Controller));
        Assert.Throws<ArgumentOutOfRangeException>(() => Codec.Encode(new Slot(2, true, 300, false, "It", (SlotKind)6)));
    }

    [Fact]
    public void Midi_of_every_length_and_every_byte_comes_back_as_it_was()
    {
        for (int length = 1; length <= ProtocolConstants.MaxMidiBytes; length++)
        {
            byte[] bytes = Enumerable.Range(0, length).Select(i => (byte)(i * 37 + length * 11)).ToArray();
            byte[] line = Codec.Encode(new MidiBytes(bytes));
            Assert.True(line.Length <= 96);
            Assert.Equal(new MidiBytes(bytes), Decode(line));
        }
        for (int b = 0; b < 256; b++)
        {
            Assert.Equal(new MidiBytes((byte)b), Decode(Codec.Encode(new MidiBytes((byte)b))));
        }
        Assert.Throws<ArgumentException>(() => new MidiBytes());
        Assert.Throws<ArgumentException>(() => new MidiBytes(new byte[43]));
    }

    private static byte[] Sealed(string body) =>
        Encoding.ASCII.GetBytes(body + "*" + Crc16.Compute(Encoding.ASCII.GetBytes(body)).ToString("X4"));

    [Theory]
    [InlineData("MIDI")]
    [InlineData("MIDI,")]
    [InlineData("MIDI,9")]
    [InlineData("MIDI,90 0")]
    [InlineData("MIDI,90,10")]
    [InlineData("MIDI,G0")]
    public void A_midi_line_that_is_not_whole_bytes_is_refused(string body)
    {
        Assert.False(Codec.TryDecode(Sealed(body), out _));
        Assert.False(Codec.TryDecode(Sealed("MIDI," + new string('0', 86)), out _));
        Assert.True(Codec.TryDecode(Sealed("MIDI,e04a55"), out Message? lower));   // either case comes in
        Assert.Equal(new MidiBytes(0xE0, 0x4A, 0x55), lower);
    }

    [Fact]
    public void Meter_messages_compare_by_their_bars()
    {
        Assert.Equal(new Meter(1, 2, 3, 4, 5, 6, 7, 8, 9, 10), new Meter(1, 2, 3, 4, 5, 6, 7, 8, 9, 10));
        Assert.NotEqual(new Meter(1, 2, 3, 4, 5, 6, 7, 8, 9, 10), new Meter(1, 2, 3, 4, 5, 6, 7, 8, 9, 11));
        Assert.Throws<ArgumentException>(() => new Meter(1, 2, 3));

        var meter = new Meter(1, 2, 3, 4, 5, 6, 7, 8, 9, 10);
        Assert.Equal(3, meter.Left(1));
        Assert.Equal(4, meter.Right(1));
    }

    [Fact]
    public void Out_of_range_bars_and_brightness_are_clamped_on_the_way_out()
    {
        var meter = Assert.IsType<Meter>(Decode(Codec.Encode(new Meter(-5, 250, 0, 0, 0, 0, 0, 0, 0, 0))));
        Assert.Equal(0, meter.Left(0));
        Assert.Equal(100, meter.Right(0));

        var led = Assert.IsType<Led>(Decode(Codec.Encode(new Led(1, LedMode.On, 400))));
        Assert.Equal(100, led.Brightness);

        Assert.Throws<ArgumentOutOfRangeException>(() => Codec.Encode(new Led(1, (LedMode)9, 50)));
    }

    [Fact]
    public void A_long_second_line_is_cut_to_64_bytes_on_a_character_boundary()
    {
        string text = new string('x', 63) + "é" + "tail";
        var decoded = Assert.IsType<SecondLine>(Decode(Codec.Encode(new SecondLine(1, text))));
        Assert.Equal(new string('x', 63), decoded.Text);
    }

    [Fact]
    public void A_name_may_contain_commas()
    {
        var slot = new Slot(1, true, 500, false, "Halo, Reach");
        Assert.Equal(slot, Decode(Codec.Encode(slot)));
    }

    [Fact]
    public void A_name_loses_stars_and_control_characters()
    {
        var decoded = Assert.IsType<Slot>(Decode(Codec.Encode(new Slot(1, true, 500, false, "a*b\tc\n"))));
        Assert.Equal("abc", decoded.Name);
    }

    [Fact]
    public void A_long_name_is_cut_to_24_bytes_on_a_character_boundary()
    {
        // 23 ASCII bytes, then a two-byte character that would straddle the limit.
        string name = new string('x', 23) + "é" + "tail";
        var decoded = Assert.IsType<Slot>(Decode(Codec.Encode(new Slot(1, true, 500, false, name))));
        Assert.Equal(new string('x', 23), decoded.Name);
        Assert.True(Encoding.UTF8.GetByteCount(decoded.Name) <= ProtocolConstants.MaxNameBytes);
    }

    [Fact]
    public void No_line_exceeds_the_maximum_length()
    {
        byte[] slot = Codec.Encode(new Slot(4, true, 1000, true, new string('W', 200)));
        byte[] log = Codec.Encode(new Log(new string('W', 500)));
        byte[] text = Codec.Encode(new SecondLine(4, new string('W', 500)));
        byte[] meter = Codec.Encode(new Meter(100, 100, 100, 100, 100, 100, 100, 100, 100, 100));
        Assert.True(slot.Length <= ProtocolConstants.MaxLineBytes);
        Assert.True(log.Length <= ProtocolConstants.MaxLineBytes);
        Assert.True(text.Length <= ProtocolConstants.MaxLineBytes);
        Assert.True(meter.Length <= ProtocolConstants.MaxLineBytes);
        Assert.NotNull(Decode(log));
        Assert.NotNull(Decode(text));
        Assert.NotNull(Decode(meter));
    }

    [Fact]
    public void A_carriage_return_before_the_newline_is_ignored()
    {
        byte[] line = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(Codec.Encode(new Ping())).TrimEnd('\n') + "\r");
        Assert.True(Codec.TryDecode(line, out Message? message));
        Assert.IsType<Ping>(message);
    }

    [Theory]
    [InlineData("LVL,2,575*0000")]   // wrong CRC
    [InlineData("LVL,2,575")]        // no CRC
    [InlineData("LVL,2,575*5E3")]    // short CRC
    [InlineData("*5E3F")]            // no body
    public void A_damaged_line_is_rejected(string line)
    {
        Assert.False(Codec.TryDecode(Encoding.ASCII.GetBytes(line), out _));
    }

    [Theory]
    [InlineData("NOPE,1")]       // unknown type
    [InlineData("LVL,5,100")]    // channel out of range
    [InlineData("LVL,1,1001")]   // level out of range
    [InlineData("LVL,1")]        // too few fields
    [InlineData("LVL,1,2,3")]    // too many fields
    [InlineData("MUTE,1,2")]     // flag is not 0 or 1
    [InlineData("LVL,-1,5")]     // sign is not allowed
    [InlineData("PING,1")]       // PING takes no fields
    [InlineData("BTN")]          // BTN needs a channel
    [InlineData("BTN,1")]        // and, since version 2, whether it went down or up
    [InlineData("BTN,1,2")]
    [InlineData("SLOT,1,1,500,0,Firefox")]      // version 2 had no kind
    [InlineData("SLOT,1,1,500,0,Halo, Reach")]
    [InlineData("SLOT,1,1,500,0,6,Firefox")]    // no such kind
    [InlineData("SLOT,1,1,500,0,,Firefox")]
    [InlineData("SLOT,1,1,500,0,0")]            // SLOT needs its name field, even if empty
    [InlineData("LED,1,6,50")]   // no such mode
    [InlineData("LED,1,2,101")]  // brightness out of range
    [InlineData("LED,5,2,50")]
    [InlineData("LED,1,2")]
    [InlineData("LED,1,2,50,1")]
    [InlineData("METER,1,2,3,4,5,6,7,8,9")]         // nine bars
    [InlineData("METER,1,2,3,4,5,6,7,8,9,10,11")]   // eleven
    [InlineData("METER,1,2,3,4,5,6,7,8,9,101")]     // a bar out of range
    [InlineData("METER")]
    [InlineData("TEXT,1")]       // TEXT needs its text field, even if empty
    [InlineData("TEXT,5,abc")]
    [InlineData("TEXT,1,AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]   // 65 bytes
    public void A_well_framed_line_with_bad_content_is_rejected(string body)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(body);
        string line = body + "*" + Crc16.Compute(bytes).ToString("X4");
        Assert.False(Codec.TryDecode(Encoding.ASCII.GetBytes(line), out _));
    }

    [Fact]
    public void The_framer_reassembles_lines_split_across_reads()
    {
        var framer = new LineFramer();
        var lines = new List<string>();
        byte[] stream = [.. Codec.Encode(new Level(1, 10)), .. Codec.Encode(new Mute(2, true))];

        // Feed it three bytes at a time.
        for (int i = 0; i < stream.Length; i += 3)
        {
            framer.Feed(stream.AsSpan(i, Math.Min(3, stream.Length - i)), line => lines.Add(Encoding.ASCII.GetString(line)));
        }

        Assert.Equal(2, lines.Count);
        Assert.StartsWith("LVL,1,10*", lines[0]);
        Assert.StartsWith("MUTE,2,1*", lines[1]);
    }

    [Fact]
    public void The_framer_drops_an_overlong_line_and_recovers()
    {
        var framer = new LineFramer();
        var lines = new List<string>();
        byte[] garbage = Encoding.ASCII.GetBytes(new string('z', 300) + "\n");
        byte[] good = Codec.Encode(new Ping());

        framer.Feed(garbage, line => lines.Add(Encoding.ASCII.GetString(line)));
        framer.Feed(good, line => lines.Add(Encoding.ASCII.GetString(line)));

        Assert.Single(lines);
        Assert.StartsWith("PING*", lines[0]);
    }
}
