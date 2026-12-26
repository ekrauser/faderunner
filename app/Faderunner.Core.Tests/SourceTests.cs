using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Tests;

/// <summary>
/// What a fader controls, seen from outside Windows: a stand-in for a source that hears from
/// a message broker, and a stand-in for a mode that takes all five faders. The light the app
/// has is in HomeAssistantLightsTests.
/// </summary>
public class SourceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    private sealed class NoAudio : IAudioControl
    {
        public List<string> Calls { get; } = [];

        public void SetMasterVolume(double volume) => Calls.Add("master");

        public void SetMasterMute(bool muted) => Calls.Add("master mute");

        public void SetMicVolume(double volume) => Calls.Add("mic");

        public void SetMicMute(bool muted) => Calls.Add("mic mute");

        public void SetAppVolume(string key, double volume) => Calls.Add(key);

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

    /// <summary>
    /// A light as MQTT would have it: its state comes in as messages, whenever they come;
    /// what a hand does goes out as commands; the broker can be away.
    /// </summary>
    private sealed class FakeLight(string id) : IFaderSource
    {
        public List<string> Published { get; } = [];

        public string Id => id;

        public string Title => "Light";

        public SourceState? State { get; private set; }

        public TimeSpan Settle => SourceTests.Settle;

        public event Action? Changed;

        public void Message(double brightness, bool off = false)
        {
            State = new SourceState("Desk lamp", brightness, off);
            Changed?.Invoke();
        }

        public void BrokerGone()
        {
            State = null;
            Changed?.Invoke();
        }

        public void SetVolume(double volume) => Published.Add(FormattableString.Invariant($"brightness {volume:0.00}"));

        public void SetMuted(bool muted) => Published.Add(muted ? "off" : "on");
    }

    private sealed class Rig
    {
        public NoAudio Audio { get; } = new();

        public Link Link { get; } = new();

        public FakeLight Lamp { get; } = new("light.desk");

        public MixerEngine Engine { get; }

        public Rig()
        {
            Engine = new MixerEngine(Audio, Link, new SlotAllocator());
            Engine.AddSource(Lamp);
            Engine.OnAudio(new MasterChanged(0.5, false, "Speakers"), T0);
            Engine.OnAudio(new MicChanged(0.7, false, "Desk mic"), T0);
            Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, false, true), T0);
            Engine.OnLinkOpened(T0);
            Engine.OnDevice(new DeviceHello(ProtocolConstants.Version, "test", 5), T0);
            Link.Sent.Clear();
        }

        public void Give(int fader, string source) =>
            Engine.Configure(new MixerSettings { Faders = new Dictionary<int, string> { [fader] = source } }, T0);

        public void Expect(params Message[] messages)
        {
            Assert.Equal<Message>(messages, Link.Sent);
            Link.Sent.Clear();
        }
    }

    [Fact]
    public void A_state_kept_by_the_broker_shows_as_soon_as_a_fader_is_given_the_light()
    {
        var rig = new Rig();
        rig.Lamp.Message(0.4);
        rig.Expect();
        rig.Give(4, "light.desk");
        rig.Expect(new Slot(4, true, 400, false, "Desk lamp"));
    }

    [Fact]
    public void A_light_not_heard_from_yet_leaves_its_fader_empty_until_it_is()
    {
        var rig = new Rig();
        rig.Give(4, "light.desk");
        Assert.False(rig.Engine.GetChannel(4).Assigned);
        rig.Lamp.Message(0.25, off: true);
        rig.Expect(new Slot(4, true, 250, true, "Desk lamp"));
    }

    [Fact]
    public void A_light_and_a_program_work_side_by_side()
    {
        var rig = new Rig();
        rig.Lamp.Message(0.4);
        rig.Give(1, "light.desk");
        Assert.Equal("Desk lamp", rig.Engine.GetChannel(1).Name);
        Assert.Equal("Firefox", rig.Engine.GetChannel(2).Name);   // moved over, still playing
        rig.Engine.OnDevice(new Touch(2, true), T0);
        rig.Engine.OnDevice(new Position(2, 300), T0);
        rig.Engine.OnDevice(new Touch(1, true), T0);
        rig.Engine.OnDevice(new Position(1, 900), T0);
        Assert.Equal(["firefox.exe"], rig.Audio.Calls);
        Assert.Equal(["brightness 0.90"], rig.Lamp.Published);
    }

    [Fact]
    public void A_late_answer_does_not_pull_the_fader_out_of_a_hand_or_back_after_it()
    {
        var rig = new Rig();
        rig.Lamp.Message(0.4);
        rig.Give(4, "light.desk");
        rig.Link.Sent.Clear();
        rig.Engine.OnDevice(new Touch(4, true), T0);
        rig.Engine.OnDevice(new Position(4, 600), T0);
        rig.Engine.OnDevice(new Position(4, 900), T0);
        rig.Lamp.Message(0.6);                       // the answer to the first of the two
        Assert.Equal(900, rig.Engine.GetChannel(4).Level);
        rig.Engine.OnDevice(new Touch(4, false), T0);
        rig.Lamp.Message(0.6);                       // and again after the hand has gone
        rig.Expect(new Level(4, 900));               // the release: where the hand left it
        rig.Lamp.Message(0.9);
        rig.Engine.Tick(T0 + Settle);
        rig.Expect();                                // it ended up there: nothing moves
    }

    [Fact]
    public void Once_settled_the_fader_goes_to_what_the_light_really_did()
    {
        var rig = new Rig();
        rig.Lamp.Message(0.4);
        rig.Give(4, "light.desk");
        rig.Engine.OnDevice(new Touch(4, true), T0);
        rig.Engine.OnDevice(new Position(4, 900), T0);
        rig.Engine.OnDevice(new Touch(4, false), T0);
        rig.Lamp.Message(0.75);                      // it would not go higher
        rig.Link.Sent.Clear();
        rig.Engine.Tick(T0 + Settle / 2);
        rig.Expect();
        rig.Engine.Tick(T0 + Settle);
        rig.Expect(new Level(4, 750));
        rig.Lamp.Message(0.2);                       // from then on someone else's change is followed at once
        rig.Expect(new Level(4, 200));
    }

    [Fact]
    public void A_hand_that_only_rests_on_the_fader_does_not_hide_a_change()
    {
        var rig = new Rig();
        rig.Lamp.Message(0.4);
        rig.Give(4, "light.desk");
        rig.Engine.OnDevice(new Touch(4, true), T0);
        rig.Lamp.Message(0.8);
        rig.Link.Sent.Clear();
        rig.Engine.OnDevice(new Touch(4, false), T0);
        rig.Expect(new Level(4, 800));
    }

    [Fact]
    public void When_the_broker_goes_the_fader_is_empty_and_a_hand_on_it_does_nothing()
    {
        var rig = new Rig();
        rig.Lamp.Message(0.4);
        rig.Give(4, "light.desk");
        rig.Engine.OnDevice(new Touch(4, true), T0);
        rig.Link.Sent.Clear();
        rig.Lamp.BrokerGone();
        rig.Expect(new Slot(4, false, 0, false, string.Empty));
        rig.Engine.OnDevice(new Position(4, 700), T0);
        rig.Engine.OnDevice(new Button(4, true), T0);
        rig.Engine.OnDevice(new Button(4, false), T0);
        Assert.Empty(rig.Lamp.Published);

        // Back again under the same finger: that finger was not put there for this.
        rig.Lamp.Message(0.4);
        rig.Engine.OnDevice(new Position(4, 710), T0);
        Assert.Empty(rig.Lamp.Published);
        rig.Engine.OnDevice(new Touch(4, true), T0);
        rig.Engine.OnDevice(new Position(4, 720), T0);
        Assert.Equal(["brightness 0.72"], rig.Lamp.Published);
    }

    [Fact]
    public void The_button_asks_the_light_and_the_display_waits_for_its_answer()
    {
        var rig = new Rig();
        rig.Lamp.Message(0.4);
        rig.Give(4, "light.desk");
        rig.Link.Sent.Clear();
        rig.Engine.OnDevice(new Button(4, true), T0);
        rig.Engine.OnDevice(new Button(4, false), T0);
        Assert.Equal(["off"], rig.Lamp.Published);
        rig.Expect();
        rig.Lamp.Message(0.4, off: true);
        rig.Expect(new Mute(4, true));
    }

    [Fact]
    public void Two_faders_can_have_the_same_source()
    {
        var rig = new Rig();
        rig.Engine.Configure(new MixerSettings { Faders = new Dictionary<int, string> { [3] = "light.desk", [4] = "light.desk" } }, T0);
        rig.Lamp.Message(0.4);
        rig.Expect(new Slot(3, true, 400, false, "Desk lamp"), new Slot(4, true, 400, false, "Desk lamp"));
    }

    [Theory]
    [InlineData("microphone", "Desk mic", 700, "mic", SlotKind.Microphone)]
    [InlineData("output", "Speakers", 500, "master", SlotKind.Output)]
    public void The_microphone_and_the_output_can_have_a_fader_of_their_own(string id, string name, int level, string call, SlotKind kind)
    {
        var rig = new Rig();
        rig.Give(4, id);
        rig.Expect(new Slot(4, true, level, false, name, kind));
        rig.Engine.OnDevice(new Touch(4, true), T0);
        rig.Engine.OnDevice(new Position(4, 100), T0);
        Assert.Equal([call], rig.Audio.Calls);
    }

    [Fact]
    public void A_fader_given_another_kind_of_thing_under_the_same_name_is_described_again()
    {
        var rig = new Rig();
        var names = new Dictionary<string, string> { ["output"] = "Sound", ["microphone"] = "Sound" };
        rig.Engine.OnAudio(new MicChanged(0.5, false, "Desk mic"), T0);
        rig.Engine.Configure(new MixerSettings { Names = names, Faders = new Dictionary<int, string> { [4] = "output" } }, T0);
        rig.Link.Sent.Clear();
        rig.Engine.Configure(new MixerSettings { Names = names, Faders = new Dictionary<int, string> { [4] = "microphone" } }, T0);
        rig.Expect(new Slot(4, true, 500, false, "Sound", SlotKind.Microphone));
    }

    [Fact]
    public void A_fader_set_to_nothing_stays_empty_and_an_unknown_source_takes_programs()
    {
        var rig = new Rig();
        rig.Give(1, SourceIds.Nothing);
        Assert.False(rig.Engine.GetChannel(1).Assigned);
        Assert.Equal("Firefox", rig.Engine.GetChannel(2).Name);
        rig.Give(1, "something-newer"); // a light that is not there is another matter: HomeAssistantLightsTests
        rig.Engine.OnAudio(new AppChanged("spotify.exe", "Spotify", 0.6, false, true), T0);
        Assert.Equal("Spotify", rig.Engine.GetChannel(1).Name);
    }

    // ---- A mode that takes all five -------------------------------------------------

    private static (Rig Rig, FakeLight[] Knobs) WithMode()
    {
        var rig = new Rig();
        FakeLight[] knobs = Enumerable.Range(0, 5).Select(i => new FakeLight("cc" + i)).ToArray();
        rig.Engine.AddMode(new DedicatedMode("fake", "Fake", knobs));
        return (rig, knobs);
    }

    [Fact]
    public void A_dedicated_mode_takes_every_fader_and_gives_them_back()
    {
        (Rig rig, FakeLight[] knobs) = WithMode();
        Assert.Equal(["mixer", "fake"], rig.Engine.Snapshot().Modes.Select(m => m.Id));
        Array.ForEach(knobs, knob => knob.Message(0.1));
        Assert.True(rig.Engine.SetMode("fake", T0));
        Assert.Equal("fake", rig.Engine.Mode);
        Assert.All(Enumerable.Range(0, 5), ch => Assert.Equal(100, rig.Engine.GetChannel(ch).Level));
        rig.Engine.OnDevice(new Touch(0, true), T0);
        rig.Engine.OnDevice(new Position(0, 990), T0);
        Assert.Equal(["brightness 0.99"], knobs[0].Published);
        Assert.Empty(rig.Audio.Calls);

        Assert.True(rig.Engine.SetMode(MixerEngine.MixerMode, T0));
        Assert.Equal("Speakers", rig.Engine.GetChannel(0).Name);
        Assert.Equal("Firefox", rig.Engine.GetChannel(1).Name);
        rig.Engine.OnDevice(new Position(0, 10), T0);   // the finger is still on it from the other mode
        Assert.Empty(rig.Audio.Calls);
    }

    [Fact]
    public void The_mixer_keeps_up_while_another_mode_is_on()
    {
        (Rig rig, _) = WithMode();
        rig.Engine.SetMode("fake", T0);
        rig.Link.Sent.Clear();
        rig.Engine.OnAudio(new AppChanged("spotify.exe", "Spotify", 0.6, false, true), T0);
        rig.Engine.OnAudio(new MasterChanged(0.9, true, "Speakers"), T0);
        rig.Expect();
        rig.Engine.SetMode(MixerEngine.MixerMode, T0);
        Assert.Equal("Spotify", rig.Engine.GetChannel(2).Name);
        Assert.Equal(900, rig.Engine.GetChannel(0).Level);
        Assert.True(rig.Engine.GetChannel(0).Muted);
    }

    [Fact]
    public void In_another_mode_a_long_press_on_the_master_does_not_reach_for_the_microphone()
    {
        (Rig rig, FakeLight[] knobs) = WithMode();
        knobs[0].Message(0.5);
        rig.Engine.SetMode("fake", T0);
        rig.Engine.OnDevice(new Button(0, true), T0);
        rig.Engine.Tick(T0 + MixerEngine.LongPress);
        Assert.False(rig.Engine.MasterIsMic);
        rig.Engine.OnDevice(new Button(0, false), T0 + MixerEngine.LongPress);
        Assert.Empty(knobs[0].Published);
    }

    [Fact]
    public void A_mode_that_is_not_known_changes_nothing_and_an_id_is_used_once()
    {
        (Rig rig, FakeLight[] knobs) = WithMode();
        Assert.False(rig.Engine.SetMode("midi", T0));
        Assert.Equal(MixerEngine.MixerMode, rig.Engine.Mode);
        Assert.Throws<ArgumentException>(() => rig.Engine.AddMode(new DedicatedMode("fake", "Again", knobs)));
        Assert.Throws<ArgumentException>(() => new DedicatedMode("short", "Short", knobs[..4]));
    }

    // ---- Rules changed while running ------------------------------------------------

    [Fact]
    public void A_pin_moves_a_running_program_only_when_it_is_put_there_and_an_ignored_one_leaves()
    {
        var rig = new Rig();
        rig.Engine.Configure(new MixerSettings { Pins = new Dictionary<string, int> { ["firefox.exe"] = 3 } }, T0);
        Assert.Equal("Firefox", rig.Engine.GetChannel(3).Name);
        Assert.False(rig.Engine.GetChannel(1).Assigned);
        rig.Engine.Configure(new MixerSettings { Ignored = ["firefox.exe"] }, T0);
        Assert.All(Enumerable.Range(1, 4), ch => Assert.False(rig.Engine.GetChannel(ch).Assigned));
        rig.Engine.Configure(new MixerSettings(), T0);
        Assert.Equal("Firefox", rig.Engine.GetChannel(1).Name);
    }

    [Fact]
    public void Putting_a_program_on_an_occupied_fader_swaps_the_two()
    {
        var rig = new Rig();
        rig.Engine.OnAudio(new AppChanged("spotify.exe", "Spotify", 0.6, false, true), T0);
        Assert.True(rig.Engine.PutOnFader("firefox.exe", 2, T0));
        Assert.Equal("Firefox", rig.Engine.GetChannel(2).Name);
        Assert.Equal("Spotify", rig.Engine.GetChannel(1).Name);
        Assert.False(rig.Engine.PutOnFader("not-running.exe", 1, T0));
        rig.Give(4, SourceIds.Nothing);
        Assert.False(rig.Engine.PutOnFader("firefox.exe", 4, T0));
    }

    [Fact]
    public void A_name_from_the_settings_is_shown_instead_of_the_sources_own()
    {
        var rig = new Rig();
        rig.Engine.Configure(new MixerSettings { Names = new Dictionary<string, string> { ["firefox.exe"] = "Web", ["output"] = "Main" } }, T0);
        Assert.Equal("Web", rig.Engine.GetChannel(1).Name);
        Assert.Equal("Main", rig.Engine.GetChannel(0).Name);
        Assert.Equal("Firefox", rig.Engine.Snapshot().Programs.Single().Name);   // its own is still known
    }

    [Fact]
    public void The_lights_follow_the_settings()
    {
        var rig = new Rig();
        rig.Engine.Configure(new MixerSettings { Led = new LedLook(LedMode.Pulse, LedMode.On, 80, 15) }, T0);
        Assert.Contains(new Led(1, LedMode.On, 15), rig.Link.Sent);
        rig.Link.Sent.Clear();
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, true, true), T0);
        rig.Expect(new Mute(1, true), new Led(1, LedMode.Pulse, 80));
    }

    [Fact]
    public void With_the_meters_off_the_window_still_has_them_and_the_board_does_not()
    {
        var rig = new Rig();
        rig.Engine.Configure(new MixerSettings { Meters = false }, T0);
        rig.Link.Sent.Clear();
        rig.Engine.OnMeters(new MeterReading(new StereoPeak(0.5, 0.5), default, new Dictionary<string, StereoPeak>()));
        rig.Expect();
        Assert.True(rig.Engine.IsSounding);
        Assert.True(rig.Engine.Snapshot().Faders[0].MeterLeft > 0);
    }
}
