using System.Text;
using System.Text.Json.Nodes;
using Faderunner.Core.Lights;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;
using Faderunner.Core.Settings;

namespace Faderunner.Core.Tests;

/// <summary>What is playing, as a display's second line: the engine's part, the matching and the text.</summary>
public class NowPlayingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private sealed class NoAudio : IAudioControl
    {
        public void SetMasterVolume(double volume)
        {
        }

        public void SetMasterMute(bool muted)
        {
        }

        public void SetMicVolume(double volume)
        {
        }

        public void SetMicMute(bool muted)
        {
        }

        public void SetAppVolume(string key, double volume)
        {
        }

        public void SetAppMute(string key, bool muted)
        {
        }
    }

    private sealed class FakeLink : IDeviceLink
    {
        public List<Message> Sent { get; } = [];

        public void Send(Message message) => Sent.Add(message);

        public void Reset()
        {
        }
    }

    /// <summary>Master at 50 %, Firefox on fader 1 at 80 %, the device connected and told everything.</summary>
    private sealed class Rig
    {
        public FakeLink Link { get; } = new();

        public MixerEngine Engine { get; }

        public Rig()
        {
            Engine = new MixerEngine(new NoAudio(), Link, new SlotAllocator());
            Engine.OnAudio(new MasterChanged(0.5, false, "Speakers"), T0);
            Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, false, true), T0);
            Connect();
        }

        public void Connect()
        {
            Engine.OnLinkOpened(T0);
            Engine.OnDevice(new DeviceHello(ProtocolConstants.Version, "test", 5), T0);
            Link.Sent.Clear();
        }

        public void Media(params MediaSession[] sessions) => Engine.OnMedia(sessions, T0);

        /// <summary>Asserts exactly these messages went to the device since the last check.</summary>
        public void ExpectSent(params Message[] expected)
        {
            Message[] actual = Link.Sent.ToArray();
            Link.Sent.Clear();
            Assert.Equal<Message>(expected, actual);
        }
    }

    private static MediaSession Firefox(string artist, string title, bool playing = true) =>
        new("308046B0AF4A39CB", ["firefox.exe"], playing, true, artist, title);

    // ---- The engine -----------------------------------------------------------------

    [Fact]
    public void A_track_is_sent_as_the_second_line_of_its_programs_fader()
    {
        var rig = new Rig();
        rig.Media(Firefox("Mira Solano", "Low Tide"));
        rig.ExpectSent(new SecondLine(1, "Mira Solano - Low Tide"));
        Assert.Equal("Mira Solano - Low Tide", rig.Engine.Snapshot().Faders[1].Text);
    }

    [Fact]
    public void The_line_is_sent_when_it_changes_and_not_when_it_is_the_same()
    {
        var rig = new Rig();
        rig.Media(Firefox("Mira Solano", "Low Tide"));
        rig.ExpectSent(new SecondLine(1, "Mira Solano - Low Tide"));

        rig.Media(Firefox("Mira Solano", "Low Tide"));
        rig.ExpectSent();

        rig.Media(Firefox("Mira Solano", "Paper Lanterns"));
        rig.ExpectSent(new SecondLine(1, "Mira Solano - Paper Lanterns"));
    }

    [Fact]
    public void The_line_is_sent_again_after_a_slot_because_a_slot_clears_it_on_the_board()
    {
        var rig = new Rig();
        rig.Media(Firefox("Mira Solano", "Low Tide"));
        rig.Link.Sent.Clear();

        // A new name for the program is a new SLOT.
        rig.Engine.Configure(new MixerSettings { Names = new Dictionary<string, string> { ["firefox.exe"] = "Browser" } }, T0);
        rig.ExpectSent(
            new Slot(1, true, 800, false, "Browser", SlotKind.Program),
            new SecondLine(1, "Mira Solano - Low Tide"));
        // As it goes to the board: the kind, a program's, is the field before the name.
        Assert.StartsWith(
            "SLOT,1,1,800,0,0,Browser*",
            Encoding.ASCII.GetString(Codec.Encode(new Slot(1, true, 800, false, "Browser", SlotKind.Program))));
    }

    [Fact]
    public void A_slot_sent_because_only_the_kind_changed_is_followed_by_the_line_again()
    {
        // Fader 4 holds the output, which the settings call what they call Firefox. Then
        // the settings keep Firefox on that fader: the board is told the same name with
        // another kind, and that SLOT clears the line like any other.
        var names = new Dictionary<string, string> { [SourceIds.Output] = "Web", ["firefox.exe"] = "Web" };
        var rig = new Rig();
        rig.Media(Firefox("Mira Solano", "Low Tide"));
        rig.Engine.Configure(
            new MixerSettings { Names = names, Faders = new Dictionary<int, string> { [4] = SourceIds.Output } }, T0);
        Assert.Contains(new Slot(4, true, 500, false, "Web", SlotKind.Output), rig.Link.Sent);
        rig.Link.Sent.Clear();

        rig.Engine.Configure(new MixerSettings { Names = names, Pins = new Dictionary<string, int> { ["firefox.exe"] = 4 } }, T0);
        Message[] toFader4 = rig.Link.Sent.Where(m => m is Slot { Channel: 4 } or SecondLine { Channel: 4 }).ToArray();
        Assert.Equal<Message>(
            [new Slot(4, true, 800, false, "Web", SlotKind.Program), new SecondLine(4, "Mira Solano - Low Tide")],
            toFader4);
    }

    [Fact]
    public void The_line_is_sent_again_after_a_reconnect()
    {
        var rig = new Rig();
        rig.Media(Firefox("Mira Solano", "Low Tide"));
        rig.Engine.OnLinkClosed();
        rig.Link.Sent.Clear();

        rig.Engine.OnLinkOpened(T0);
        rig.Engine.OnDevice(new DeviceHello(ProtocolConstants.Version, "test", 5), T0);
        rig.ExpectSent(
            new Hello(ProtocolConstants.Version),
            new Slot(0, true, 500, false, "Speakers", SlotKind.Output),
            new Slot(1, true, 800, false, "Firefox", SlotKind.Program),
            new SecondLine(1, "Mira Solano - Low Tide"),
            new Slot(2, false, 0, false, ""),
            new Slot(3, false, 0, false, ""),
            new Slot(4, false, 0, false, ""));
    }

    [Fact]
    public void A_track_that_came_while_no_board_was_there_is_sent_when_one_connects()
    {
        var rig = new Rig();
        rig.Engine.OnLinkClosed();
        rig.Media(Firefox("Mira Solano", "Low Tide"));
        rig.ExpectSent();

        rig.Connect();
        Assert.Equal("Mira Solano - Low Tide", rig.Engine.Snapshot().Faders[1].Text);
        rig.Media(Firefox("Mira Solano", "Paper Lanterns"));
        rig.ExpectSent(new SecondLine(1, "Mira Solano - Paper Lanterns"));
    }

    [Theory]
    [InlineData(false)] // paused or stopped
    [InlineData(true)]  // gone
    public void The_line_is_cleared_when_playback_stops(bool gone)
    {
        var rig = new Rig();
        rig.Media(Firefox("Mira Solano", "Low Tide"));
        rig.Link.Sent.Clear();

        rig.Media(gone ? [] : [Firefox("Mira Solano", "Low Tide", playing: false)]);
        rig.ExpectSent(new SecondLine(1, ""));
        Assert.Equal("", rig.Engine.Snapshot().Faders[1].Text);
    }

    [Fact]
    public void The_line_goes_when_the_fader_changes_hands_and_the_new_program_gets_its_own()
    {
        var rig = new Rig();
        rig.Engine.OnAudio(new AppChanged("spotify.exe", "Spotify", 0.6, false, true), T0);
        rig.Media(
            Firefox("Mira Solano", "Low Tide"),
            new MediaSession("Spotify.exe", ["spotify.exe"], true, false, "Otto Brandt", "Night Shift"));
        rig.ExpectSent(
            new Slot(2, true, 600, false, "Spotify"),
            new SecondLine(1, "Mira Solano - Low Tide"),
            new SecondLine(2, "Otto Brandt - Night Shift"));

        // Firefox closes. Its fader is empty: the SLOT clears the line, and nothing follows it.
        rig.Engine.OnAudio(new AppRemoved("firefox.exe"), T0);
        rig.ExpectSent(new Slot(1, false, 0, false, ""));

        // Spotify is moved onto fader 1: the line goes with it, after the SLOT.
        Assert.True(rig.Engine.PutOnFader("spotify.exe", 1, T0));
        rig.ExpectSent(
            new Slot(1, true, 600, false, "Spotify"),
            new SecondLine(1, "Otto Brandt - Night Shift"),
            new Slot(2, false, 0, false, ""));
    }

    [Fact]
    public void A_fader_taken_by_a_program_that_plays_nothing_is_cleared_even_with_no_slot()
    {
        // Two programs that the settings give one name: the board sees no new SLOT, so the
        // line has to be cleared by itself.
        var rig = new Rig();
        rig.Engine.Configure(
            new MixerSettings { Names = new Dictionary<string, string> { ["firefox.exe"] = "Web", ["chrome.exe"] = "Web" } }, T0);
        rig.Engine.OnAudio(new AppChanged("chrome.exe", "Chrome", 0.8, false, true), T0);
        rig.Media(Firefox("Mira Solano", "Low Tide"));
        rig.Link.Sent.Clear();

        Assert.True(rig.Engine.PutOnFader("chrome.exe", 1, T0));
        Assert.Contains(new SecondLine(1, ""), rig.Link.Sent);
        Assert.DoesNotContain(rig.Link.Sent, m => m is Slot { Channel: 1 });
    }

    [Fact]
    public void Nothing_is_sent_with_the_setting_off()
    {
        var rig = new Rig();
        rig.Engine.Configure(new MixerSettings { NowPlaying = false }, T0);
        rig.Link.Sent.Clear();

        rig.Media(Firefox("Mira Solano", "Low Tide"));
        rig.ExpectSent();
        Assert.Equal("", rig.Engine.Snapshot().Faders[1].Text);

        rig.Connect();
        Assert.DoesNotContain(rig.Link.Sent, m => m is SecondLine);
    }

    [Fact]
    public void Switching_the_setting_off_clears_a_line_and_switching_it_on_sends_it()
    {
        var rig = new Rig();
        rig.Media(Firefox("Mira Solano", "Low Tide"));
        rig.Link.Sent.Clear();

        rig.Engine.Configure(new MixerSettings { NowPlaying = false }, T0);
        rig.ExpectSent(new SecondLine(1, ""));

        rig.Engine.Configure(new MixerSettings(), T0);
        rig.ExpectSent(new SecondLine(1, "Mira Solano - Low Tide"));
    }

    [Fact]
    public void A_program_with_no_fader_shows_nothing_until_it_has_one()
    {
        var rig = new Rig();
        rig.Media(new MediaSession("Spotify.exe", ["spotify.exe"], true, true, "Otto Brandt", "Night Shift"));
        rig.ExpectSent();

        rig.Engine.OnAudio(new AppChanged("spotify.exe", "Spotify", 0.6, false, true), T0);
        rig.ExpectSent(
            new Slot(2, true, 600, false, "Spotify"),
            new SecondLine(2, "Otto Brandt - Night Shift"));
    }

    [Fact]
    public void The_master_and_a_fader_given_the_output_show_no_track()
    {
        // Nothing can name them as its program, whatever a session says.
        var rig = new Rig();
        rig.Engine.Configure(new MixerSettings { Faders = new Dictionary<int, string> { [4] = SourceIds.Output } }, T0);
        rig.Link.Sent.Clear();

        rig.Media(new MediaSession("output", [SourceIds.Output, "speakers"], true, true, "Mira Solano", "Low Tide"));
        rig.ExpectSent();
        Assert.All(rig.Engine.Snapshot().Faders, fader => Assert.Equal("", fader.Text));
    }

    [Fact]
    public void A_fader_given_a_light_shows_no_track()
    {
        // A light plays nothing, whatever a session says: even one that names the light.
        var rig = new Rig();
        Light(rig, 4);
        rig.Link.Sent.Clear();

        rig.Media(
            Firefox("Mira Solano", "Low Tide"),
            new MediaSession(Desk, [Desk, "Desk"], true, false, "Otto Brandt", "Night Shift"));
        rig.ExpectSent(new SecondLine(1, "Mira Solano - Low Tide"));
        Assert.Equal("", rig.Engine.Snapshot().Faders[4].Text);

        // Nor after a reconnect, when every fader is told again.
        rig.Engine.OnLinkClosed();
        rig.Connect();
        rig.Engine.OnDevice(new DeviceHello(ProtocolConstants.Version, "test", 5), T0);
        Assert.Contains(rig.Link.Sent, m => m is Slot { Channel: 4, Assigned: true, Name: "Desk" });
        Assert.Equal([new SecondLine(1, "Mira Solano - Low Tide")], rig.Link.Sent.OfType<SecondLine>());
    }

    [Fact]
    public void A_light_that_takes_a_programs_fader_does_not_keep_its_track()
    {
        var rig = new Rig();
        Assert.True(rig.Engine.PutOnFader("firefox.exe", 4, T0));
        rig.Media(Firefox("Mira Solano", "Low Tide"));
        Assert.Equal("Mira Solano - Low Tide", rig.Engine.Snapshot().Faders[4].Text);
        rig.Link.Sent.Clear();

        // The fader is given the light. Its SLOT clears the line on the board, and nothing
        // puts one back; the program's line goes with the program, if it finds a fader.
        Light(rig, 4);
        MixerSnapshot now = rig.Engine.Snapshot();
        Assert.Equal(SlotKind.Light, now.Faders[4].Kind);
        Assert.Equal("", now.Faders[4].Text);
        int light = rig.Link.Sent.FindLastIndex(m => m is Slot { Channel: 4 });
        Assert.True(rig.Link.Sent[light] is Slot { Assigned: true, Name: "Desk" });
        Assert.DoesNotContain(rig.Link.Sent.Skip(light), m => m is SecondLine { Channel: 4 });
        Assert.DoesNotContain(rig.Link.Sent, m => m is SecondLine { Channel: 4, Text.Length: > 0 });
        FaderView firefox = Assert.Single(now.Faders, fader => fader.SourceId == "firefox.exe");
        Assert.Equal("Mira Solano - Low Tide", firefox.Text);
        Assert.Contains(new SecondLine(firefox.Channel, "Mira Solano - Low Tide"), rig.Link.Sent);
    }

    private const string Desk = "light.desk";

    /// <summary>Gives a fader Home Assistant's desk light, lit at half.</summary>
    private static void Light(Rig rig, int fader)
    {
        var home = new HomeAssistantLights((_, _) => { });
        home.Added += rig.Engine.AddSource;
        rig.Engine.Configure(new MixerSettings { Faders = new Dictionary<int, string> { [fader] = Desk } }, T0);
        home.OnConnected(T0);
        home.OnMessage(
            HomeAssistantLights.ListTopic,
            Encoding.UTF8.GetBytes("""{"lights":[{"id":"light.desk","name":"Desk","area":"Loft","on":true,"brightness":128,"dimmable":true}]}"""),
            T0);
        Assert.Equal(SlotKind.Light, rig.Engine.GetChannel(fader).Kind);
    }

    // ---- Which session is whose -----------------------------------------------------

    [Fact]
    public void A_session_that_is_not_playing_gives_no_line()
    {
        Assert.Empty(NowPlaying.Lines([Firefox("Mira Solano", "Low Tide", playing: false)]));
    }

    [Fact]
    public void A_session_gives_its_line_to_every_executable_under_its_id()
    {
        // A packaged app and its helper share an ID; the sound may come from either.
        IReadOnlyDictionary<string, string> lines = NowPlaying.Lines(
            [new MediaSession("Player_abc123!App", ["player.exe", "msedgewebview2.exe"], true, true, "", "Harbour Lights")]);
        Assert.Equal("Harbour Lights", lines["player.exe"]);
        Assert.Equal("Harbour Lights", lines["MSEdgeWebView2.exe"]);
    }

    [Fact]
    public void Of_a_programs_sessions_the_playing_one_is_shown_and_the_current_one_first()
    {
        MediaSession paused = new("A", ["firefox.exe"], false, true, "", "Paused and current");
        MediaSession first = new("B", ["firefox.exe"], true, false, "", "Playing, listed first");
        MediaSession current = new("C", ["firefox.exe"], true, true, "", "Playing and current");

        Assert.Equal("Playing, listed first", NowPlaying.Lines([paused, first])["firefox.exe"]);
        Assert.Equal("Playing and current", NowPlaying.Lines([first, current])["firefox.exe"]);
    }

    [Fact]
    public void A_session_whose_program_was_not_found_gives_no_line()
    {
        Assert.Empty(NowPlaying.Lines([new MediaSession("com.example.unknown", [], true, true, "Mira Solano", "Low Tide")]));
    }

    // ---- The line -------------------------------------------------------------------

    [Theory]
    [InlineData("Mira Solano", "Low Tide", "Mira Solano - Low Tide")]
    [InlineData("", "Low Tide", "Low Tide")]
    [InlineData("Mira Solano", "", "Mira Solano")]
    [InlineData("  ", " Low Tide ", "Low Tide")]
    [InlineData("", "", "")]
    [InlineData(null, null, "")]
    public void The_line_is_artist_and_title_or_the_one_there_is(string? artist, string? title, string line)
    {
        Assert.Equal(line, NowPlaying.Line(artist, title));
    }

    [Fact]
    public void A_line_too_long_for_the_protocol_is_cut_and_ends_in_an_ellipsis()
    {
        string line = NowPlaying.Line("Mira Solano", "Rain on Sector Nine, Parts One to Seven (live at the Substation, the late set)");
        Assert.Equal("Mira Solano - Rain on Sector Nine, Parts One to Seven (live a\u2026", line);
        Assert.Equal(ProtocolConstants.MaxSecondLineBytes, Encoding.UTF8.GetByteCount(line));
        // It goes through the codec as it is.
        Assert.Equal(line, Codec.CleanSecondLine(line));
    }

    [Fact]
    public void A_long_artist_gives_way_so_that_the_title_keeps_most_of_the_line()
    {
        string line = NowPlaying.Line(
            "The Halden Municipal Orchestra and Chorus", "Slow Train to Halden, for strings and tape");
        Assert.Equal("The Halden Municipal\u2026 - Slow Train to Halden, for strings a\u2026", line);
        Assert.True(Encoding.UTF8.GetByteCount(line) <= ProtocolConstants.MaxSecondLineBytes);
    }

    [Fact]
    public void A_cut_never_splits_a_character()
    {
        string line = NowPlaying.Line("", new string('\u00e9', 40));   // 80 bytes of é
        Assert.Equal(new string('\u00e9', 30) + "\u2026", line);
        Assert.True(Encoding.UTF8.GetByteCount(line) <= ProtocolConstants.MaxSecondLineBytes);
    }

    // ---- What the displays can draw -------------------------------------------------

    [Theory]
    [InlineData("Sigur R\u00f3s", "Sigur R\u00f3s")]                           // U+00C0 to U+00FF: the displays have them
    [InlineData("Bjo\u0308rk", "Bj\u00f6rk")]                                   // an accent that came apart is put back
    [InlineData("Dvo\u0159\u00e1k", "Dvor\u00e1k")]                             // no r with a caron: the r
    [InlineData("\u0141\u00f3d\u017a", "L\u00f3dz")]                            // a letter Unicode does not take apart
    [InlineData("\u201cIt\u2019s\u201d \u2013 so\u2014so", "\"It's\" - so-so")] // quotes and dashes: the plain ones, in fewer bytes
    [InlineData("Wait\u2026", "Wait\u2026")]                                    // the displays have an ellipsis
    [InlineData("\uff21\uff22\uff23 \ufb01ne", "ABC fine")]                     // full width, a ligature
    [InlineData("Tab\there\r\nnow", "Tab here now")]
    [InlineData("  Low   Tide  ", "Low Tide")]
    [InlineData("( )", "( )")]
    [InlineData("?", "?")]
    public void Text_is_turned_into_what_the_displays_draw(string text, string plain)
    {
        Assert.Equal(plain, DisplayText.Plain(text));
    }

    [Theory]
    [InlineData("Spring of Life (\u6625\u306e\u6b4c)", "Spring of Life (?)")]   // a word in another script: one question mark
    [InlineData("Live in \u6771\u4eac \u90fd 2019", "Live in ? ? 2019")]
    [InlineData("Low Tide \u2665 \ud83c\udfb5", "Low Tide")]                    // symbols and emoji are left out
    [InlineData("\u00a1Hola!", "Hola!")]
    public void What_the_displays_cannot_draw_is_marked_or_left_out(string text, string plain)
    {
        Assert.Equal(plain, DisplayText.Plain(text));
    }

    [Theory]
    [InlineData("\u5742\u672c\u9f8d\u4e00")]                                    // nothing left to read
    [InlineData("\u0410\u043b\u043b\u0430 \u041f\u0443\u0433\u0430\u0447\u0451\u0432\u0430")]
    [InlineData("\ud83c\udfb5")]
    [InlineData("")]
    [InlineData(null)]
    public void Text_with_nothing_the_displays_can_draw_is_empty(string? text)
    {
        Assert.Equal("", DisplayText.Plain(text));
    }

    [Fact]
    public void A_part_the_displays_cannot_draw_is_dropped_from_the_line()
    {
        Assert.Equal("Merry Christmas Mr. Lawrence", NowPlaying.Line("\u5742\u672c\u9f8d\u4e00", "Merry Christmas Mr. Lawrence"));
        Assert.Equal("Mira Solano", NowPlaying.Line("Mira Solano", "\u6625\u306e\u6b4c"));
        Assert.Equal("", NowPlaying.Line("\u5742\u672c\u9f8d\u4e00", "\u6625\u306e\u6b4c"));
    }

    [Fact]
    public void Every_character_of_a_line_is_one_the_displays_draw()
    {
        string line = NowPlaying.Line(
            "\u00c5sa \u0160\u0165astn\u00e1 & the \u300c\u5149\u300d Trio\u2122", "N\u00b0 5 \u2014 \u201cLa Mer\u201d (\u00bd speed) \u266b");
        Assert.All(line.EnumerateRunes(), rune => Assert.True(
            rune.Value is (>= 0x20 and <= 0x7E) or (>= 0xC0 and <= 0xFF) or 0x2026,
            $"U+{rune.Value:X4} in \"{line}\""));
    }

    // ---- The setting ----------------------------------------------------------------

    [Fact]
    public void The_setting_is_on_unless_the_file_says_otherwise_and_is_written_when_changed()
    {
        string folder = Directory.CreateTempSubdirectory("faderunner-test").FullName;
        try
        {
            string path = Path.Combine(folder, "config.json");
            File.WriteAllText(path, """{ "meters": false }""");
            var file = new SettingsFile(path);
            Assert.True(file.Load().NowPlaying);
            Assert.True(file.Current.ToMixer().NowPlaying);

            Assert.True(file.Update(s => s with { NowPlaying = false }));
            JsonNode root = JsonNode.Parse(File.ReadAllText(path))!;
            Assert.False((bool)root["nowPlaying"]!);
            Assert.False((bool)root["meters"]!);

            var again = new SettingsFile(path);
            Assert.False(again.Load().NowPlaying);
            Assert.False(again.Current.ToMixer().NowPlaying);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
