using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Tests;

/// <summary>Choosing what a fader controls with its button: hold, press through, hold.</summary>
public class PickingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    private sealed class Audio : IAudioControl
    {
        public List<string> Calls { get; } = [];

        public void SetMasterVolume(double volume) => Calls.Add("master volume");

        public void SetMasterMute(bool muted) => Calls.Add("master mute");

        public void SetMicVolume(double volume) => Calls.Add("mic volume");

        public void SetMicMute(bool muted) => Calls.Add("mic mute");

        public void SetAppVolume(string key, double volume) => Calls.Add(key + " volume");

        public void SetAppMute(string key, bool muted) => Calls.Add(key + " mute");
    }

    private sealed class Link : IDeviceLink
    {
        public List<Message> Sent { get; } = [];

        public void Send(Message message) => Sent.Add(message);

        public void Reset()
        {
        }
    }

    private sealed class Lamp : IFaderSource
    {
        public string Id => "light.desk";

        public string Title => "light.desk";

        public SlotKind Kind => SlotKind.Light;

        public SourceState? State { get; set; } = new("Desk lamp", 0.3, true);

        public event Action? Changed;

        public void Say() => Changed?.Invoke();

        public void SetVolume(double volume)
        {
        }

        public void SetMuted(bool muted)
        {
        }
    }

    private DateTimeOffset now = T0;
    private readonly Audio audio = new();
    private readonly Link link = new();
    private readonly Lamp lamp = new();
    private readonly MixerEngine engine;
    private readonly List<(int, string)> given = [];

    /// <summary>Firefox on fader 1 at 80 %, Game on fader 2, a microphone and a light; faders 3 and 4 empty.</summary>
    public PickingTests()
    {
        engine = new MixerEngine(audio, link, new SlotAllocator());
        engine.FaderGiven += (fader, source) => given.Add((fader, source));
        engine.OnAudio(new MasterChanged(0.5, false, "Speakers"), now);
        engine.OnAudio(new MicChanged(0.7, false, "Desk mic"), now);
        engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, false, true), now);
        engine.OnAudio(new AppChanged("game.exe", "Game", 0.4, false, true), now);
        engine.AddSource(lamp);
        engine.OnLinkOpened(now);
        Hello();
        link.Sent.Clear();
    }

    private void Hello() => engine.OnDevice(new DeviceHello(ProtocolConstants.Version, "test", 5), now);

    private void Wait(TimeSpan time)
    {
        // The board answers all the while, or it would be taken for gone.
        for (DateTimeOffset end = now + time; now < end;)
        {
            now += TimeSpan.FromMilliseconds(50);
            engine.OnDevice(new Pong(), now);
            engine.Tick(now);
        }
    }

    private void Tap(int channel)
    {
        engine.OnDevice(new Button(channel, true), now);
        Wait(TimeSpan.FromMilliseconds(100));
        engine.OnDevice(new Button(channel, false), now);
        Wait(TimeSpan.FromMilliseconds(100));
    }

    private void Hold(int channel)
    {
        engine.OnDevice(new Button(channel, true), now);
        Wait(TimeSpan.FromMilliseconds(700));
        engine.OnDevice(new Button(channel, false), now);
    }

    private string Name(int channel) => engine.GetChannel(channel).Name;

    private void TapTo(int channel, string name)
    {
        for (int i = 0; i < 10 && Name(channel) != name; i++)
        {
            Tap(channel);
        }
        Assert.Equal(name, Name(channel));
    }

    [Fact]
    public void Holding_shows_what_the_fader_has_with_a_pulsing_light_and_the_lever_still()
    {
        Hold(1);
        Assert.True(engine.IsPicking(1));
        Assert.Equal([new Led(1, LedMode.Pulse, 100), new SecondLine(1, "1/6  Hold to set")], link.Sent.Where(m => m is not Ping));
        Assert.Empty(audio.Calls);
    }

    [Fact]
    public void Each_press_shows_the_next_one_round_and_round_and_never_moves_the_lever_or_mutes()
    {
        Hold(1);
        var seen = new List<string>();
        for (int i = 0; i < 6; i++)
        {
            Tap(1);
            seen.Add(Name(1));
        }
        Assert.Equal(["Game", "Speakers", "Desk mic", "Desk lamp", "Nothing", "Firefox"], seen);
        Assert.All(link.Sent.OfType<Slot>(), slot => Assert.Equal((1, true, 800, false), (slot.Channel, slot.Assigned, slot.Level, slot.Muted)));
        Assert.DoesNotContain(link.Sent, m => m is Level);
        Assert.Empty(audio.Calls);
        Assert.Equal("firefox.exe", engine.GetChannel(1).Key);
    }

    [Fact]
    public void Holding_again_gives_the_fader_the_one_shown_and_says_so_for_the_settings()
    {
        Hold(1);
        TapTo(1, "Desk mic");
        link.Sent.Clear();
        Hold(1);
        Assert.False(engine.IsPicking(1));
        Assert.Equal("microphone", engine.GetChannel(1).Key);
        Assert.Equal(new Slot(1, true, 700, false, "Desk mic", SlotKind.Microphone), link.Sent.OfType<Slot>().Last(s => s.Channel == 1));
        Assert.Equal([(1, "microphone")], given);

        // From here the button mutes what it was given.
        Tap(1);
        Assert.Equal(["mic mute"], audio.Calls);
    }

    [Fact]
    public void A_program_from_another_fader_changes_places_and_no_setting_is_changed()
    {
        Hold(1);
        TapTo(1, "Game");
        Hold(1);
        Assert.Equal(("game.exe", "firefox.exe"), (engine.GetChannel(1).Key, engine.GetChannel(2).Key));
        Assert.Empty(given);
    }

    [Fact]
    public void A_fader_that_was_set_to_something_can_be_given_a_program()
    {
        engine.Configure(new MixerSettings { Faders = new Dictionary<int, string> { [3] = "light.desk" } }, now);
        Hold(3);
        Assert.Equal("Desk lamp", Name(3));
        TapTo(3, "Firefox");
        Hold(3);
        Assert.Equal("firefox.exe", engine.GetChannel(3).Key);
        Assert.Equal([(3, "programs")], given);
    }

    [Fact]
    public void An_empty_fader_can_be_given_something_and_back_to_programs()
    {
        Hold(4);
        Assert.Equal("Programs", Name(4));
        TapTo(4, "Nothing");
        Hold(4);
        Assert.False(engine.GetChannel(4).Assigned);
        Hold(4);
        Assert.Equal("Nothing", Name(4));
        TapTo(4, "Programs");
        Hold(4);
        Assert.Equal([(4, "nothing"), (4, "programs")], given);
        engine.OnAudio(new AppChanged("a.exe", "A", 1, false, true), now);
        engine.OnAudio(new AppChanged("b.exe", "B", 1, false, true), now);
        Assert.Equal("b.exe", engine.GetChannel(4).Key);
    }

    [Fact]
    public void Left_alone_or_held_on_what_it_has_nothing_changes()
    {
        Hold(1);
        TapTo(1, "Game");
        Wait(MixerEngine.PickTimeout - TimeSpan.FromSeconds(1));
        Assert.True(engine.IsPicking(1));
        link.Sent.Clear();
        Wait(TimeSpan.FromSeconds(1));
        Assert.False(engine.IsPicking(1));
        Assert.Contains(new Slot(1, true, 800, false, "Firefox"), link.Sent);
        Assert.Contains(link.Sent, m => m is Slot { Channel: 1 });

        Hold(1);
        Hold(1);
        Assert.False(engine.IsPicking(1));
        Assert.Equal("firefox.exe", engine.GetChannel(1).Key);
        Assert.Empty(given);
        Assert.Empty(audio.Calls);
    }

    [Fact]
    public void The_lever_sets_nothing_while_choosing_and_goes_back_when_let_go()
    {
        Hold(1);
        engine.OnDevice(new Touch(1, true), now);
        engine.OnDevice(new Position(1, 200), now);
        link.Sent.Clear();
        engine.OnDevice(new Touch(1, false), now);
        Assert.Empty(audio.Calls);
        Assert.Contains(new Level(1, 800), link.Sent);
    }

    [Fact]
    public void Windows_and_the_light_change_out_of_sight_while_choosing()
    {
        Hold(1);
        TapTo(1, "Desk lamp");
        link.Sent.Clear();
        engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.1, true, true), now);
        lamp.State = new SourceState("Desk lamp", 0.9, false);
        lamp.Say();
        engine.OnMeters(new MeterReading(default, default, new Dictionary<string, StereoPeak> { ["firefox.exe"] = new(1, 1) }));
        Assert.Empty(link.Sent);
        Wait(MixerEngine.PickTimeout);
        Assert.Contains(new Slot(1, true, 100, true, "Firefox"), link.Sent);
    }

    [Fact]
    public void A_program_that_ends_while_shown_is_not_given()
    {
        Hold(3);
        TapTo(3, "Game");
        engine.OnAudio(new AppRemoved("game.exe"), now);
        Hold(3);
        Assert.True(engine.IsPicking(3));
        Assert.NotEqual("Game", Name(3));
    }

    [Fact]
    public void The_rules_hold()
    {
        engine.Configure(new MixerSettings
        {
            Pins = new Dictionary<string, int> { ["firefox.exe"] = 1 },
            Ignored = ["game.exe"],
        }, now);
        Hold(2);
        var seen = new List<string> { Name(2) };
        for (Tap(2); Name(2) != seen[0]; Tap(2))
        {
            seen.Add(Name(2));
        }
        Assert.DoesNotContain("Firefox", seen);
        Assert.DoesNotContain("Game", seen);
    }

    [Fact]
    public void A_board_that_comes_back_starts_with_what_the_faders_have()
    {
        Hold(1);
        TapTo(1, "Speakers");
        link.Sent.Clear();
        Hello();
        Assert.False(engine.IsPicking(1));
        Assert.Contains(new Slot(1, true, 800, false, "Firefox"), link.Sent);
    }

    [Fact]
    public void Another_mode_ends_the_choosing_and_the_masters_button_never_starts_it()
    {
        Hold(0);
        Assert.False(engine.IsPicking(0));
        Assert.True(engine.MasterIsMic);
        engine.AddMode(new DedicatedMode("midi", "MIDI", new IFaderSource?[5]));
        Hold(1);
        Assert.True(engine.SetMode("midi", now));
        Assert.False(engine.IsPicking(1));
        Hold(1);
        Assert.False(engine.IsPicking(1));
    }

    [Fact]
    public void With_ten_choices_or_more_the_hint_is_shorter_so_that_it_fits_the_display()
    {
        for (int i = 0; i < 6; i++)
        {
            engine.OnAudio(new AppChanged($"p{i}.exe", $"P{i}", 1, false, false), now);
        }
        Hold(1);
        Assert.Contains(new SecondLine(1, "1/12  Hold: set"), link.Sent);
    }

    [Fact]
    public void Two_faders_can_choose_at_once()
    {
        Hold(1);
        Hold(2);
        TapTo(1, "Desk mic");
        Assert.Equal("Game", Name(2));
        Hold(2);
        Assert.True(engine.IsPicking(1));
    }
}
