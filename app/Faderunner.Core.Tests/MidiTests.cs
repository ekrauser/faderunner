using System.Text;
using Faderunner.Core.Midi;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Tests;

/// <summary>
/// The MIDI modes from the board's lines inward. Byte strings marked "the manual's" are the
/// examples printed in Apple's "Logic 7 Dedicated Control Surface Support" (2004), Appendix B.
/// </summary>
public class MidiTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    private static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", string.Empty));

    private static string Text(byte[] bytes) => Convert.ToHexString(bytes);

    private sealed class NoAudio : IAudioControl
    {
        public void SetMasterVolume(double volume) => throw new InvalidOperationException("The mixer is not on.");

        public void SetMasterMute(bool muted) => throw new InvalidOperationException("The mixer is not on.");

        public void SetMicVolume(double volume) => throw new InvalidOperationException("The mixer is not on.");

        public void SetMicMute(bool muted) => throw new InvalidOperationException("The mixer is not on.");

        public void SetAppVolume(string key, double volume) => throw new InvalidOperationException("The mixer is not on.");

        public void SetAppMute(string key, bool muted) => throw new InvalidOperationException("The mixer is not on.");
    }

    /// <summary>The engine with both modes, and a board whose MIDI goes through the encoder and the decoder.</summary>
    private sealed class Rig : IDeviceLink
    {
        public Rig(bool connect = true)
        {
            Engine = new MixerEngine(new NoAudio(), this, new SlotAllocator());
            Midi = new MidiModes(Engine);
            Engine.OnAudio(new MasterChanged(0.5, false, "Speakers"), T0);
            Engine.OnAudio(new AppChanged("a.exe", "A", 0.8, false, true), T0);
            if (connect)
            {
                Connect();
            }
        }

        public MixerEngine Engine { get; }

        public MidiModes Midi { get; }

        public PretendProgram? Program { get; set; }

        public DateTimeOffset Now { get; private set; } = T0;

        public List<Message> Sent { get; } = [];

        /// <summary>What went to the program, a line to a string.</summary>
        public List<string> ToProgram { get; } = [];

        public void Connect(int protocol = ProtocolConstants.Version)
        {
            Engine.OnLinkOpened(Now);
            Engine.OnDevice(new DeviceHello(protocol, "test", 5), Now);
        }

        public void Send(Message message)
        {
            byte[] line = Codec.Encode(message);
            Assert.True(Codec.TryDecode(line.AsSpan(0, line.Length - 1), out Message? decoded));
            Sent.Add(decoded!);
            if (decoded is MidiBytes midi)
            {
                ToProgram.Add(Text(midi.Bytes.ToArray()));
                Program?.Receive(midi.Bytes.ToArray());
            }
        }

        public void Reset()
        {
        }

        public void Says(string hex) => Says(Hex(hex));

        /// <summary>Bytes from the program, cut as the board cuts them.</summary>
        public void Says(byte[] bytes, int cut = ProtocolConstants.MaxMidiBytes)
        {
            foreach (byte[] part in bytes.Chunk(cut))
            {
                Engine.OnDevice(new MidiBytes(part), Now);
            }
        }

        public void Later(double milliseconds)
        {
            Now += TimeSpan.FromMilliseconds(milliseconds);
            Engine.OnDevice(new Pong(), Now);
            Engine.Tick(Now);
            Midi.Tick(Now);
        }

        public void Press(int channel, bool hold = false)
        {
            Engine.OnDevice(new Button(channel, true), Now);
            if (hold)
            {
                Later(MixerEngine.LongPress.TotalMilliseconds + 1);
            }
            Engine.OnDevice(new Button(channel, false), Now);
        }

        public void On(Message message) => Engine.OnDevice(message, Now);

        /// <summary>In the DAW mode, with the pretend program's whole mix on the surface.</summary>
        public static Rig WithProgram(int cut = ProtocolConstants.MaxMidiBytes)
        {
            var rig = new Rig();
            rig.Program = new PretendProgram(bytes => rig.Says(bytes, cut));
            rig.Program.WriteAll();
            Assert.True(rig.Engine.SetMode("daw", T0));
            rig.Later(100);
            rig.Sent.Clear();
            rig.ToProgram.Clear();
            return rig;
        }

        public string[] Names => Enumerable.Range(0, 5).Select(ch => Engine.GetChannel(ch).Name).ToArray();
    }

    // ---- The byte stream ------------------------------------------------------------

    [Theory]
    [InlineData("E0 40 55", "E04055")]                                                   // the manual's: a fader
    [InlineData("90 0F 7F 90 0F 00", "900F7F 900F00")]                                   // the manual's: SOLO of channel 8
    [InlineData("B0 40 30 41 31", "B04030 B04131")]                                      // the manual's: running status
    [InlineData("B0 4B 10 4A 4E", "B04B10 B04A4E")]                                      // the manual's
    [InlineData("F0 00 00 66 10 12 00 48 65 6C 6C 6F F7", "F0000066101200" + "48656C6C6FF7")] // the manual's: "Hello"
    [InlineData("D0 0C 1A 7E", "D00C D01A D07E")]                                        // one data byte each
    [InlineData("F0 00 F8 01 F7", "F00001F7")]                                           // clock in the middle of a SysEx
    [InlineData("90 10 FE 7F", "90107F")]                                                // and of a note
    [InlineData("40 41 90 10 7F", "90107F")]                                             // data with no status first
    [InlineData("F0 01 02 90 10 7F", "90107F")]                                          // a SysEx cut off
    [InlineData("90 10 7F F0 01 F7 11 7F", "90107F F001F7")]                             // a SysEx ends running status
    [InlineData("90 10 F1 20 11 7F E0 00 40", "E00040")]                                 // and so does a system message
    public void The_reader_finds_each_message_however_the_bytes_are_cut(string stream, string messages)
    {
        byte[] bytes = Hex(stream);
        for (int cut = 1; cut <= bytes.Length; cut++)
        {
            var reader = new MidiReader();
            Assert.Equal(messages, string.Join(" ", bytes.Chunk(cut).SelectMany(part => reader.Read(part).ToArray()).Select(Text)));
        }
    }

    [Fact]
    public void A_sysex_with_no_end_is_not_kept_for_ever_and_the_next_message_is_found()
    {
        var reader = new MidiReader();
        Assert.Empty(reader.Read([0xF0, .. new byte[100_000], 0xF7]));
        Assert.Equal([Hex("90107F")], reader.Read(Hex("90 10 7F")));
        Assert.Single(reader.Read([0xF0, .. new byte[MidiReader.MaxSysEx - 2], 0xF7]));
        Assert.Empty(reader.Read([0xF0, .. new byte[MidiReader.MaxSysEx - 1], 0xF7]));
    }

    // ---- The Mackie Control ---------------------------------------------------------

    [Fact]
    public void The_manuals_hello_is_the_first_strips_name()
    {
        foreach (string model in new[] { "10", "14" })
        {
            var rig = new Rig();
            rig.Says($"F0 00 00 66 {model} 12 00 48 65 6C 6C 6F F7");
            rig.Engine.SetMode("daw", T0);
            Assert.Equal(["Master", "Hello", "", "", ""], rig.Names);
        }
        var other = new Rig();
        other.Says("F0 00 00 66 15 12 00 48 65 6C 6C 6F F7"); // an extender's
        Assert.False(other.Midi.Snapshot().ProgramHeard);
    }

    [Fact]
    public void The_manuals_fader_and_the_mute_lights_of_its_table_are_shown()
    {
        var rig = new Rig();
        rig.Says("F0 00 00 66 10 12 00 48 65 6C 6C 6F F7 E0 40 55 90 10 7F");
        rig.Engine.SetMode("daw", T0);
        ChannelSnapshot strip = rig.Engine.GetChannel(1);
        Assert.Equal((int)Math.Round(((0x55 << 7) + 0x40) * 1000 / 16383.0), strip.Level);
        Assert.Equal(SlotKind.Track, strip.Kind);
        Assert.True(strip.Muted);
        rig.Says("90 10 00");
        Assert.False(rig.Engine.GetChannel(1).Muted);
        rig.Says("90 08 7F"); // the manual's: SOLO's light, which no fader has
        Assert.False(rig.Engine.GetChannel(1).Muted);
    }

    [Fact]
    public void Text_runs_on_into_the_lower_row_and_the_time_code_is_no_name()
    {
        var rig = new Rig();
        // From the last cell of the upper row on: strip 8's name, then strip 1's value.
        rig.Says([0xF0, 0, 0, 0x66, 0x10, 0x12, 0x31, .. Encoding.ASCII.GetBytes("Last   -3.0dB"), 0xF7]);
        rig.Says([0xF0, 0, 0, 0x66, 0x10, 0x12, 0x00, .. Encoding.ASCII.GetBytes("Kick"), 0xF7]);
        rig.Says("F0 00 00 66 10 10 36 32 31 71 30 72 30 79 30 31 F7"); // the manual's
        rig.Engine.SetMode("daw", T0);
        Assert.Equal("Kick", rig.Engine.GetChannel(1).Name);
        Assert.Equal("-3.0dB", rig.Engine.Snapshot().Faders[1].Text);
        Assert.Contains(new SecondLine(1, "-3.0dB"), rig.Sent);
        rig.Says([0xF0, 0, 0, 0x66, 0x10, 0x12, 0x6F, 0x41, 0x42, 0x43, 0xF7]); // over the end
        Assert.Equal("Kick", rig.Engine.GetChannel(1).Name);
    }

    [Fact]
    public void Every_level_of_the_board_comes_back_as_itself()
    {
        for (int level = 0; level <= ProtocolConstants.MaxLevel; level++)
        {
            (byte low, byte high) = MackieSurface.ToWire(ProtocolConstants.ToVolume(level));
            Assert.True(low < 0x80 && high < 0x80);
            Assert.Equal(level, ProtocolConstants.ToLevel(MackieSurface.ToVolume(low, high)));
        }
        Assert.Equal(((byte)0, (byte)0), MackieSurface.ToWire(0));
        Assert.Equal(((byte)0x7F, (byte)0x7F), MackieSurface.ToWire(1));
    }

    [Theory]
    [InlineData(42)]
    [InlineData(5)]
    [InlineData(1)]
    public void A_programs_mix_is_on_the_faders_however_its_bytes_are_cut(int cut)
    {
        Rig rig = Rig.WithProgram(cut);
        Assert.Equal(["Master", "Drums", "Bass", "Rhythm", "Lead"], rig.Names);
        Assert.Equal([750, 740, 660, 580, 620], Enumerable.Range(0, 5).Select(ch => rig.Engine.GetChannel(ch).Level));
        Assert.Equal(PretendProgram.Decibels(0.74), rig.Engine.Snapshot().Faders[1].Text);
        Assert.Equal(string.Empty, rig.Engine.Snapshot().Faders[0].Text);
    }

    [Fact]
    public void A_hand_is_a_touch_then_places_then_a_let_go()
    {
        Rig rig = Rig.WithProgram();
        rig.On(new Touch(2, true));
        rig.On(new Position(2, 1000));
        rig.On(new Position(2, 0));
        rig.On(new Touch(2, false));
        Assert.Equal(["90697F", "E17F7F", "E10000", "906900"], rig.ToProgram);
        rig.ToProgram.Clear();
        rig.On(new Touch(0, true));
        rig.On(new Position(0, 500));
        rig.On(new Touch(0, false));
        Assert.Equal(["90707F", "E8" + "0040", "907000"], rig.ToProgram);
        Assert.Equal(0.5, rig.Program!.Master.Level, 3);
    }

    [Fact]
    public void A_programs_move_never_reaches_a_fader_that_is_held_and_an_older_one_not_just_after()
    {
        Rig rig = Rig.WithProgram();
        rig.On(new Touch(1, true));
        rig.On(new Position(1, 300));
        rig.Sent.Clear();
        rig.Says("E0 00 60");
        rig.Later(100);
        Assert.DoesNotContain(rig.Sent, m => m is Level);
        rig.On(new Position(1, 300));
        rig.On(new Touch(1, false));
        Assert.Equal(300, rig.Engine.GetChannel(1).Level);
        rig.Says("E0 00 10"); // on its way before the program heard of the hand
        Assert.DoesNotContain(rig.Sent, m => m is Level { Value: not 300 });
        rig.Later(1000);
        rig.Says("E0 00 40");
        rig.Later(100);
        Assert.Contains(new Level(1, 500), rig.Sent);
    }

    [Fact]
    public void A_mute_is_pressed_and_let_go_and_the_programs_light_is_what_shows()
    {
        Rig rig = Rig.WithProgram();
        rig.Press(3);
        Assert.Equal(["90127F901200"], rig.ToProgram);
        Assert.True(rig.Program!.Tracks[2].Muted);
        Assert.True(rig.Engine.GetChannel(3).Muted);

        rig.Program = null; // a program that does not answer
        rig.Press(4);
        Assert.False(rig.Engine.GetChannel(4).Muted);
        rig.ToProgram.Clear();
        rig.Press(4, hold: true);
        Assert.Empty(rig.ToProgram);
    }

    [Fact]
    public void The_masters_button_steps_four_tracks_on_and_held_four_back()
    {
        Rig rig = Rig.WithProgram();
        rig.Press(0);
        Assert.Equal(string.Concat(Enumerable.Repeat("90317F903100", 4)), Assert.Single(rig.ToProgram));
        Assert.Equal(["Master", "Keys", "Vocals", "Backing", "Strings"], rig.Names);
        rig.Press(0);
        Assert.Equal(["Master", "Room", "Reverb", "Delay", "Click"], rig.Names);
        rig.Later(1000);
        rig.ToProgram.Clear();
        rig.Press(0, hold: true);
        Assert.Equal(string.Concat(Enumerable.Repeat("90307F903000", 4)), Assert.Single(rig.ToProgram));
        Assert.Equal(["Master", "Keys", "Vocals", "Backing", "Strings"], rig.Names);
        Assert.False(rig.Engine.MasterIsMic);
    }

    [Fact]
    public void A_hand_that_was_on_a_fader_when_the_tracks_changed_has_to_touch_it_again()
    {
        Rig rig = Rig.WithProgram();
        rig.On(new Touch(1, true));
        rig.On(new Position(1, 700));
        rig.Press(0);
        Assert.Equal("906800", rig.ToProgram[^1]);
        double keys = rig.Program!.Tracks[4].Level;
        rig.On(new Position(1, 100));
        Assert.Equal(keys, rig.Program.Tracks[4].Level);
        rig.On(new Touch(1, false));
        rig.On(new Touch(1, true));
        rig.On(new Position(1, 100));
        Assert.Equal(0.1, rig.Program.Tracks[4].Level, 3);
    }

    [Fact]
    public void A_ride_in_the_program_is_passed_on_fifty_times_a_second_and_its_end_always()
    {
        Rig rig = Rig.WithProgram();
        for (int ms = 0; ms < 1000; ms += 2)
        {
            rig.Program!.Automate(0, 0.2 + ms / 2000.0);
            rig.Later(2);
        }
        rig.Program!.Automate(0, 0.123);
        rig.Later(50);
        int levels = rig.Sent.Count(m => m is Level { Channel: 1 });
        Assert.InRange(levels, 40, 52);
        Assert.Equal(new Level(1, 123), rig.Sent.Last(m => m is Level { Channel: 1 }));
    }

    [Fact]
    public void A_meter_jumps_up_and_falls_in_the_manuals_time_and_the_master_has_none()
    {
        Rig rig = Rig.WithProgram();
        int[] Bars()
        {
            rig.Engine.OnMeters(new MeterReading(default, default, new Dictionary<string, StereoPeak>()));
            FaderView[] faders = [.. rig.Engine.Snapshot().Faders];
            Assert.All(faders, f => Assert.Equal(f.MeterLeft, f.MeterRight));
            return [.. faders.Select(f => f.MeterLeft)];
        }
        rig.Says("D0 0C 16"); // strip 1 full, strip 2 half
        Assert.Equal([0, 100, 50, 0, 0], Bars());
        rig.Later(900);
        Assert.Equal([0, 50, 0, 0, 0], Bars());
        rig.Says("D0 03");    // lower than where it has fallen to
        Assert.Equal(50, Bars()[1]);
        rig.Says("D0 0E");    // the overload mark: full
        Assert.Equal(100, Bars()[1]);
        rig.Later(1801);
        Assert.Equal(0, Bars()[1]);
    }

    [Fact]
    public void Outside_its_mode_the_program_is_listened_to_and_sent_nothing()
    {
        var rig = new Rig();
        rig.Program = new PretendProgram(bytes => rig.Says(bytes));
        rig.Program.WriteAll();
        Assert.Equal("Speakers", rig.Names[0]);
        Assert.Equal(["Drums", "Bass", "Rhythm", "Lead"], rig.Midi.Snapshot().Tracks);
        rig.Engine.SetMode("daw", T0);
        rig.On(new Touch(1, true));
        rig.Engine.SetMode(MixerEngine.MixerMode, T0);
        Assert.Equal(["90687F", "906800"], rig.ToProgram); // let go of as the mode is left
        rig.On(new Touch(1, false));
        rig.Later(100);
        Assert.Equal(2, rig.ToProgram.Count);
    }

    [Fact]
    public void A_surface_that_is_reset_or_taken_offline_is_empty()
    {
        foreach (string end in new[] { "F0 00 00 66 14 63 F7", "F0 00 00 66 14 0F 7F F7" })
        {
            Rig rig = Rig.WithProgram();
            rig.Says(end);
            Assert.Equal(["", "", "", "", ""], rig.Names);
        }
        Rig down = Rig.WithProgram();
        down.Press(1);
        down.Says("F0 00 00 66 14 61 F7 F0 00 00 66 14 62 F7");
        down.Later(100);
        Assert.Equal(0, down.Engine.GetChannel(2).Level);
        Assert.False(down.Engine.GetChannel(1).Muted);
    }

    // ---- The five controllers -------------------------------------------------------

    private static Rig WithControls()
    {
        var rig = new Rig();
        rig.Program = new PretendProgram(bytes => rig.Says(bytes));
        rig.Midi.Configure(new MidiSettings().With(0, new MidiControl("Drive", 20, 25)));
        Assert.True(rig.Engine.SetMode("controls", T0));
        rig.Sent.Clear();
        return rig;
    }

    [Fact]
    public void Levers_and_buttons_send_their_controllers_on_channel_16()
    {
        Rig rig = WithControls();
        Assert.Equal(["Control 5", "Drive", "Control 2", "Control 3", "Control 4"], rig.Names);
        Assert.Equal(SlotKind.Controller, rig.Engine.GetChannel(1).Kind);
        rig.On(new Touch(1, true));
        rig.On(new Position(1, 1000));
        rig.On(new Touch(1, false));
        rig.Press(1);
        Assert.True(rig.Engine.GetChannel(1).Muted); // its button is on
        rig.Press(1);
        Assert.False(rig.Engine.GetChannel(1).Muted);
        rig.On(new Touch(0, true));
        rig.On(new Position(0, 500));
        Assert.Equal(["BF147F", "BF197F", "BF1900", "BF1840"], rig.ToProgram);
        Assert.Equal([127, null, null, null, 64], rig.Midi.Snapshot().LastSent);
        rig.Press(2, hold: true);
        rig.Press(0, hold: true);
        Assert.Equal(4, rig.ToProgram.Count);
    }

    [Fact]
    public void A_lever_sends_each_value_once_on_its_way_and_none_while_it_rests_on_an_edge()
    {
        Rig rig = WithControls();
        rig.On(new Touch(3, true));
        for (int level = 0; level <= 1000; level++)
        {
            rig.On(new Position(3, level));
        }
        int[] values = [.. rig.Program!.Learned.Select(m => m.Value)];
        Assert.Equal(values.Distinct(), values);
        Assert.Equal(0, values[0]);
        Assert.Equal(127, values[^1]);
        Assert.InRange(values.Length, 60, 128);

        rig.On(new Position(3, 500));
        int before = rig.Program.Learned.Count;
        for (int i = 0; i < 100; i++)
        {
            rig.On(new Position(3, 500 + i % 2 * 4)); // 63.5 is an edge between two values
        }
        Assert.InRange(rig.Program.Learned.Count - before, 0, 1);
    }

    [Fact]
    public void Other_numbers_and_names_are_taken_up_at_once()
    {
        Rig rig = WithControls();
        rig.Midi.Configure(new MidiSettings { Channel = 1 }.With(0, new MidiControl("Gain", 7, 119)));
        Assert.Equal("Gain", rig.Names[1]);
        rig.On(new Touch(1, true));
        rig.On(new Position(1, 0));
        rig.Press(1);
        Assert.Equal(["B00700", "B0777F"], rig.ToProgram);
    }

    [Fact]
    public void What_a_controller_was_set_to_is_still_there_after_the_mixer_was_on()
    {
        Rig rig = WithControls();
        rig.On(new Touch(1, true));
        rig.On(new Position(1, 420));
        rig.On(new Touch(1, false));
        rig.Engine.SetMode(MixerEngine.MixerMode, T0);
        rig.Engine.SetMode("controls", T0);
        Assert.Equal(420, rig.Engine.GetChannel(1).Level);
        Assert.Single(rig.ToProgram);
    }

    // ---- Whether they can be used ---------------------------------------------------

    [Fact]
    public void Without_a_board_or_with_one_that_has_no_midi_port_the_modes_say_why_and_are_refused()
    {
        var rig = new Rig(connect: false);
        string? Problem(string id) => rig.Engine.Snapshot().Modes.Single(m => m.Id == id).Problem;
        Assert.Null(Problem("mixer"));
        Assert.Contains("No board", Problem("daw"));
        Assert.False(rig.Engine.SetMode("daw", T0));

        rig.Connect(protocol: 3);
        Assert.Contains("no MIDI port", Problem("daw"));
        Assert.Contains("no MIDI port", Problem("controls"));
        Assert.False(rig.Engine.SetMode("controls", T0));
        Assert.Equal(MixerEngine.MixerMode, rig.Engine.Mode);

        rig.Connect(protocol: 5);
        Assert.Contains("newer", Problem("daw"));

        rig.Connect();
        Assert.Null(Problem("daw"));
        Assert.True(rig.Engine.SetMode("daw", T0));
    }

    [Fact]
    public void A_board_that_goes_leaves_the_mode_on_and_its_faders_empty_until_it_is_back()
    {
        Rig rig = Rig.WithProgram();
        rig.Engine.OnLinkClosed();
        Assert.Equal("daw", rig.Engine.Mode);
        Assert.NotNull(rig.Engine.Modes.Single(m => m.Id == "daw").Problem);
        Assert.Equal(["", "", "", "", ""], rig.Names);
        Assert.False(rig.Engine.Move(1, 200, rig.Now));
        Assert.True(rig.Engine.SetMode("daw", rig.Now)); // it is on already
        rig.Connect();
        Assert.Equal(["", "", "", "", ""], rig.Names);   // the program has not written yet
        rig.Program!.WriteAll();
        Assert.Equal("Drums", rig.Names[1]);

        Rig controls = WithControls();
        controls.Engine.OnLinkClosed();
        Assert.Equal("", controls.Names[1]);
        controls.Connect();
        Assert.Equal("Drive", controls.Names[1]);
    }

    [Fact]
    public void The_windows_hand_is_told_to_the_program_as_one_and_let_go_once_it_rests()
    {
        Rig rig = Rig.WithProgram();
        Assert.True(rig.Engine.Move(1, 400, rig.Now));
        Assert.True(rig.Engine.Move(1, 410, rig.Now));
        Assert.Equal(3, rig.ToProgram.Count);
        Assert.Equal("90687F", rig.ToProgram[0]);
        rig.Later(2000);
        Assert.Equal("906800", rig.ToProgram[^1]);
        Assert.Equal(4, rig.ToProgram.Count);
        Assert.Equal(410, rig.Engine.GetChannel(1).Level);
        Assert.True(rig.Engine.ToggleMute(0, rig.Now));
        Assert.Equal("Keys", rig.Names[1]);
        Assert.True(rig.Engine.HoldButton(0, rig.Now));
        Assert.Equal("Drums", rig.Names[1]);
    }
}
