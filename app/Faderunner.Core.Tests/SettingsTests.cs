using System.Text.Json.Nodes;
using Faderunner.Core.Midi;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;
using Faderunner.Core.Settings;

namespace Faderunner.Core.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("faderunner-test").FullName;

    private string FilePath => Path.Combine(folder, "config.json");

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private SettingsFile Holding(string text)
    {
        File.WriteAllText(FilePath, text);
        var file = new SettingsFile(FilePath);
        file.Load();
        return file;
    }

    [Fact]
    public void A_file_from_before_the_window_loads_as_it_did()
    {
        AppSettings s = Holding("""{ "pins": { "Discord.exe": 1 }, "ignore": [ "a.exe" ], "ledBrightness": 60 }""").Current;
        Assert.Equal(1, s.Pins["discord.exe"]);
        Assert.Equal(["a.exe"], s.Ignore);
        Assert.Equal(LedLook.Default with { Brightness = 60 }, s.Led);
        Assert.True(s.Meters);
        Assert.Empty(s.Faders);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "pins": null, "ignore": null, "names": null, "faders": null, "ledMuted": null, "meters": null }""")]
    public void Keys_left_out_or_null_are_the_defaults(string text)
    {
        SettingsFile file = Holding(text);
        Assert.Null(file.Problem);
        Assert.Empty(file.Current.Pins);
        Assert.Equal(LedLook.Default, file.Current.Led);
    }

    [Fact]
    public void The_broker_and_its_login_are_kept_and_no_password_with_them()
    {
        SettingsFile file = Holding("{}");
        Assert.Equal(new HomeSettings(string.Empty, 8883, string.Empty), file.Current.Home);
        Assert.False(file.Current.Home.IsSet);
        Assert.True(file.Update(s => s with { Home = new HomeSettings("broker.example", 8884, "faderunner") }));
        Assert.Equal(
            """{"broker":"broker.example","port":8884,"login":"faderunner"}""",
            JsonNode.Parse(File.ReadAllText(FilePath))!["homeAssistant"]!.ToJsonString());

        var again = new SettingsFile(FilePath);
        Assert.Equal(new HomeSettings("broker.example", 8884, "faderunner"), again.Load().Home);
        Assert.True(again.Current.Home.IsSet);

        // A change leaves alone what the app does not know in it.
        SettingsFile hand = Holding("""{ "homeAssistant": { "broker": " b.example ", "note": "kept" }, "meters": false }""");
        Assert.Equal(new HomeSettings("b.example", 8883, string.Empty), hand.Current.Home);
        Assert.True(hand.Update(s => s with { Home = s.Home with { Login = "me" } }));
        JsonNode written = JsonNode.Parse(File.ReadAllText(FilePath))!["homeAssistant"]!;
        Assert.Equal("kept", written["note"]!.GetValue<string>());
        Assert.Equal("me", written["login"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("""{ "homeAssistant": "broker.example" }""")]
    [InlineData("""{ "homeAssistant": { "port": 70000 } }""")]
    [InlineData("""{ "homeAssistant": { "port": "8883" } }""")]
    [InlineData("""{ "homeAssistant": { "broker": 5 } }""")]
    public void A_broker_that_is_not_written_as_one_is_said(string text)
    {
        SettingsFile file = Holding(text);
        Assert.Equal("\"homeAssistant\" does not hold what it should.", file.Problem);
        Assert.False(file.Current.Home.IsSet);
    }

    [Fact]
    public void Everything_comes_back_as_it_was_written()
    {
        var file = new SettingsFile(Path.Combine(folder, "not", "there", "yet", "config.json"));
        file.Load();
        Assert.True(file.Update(s => (s.WithPin("firefox.exe", 2).WithIgnored("b.exe").WithFader(4, SourceIds.Microphone).WithName("output", "Main é")) with
        {
            Led = new LedLook(LedMode.BlinkSlow, LedMode.Pulse, 70, 9),
            Meters = false,
        }));
        var again = new SettingsFile(file.FilePath);
        AppSettings s = again.Load();
        Assert.Equal(2, s.Pins["firefox.exe"]);
        Assert.Equal(["b.exe"], s.Ignore);
        Assert.Equal("microphone", s.Faders[4]);
        Assert.Equal(file.Current.Names["output"], s.Names["output"]);
        Assert.Equal(new LedLook(LedMode.BlinkSlow, LedMode.Pulse, 70, 9), s.Led);
        Assert.False(s.Meters);
        Assert.False(File.Exists(file.FilePath + ".new"));
    }

    [Fact]
    public void A_change_leaves_other_keys_and_edits_made_meanwhile_alone()
    {
        SettingsFile file = Holding("""{ "future": { "x": [1, 2] }, "ledBrightness": 60 }""");
        File.WriteAllText(FilePath, """{ "future": { "x": [1, 2] }, "ledBrightness": 45 }""");   // by hand, while the app runs
        Assert.True(file.Update(s => s.WithPin("a.exe", 1)));
        JsonNode root = JsonNode.Parse(File.ReadAllText(FilePath))!;
        Assert.Equal(2, root["future"]!["x"]!.AsArray().Count);
        Assert.Equal(45, (int)root["ledBrightness"]!);
        Assert.Equal(1, (int)root["pins"]!["a.exe"]!);
        Assert.Null(root["meters"]);   // never asked for, so not written
        Assert.Equal(45, file.Current.Led.Brightness);
    }

    [Theory]
    [InlineData("{ \"pins\": { \"a.exe\": 1 ")]
    [InlineData("[]")]
    [InlineData("")]
    [InlineData("{ \"pins\": { \"a.exe\": \"one\" } }")]
    [InlineData("{ \"ledMuted\": \"sideways\" }")]
    [InlineData("{ \"meters\": true, \"meters\": false }")]
    public void A_file_that_cannot_be_understood_is_never_written(string text)
    {
        SettingsFile file = Holding(text);
        Assert.NotNull(file.Problem);
        Assert.False(file.Update(s => s.WithPin("b.exe", 3)));
        Assert.Equal(text, File.ReadAllText(FilePath));
        Assert.Equal(3, file.Current.Pins["b.exe"]);   // in force all the same
        File.WriteAllText(FilePath, "{}");
        file.Load();
        Assert.Null(file.Problem);
    }

    [Fact]
    public void Comments_are_kept_in_a_copy()
    {
        const string Old = "{\n  // mine\n  \"ledBrightness\": 60,\n}";
        SettingsFile file = Holding(Old);
        Assert.Equal(60, file.Current.Led.Brightness);
        Assert.Null(file.CommentsKeptIn);
        Assert.True(file.Update(s => s.WithPin("a.exe", 1)));
        Assert.Equal(Old, File.ReadAllText(file.CommentsKeptIn!));
        File.WriteAllText(FilePath, Old);
        file.Update(s => s.WithPin("a.exe", 2));
        Assert.EndsWith("config.with-comments-2.json", file.CommentsKeptIn);
    }

    [Fact]
    public void A_rule_replaces_the_one_before_it()
    {
        AppSettings s = new AppSettings().WithPin("A.exe", 1).WithIgnored("a.exe");
        Assert.Empty(s.Pins);
        Assert.Equal(["a.exe"], s.Ignore);
        s = s.WithPin("A.EXE", 2);
        Assert.Empty(s.Ignore);
        Assert.Equal(2, s.Pins["a.exe"]);
        Assert.Empty(s.WithPin("a.exe", 0).Pins);
        Assert.Empty(s.WithName("a.exe", "X").WithName("a.exe", " ").Names);
        Assert.Empty(s.WithFader(2, SourceIds.Output).WithFader(2, SourceIds.Programs).Faders);
    }

    [Fact]
    public void A_wild_brightness_is_brought_into_range() =>
        Assert.Equal(100, Holding("""{ "ledBrightness": 900 }""").Current.Led.Brightness);

    [Theory]
    [InlineData(@"\\wsl.localhost\Ubuntu\home\x\bin", false, true)]
    [InlineData(@"W:\x\bin", true, true)]
    [InlineData(@"C:\x\bin", false, false)]
    public void A_copy_that_would_not_start_at_sign_in_is_not_registered(string folder, bool network, bool exe)
    {
        Assert.Null(StartupCommand.For(folder, network, exe, out string? why));
        Assert.NotNull(why);
    }

    [Fact]
    public void A_local_copy_is_registered_by_its_exe_in_quotes()
    {
        Assert.Equal("\"C:\\Program Files\\Faderunner\\Faderunner.exe\"", StartupCommand.For(@"C:\Program Files\Faderunner", false, true, out string? why));
        Assert.Null(why);
    }

    [Theory]
    [InlineData(LedMode.Off, 0, 0)]
    [InlineData(LedMode.On, 0, 80)]
    [InlineData(LedMode.FollowMute, 0, 80)]
    public void The_picture_of_a_light_matches_the_pattern(LedMode mode, long ms, int brightness) =>
        Assert.Equal(brightness, LedLook.BrightnessAt(mode, 80, true, ms));

    [Theory]
    [InlineData(LedMode.BlinkSlow)]
    [InlineData(LedMode.BlinkFast)]
    [InlineData(LedMode.Pulse)]
    public void A_moving_pattern_goes_dark_and_bright(LedMode mode)
    {
        int[] seen = Enumerable.Range(0, 400).Select(i => (int)LedLook.BrightnessAt(mode, 80, false, i * 10)).ToArray();
        Assert.True(seen.Min() < 20);
        Assert.InRange(seen.Max(), 75, 80);
    }

    [Fact]
    public void The_controls_of_the_midi_mode_are_kept_and_only_what_was_changed_is_written()
    {
        SettingsFile file = Holding("""{ "midi": { "later": 1, "controls": { "2": { "name": "Tone" } } } }""");
        MidiSettings read = file.Load().Midi;
        Assert.Equal(16, read.Channel);
        Assert.Equal(new MidiControl("Tone", 21, 26), read.Controls[1]);
        Assert.Equal(new MidiControl("Control 5", 24, 29), read.Controls[4]);

        Assert.True(file.Update(s => s with { Midi = s.Midi.With(0, new MidiControl("Drive", 70, 80)) }));
        JsonNode midi = JsonNode.Parse(File.ReadAllText(FilePath))!["midi"]!;
        Assert.Equal(1, (int)midi["later"]!);
        Assert.Null(midi["channel"]);
        Assert.Null(midi["controls"]!["2"]!["lever"]);
        Assert.Equal(70, (int)midi["controls"]!["1"]!["lever"]!);
        Assert.Equal(file.Current.Midi, new SettingsFile(FilePath).Load().Midi);
    }

    [Theory]
    [InlineData("{ \"midi\": { \"channel\": 17 } }")]
    [InlineData("{ \"midi\": { \"controls\": { \"1\": { \"lever\": 120 } } } }")]
    [InlineData("{ \"midi\": { \"controls\": [] } }")]
    public void Midi_numbers_that_cannot_be_are_said_and_the_file_is_left(string text)
    {
        SettingsFile file = Holding(text);
        file.Load();
        Assert.Contains("midi", file.Problem);
    }
}
