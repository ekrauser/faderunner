using System.Globalization;
using System.Text;
using Faderunner.Core.Lights;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Tests;

/// <summary>
/// Home Assistant's lights on faders, as docs/home-assistant.md has them: the list that
/// comes in, the commands that go out, and what the engine makes of a light. There is no
/// broker here; the test plays Home Assistant.
/// </summary>
public class HomeAssistantLightsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private const string Desk = "light.desk";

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

    private sealed class Link : IDeviceLink
    {
        public List<Message> Sent { get; } = [];

        public void Send(Message message)
        {
            if (message is not Ping)
            {
                Sent.Add(message);
            }
        }

        public void Reset()
        {
        }
    }

    /// <summary>One light of a list, as the automation in Home Assistant writes it.</summary>
    private static string Light(
        string id = Desk, string name = "Desk", string? area = "Loft", bool on = true, int? brightness = 128, bool dimmable = true) =>
        string.Create(CultureInfo.InvariantCulture,
            $$"""{"id":"{{id}}","name":"{{name}}","area":{{(area is null ? "null" : $"\"{area}\"")}},"on":{{(on ? "true" : "false")}},"brightness":{{(on && brightness is int b ? b.ToString(CultureInfo.InvariantCulture) : "null")}},"dimmable":{{(dimmable ? "true" : "false")}}}""");

    private static string Off(string id = Desk, bool dimmable = true) => Light(id, on: false, dimmable: dimmable);

    /// <summary>The lights, the engine with fader 4 given the desk light, and a board that is connected.</summary>
    private sealed class Rig
    {
        public DateTimeOffset Now { get; private set; } = T0;

        public List<(string Topic, string Payload)> Published { get; } = [];

        /// <summary>When each of them went.</summary>
        public List<DateTimeOffset> PublishedAt { get; } = [];

        public List<string> Log { get; } = [];

        public Link Link { get; } = new();

        public HomeAssistantLights Home { get; }

        public MixerEngine Engine { get; }

        public Rig()
        {
            Home = new HomeAssistantLights(
                (topic, payload) =>
                {
                    Published.Add((topic, payload));
                    PublishedAt.Add(Now);
                },
                Log.Add);
            Engine = new MixerEngine(new NoAudio(), Link, new SlotAllocator());
            Home.Added += Engine.AddSource;
            Engine.OnAudio(new MasterChanged(0.5, false, "Speakers"), T0);
            Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, false, true), T0);
            Engine.OnLinkOpened(T0);
            Engine.OnDevice(new DeviceHello(ProtocolConstants.Version, "test", 5), T0);
            Engine.Configure(new MixerSettings { Faders = new Dictionary<int, string> { [4] = Desk } }, T0);
            Home.OnConnected(T0);
            Home.Tick(T0);
            Link.Sent.Clear();
            Published.Clear();
            PublishedAt.Clear();
        }

        /// <summary>Home Assistant sends its list.</summary>
        public void List(params string[] lights) => Say("{\"lights\":[" + string.Join(",", lights) + "]}");

        public void Say(string payload) => Home.OnMessage(HomeAssistantLights.ListTopic, Encoding.UTF8.GetBytes(payload), Now);

        public void After(TimeSpan time)
        {
            Now += time;
            Home.Tick(Now);
            Engine.OnDevice(new Pong(), Now);
            Engine.Tick(Now);
        }

        public void Touch(bool on = true) => Engine.OnDevice(new Touch(4, on), Now);

        public void Lever(int level) => Engine.OnDevice(new Position(4, level), Now);

        public void Press()
        {
            Engine.OnDevice(new Button(4, true), Now);
            Engine.OnDevice(new Button(4, false), Now);
        }

        public ChannelSnapshot Fader => Engine.GetChannel(4);

        /// <summary>What was sent to the board since the last look.</summary>
        public void Board(params Message[] messages)
        {
            Assert.Equal<Message>(messages, Link.Sent);
            Link.Sent.Clear();
        }

        /// <summary>The commands sent to Home Assistant since the last look.</summary>
        public void Commands(params string[] payloads)
        {
            Assert.All(Published, sent => Assert.Equal(HomeAssistantLights.SetTopic, sent.Topic));
            Assert.Equal(payloads, Published.Select(sent => sent.Payload));
            Published.Clear();
        }
    }

    private static string On(int brightness) =>
        string.Create(CultureInfo.InvariantCulture, $$"""{"id":"light.desk","on":true,"brightness":{{brightness}}}""");

    private const string TurnOff = """{"id":"light.desk","on":false}""";
    private const string TurnOn = """{"id":"light.desk","on":true}""";

    // ---- The list -------------------------------------------------------------------

    [Fact]
    public void It_asks_for_the_list_when_the_broker_is_there()
    {
        var published = new List<(string, string)>();
        var home = new HomeAssistantLights((topic, payload) => published.Add((topic, payload)));
        Assert.False(home.Connected);
        home.OnConnected(T0);
        Assert.Equal([(HomeAssistantLights.AskTopic, string.Empty)], published);
        Assert.True(home.Connected);
        Assert.False(home.Heard);
    }

    [Fact]
    public void A_listed_light_shows_on_the_fader_that_was_given_it()
    {
        var rig = new Rig();
        Assert.False(rig.Fader.Assigned);
        rig.List(Light(brightness: 128));
        Assert.Equal(new ChannelSnapshot(true, "Desk", 502, false, false, Desk, SlotKind.Light), rig.Fader);
        Assert.True(rig.Home.Heard);
        Assert.Contains(new Slot(4, true, 502, false, "Desk", SlotKind.Light), rig.Link.Sent);
    }

    [Fact]
    public void A_light_takes_no_fader_by_itself()
    {
        var rig = new Rig();
        rig.List(Light(), Light("light.bed", "Bed"), Light("light.kitchen", "Kitchen", "Kitchen"));
        Assert.Equal("Firefox", rig.Engine.GetChannel(1).Name);
        Assert.False(rig.Engine.GetChannel(2).Assigned);
        Assert.False(rig.Engine.GetChannel(3).Assigned);
        Assert.Equal("Desk", rig.Fader.Name);
    }

    [Fact]
    public void A_fader_waiting_for_its_light_is_empty_and_no_program_moves_in()
    {
        var rig = new Rig();
        rig.Engine.Configure(new MixerSettings { Faders = new Dictionary<int, string> { [1] = "light.renamed", [4] = Desk } }, T0);
        Assert.False(rig.Engine.GetChannel(1).Assigned);
        Assert.Equal("Firefox", rig.Engine.GetChannel(2).Name);
        rig.Engine.OnAudio(new AppChanged("spotify.exe", "Spotify", 0.6, false, true), T0);
        Assert.False(rig.Engine.GetChannel(1).Assigned);
        Assert.Equal("Spotify", rig.Engine.GetChannel(3).Name);
        Assert.Empty(rig.Log);
    }

    [Fact]
    public void The_lights_are_listed_by_area_and_then_by_name()
    {
        var rig = new Rig();
        rig.List(
            Light("light.porch", "Porch", null), Light("light.tv", "TV", "Loft"), Light("light.counter", "Counter", "Kitchen"),
            Light("light.bed", "Bed", "Loft", on: false));
        LightsSnapshot now = rig.Home.Snapshot();
        Assert.Equal(["Counter", "Bed", "TV", "Porch"], now.Lights.Select(light => light.Name));
        Assert.Equal(new LightInfo("light.bed", "Bed", "Loft", false, null, true), now.Lights[1]);
        Assert.True(now.Connected && now.Heard && now.Problem is null);
    }

    [Fact]
    public void What_is_not_a_light_is_left_out()
    {
        var rig = new Rig();
        rig.Say("""
            {"lights":[
              {"id":"switch.heater","name":"Heater","on":true},
              {"id":"output","name":"Output","on":true},
              {"id":"light.","name":"No name","on":true},
              {"id":"light.Has Spaces","name":"Odd","on":true},
              {"id":17,"name":"A number","on":true},
              {"name":"No id","on":true},
              "a word",
              {"id":"light.only_an_id"}
            ]}
            """);
        LightInfo only = Assert.Single(rig.Home.Snapshot().Lights);
        Assert.Equal(new LightInfo("light.only_an_id", "light.only_an_id", null, false, null, true), only);
        Assert.Null(rig.Home.Problem);
    }

    [Theory]
    [InlineData("""{'lights': [{'id': 'light.desk', 'on': False, 'brightness': None}]}""", "is not JSON")]
    [InlineData("", "is not JSON")]
    [InlineData("""{"lamps":[]}""", "has no \"lights\"")]
    [InlineData("""[{"id":"light.desk"}]""", "has no \"lights\"")]
    public void A_list_that_cannot_be_read_is_said_once_and_changes_nothing(string payload, string says)
    {
        var rig = new Rig();
        rig.List(Light());
        rig.Link.Sent.Clear();
        rig.Say(payload);
        rig.Say(payload);
        Assert.Contains(says, rig.Home.Problem);
        Assert.Contains(says, Assert.Single(rig.Log));
        Assert.Equal("Desk", rig.Fader.Name);
        rig.Board();
        rig.List(Light());
        Assert.Null(rig.Home.Problem);
    }

    [Fact]
    public void More_lights_than_it_keeps_are_left_out()
    {
        var rig = new Rig();
        rig.List(Enumerable.Range(0, HomeAssistantLights.MaxLights + 6).Select(i => Light("light.n" + i, "Light " + i)).ToArray());
        rig.List(Enumerable.Range(0, HomeAssistantLights.MaxLights + 6).Select(i => Light("light.n" + i, "Light " + i)).ToArray());
        Assert.Equal(HomeAssistantLights.MaxLights, rig.Home.Snapshot().Lights.Count);
        Assert.Single(rig.Log);
    }

    // ---- The light changes ----------------------------------------------------------

    [Fact]
    public void Changed_elsewhere_the_lever_moves_there()
    {
        var rig = new Rig();
        rig.List(Light(brightness: 128));
        rig.Link.Sent.Clear();
        rig.List(Light(brightness: 64));
        rig.Board(new Level(4, 251));
        rig.List(Light(brightness: 64)); // the list once a minute, with nothing new in it
        rig.Board();
    }

    [Fact]
    public void Turned_off_elsewhere_the_lever_stays_and_the_fader_says_off()
    {
        var rig = new Rig();
        rig.List(Light(brightness: 128));
        rig.Link.Sent.Clear();
        rig.List(Off());
        Assert.Equal(new ChannelSnapshot(true, "Desk", 502, true, false, Desk, SlotKind.Light), rig.Fader);
        Assert.DoesNotContain(rig.Link.Sent, message => message is Level);
        Assert.Contains(new Mute(4, true), rig.Link.Sent);
    }

    [Fact]
    public void One_never_seen_lit_rests_at_the_bottom_and_its_button_turns_it_on_as_it_is()
    {
        var rig = new Rig();
        rig.List(Off());
        Assert.Equal(new ChannelSnapshot(true, "Desk", 0, true, false, Desk, SlotKind.Light), rig.Fader);
        rig.Press();
        rig.Commands(TurnOn);
    }

    [Fact]
    public void One_that_is_on_with_no_brightness_shows_at_the_last_one_known_or_at_the_top()
    {
        var rig = new Rig();
        rig.List(Light(brightness: null));
        Assert.Equal(1000, rig.Fader.Level);
        rig.List(Light(brightness: 128));
        rig.List(Light(brightness: null));
        Assert.Equal(502, rig.Fader.Level);
        Assert.False(rig.Fader.Muted);
    }

    [Fact]
    public void A_light_that_leaves_the_list_leaves_its_fader_empty_until_it_is_back()
    {
        var rig = new Rig();
        rig.List(Light(), Light("light.bed", "Bed"));
        rig.Link.Sent.Clear();
        rig.List(Light("light.bed", "Bed"));
        rig.Board(new Slot(4, false, 0, false, string.Empty));
        rig.Touch();
        rig.Lever(700);
        rig.Press();
        rig.Commands();
        rig.List(Light(brightness: 200), Light("light.bed", "Bed"));
        Assert.Contains(new Slot(4, true, 784, false, "Desk", SlotKind.Light), rig.Link.Sent);
    }

    [Fact]
    public void With_no_list_for_three_minutes_the_lights_are_gone_until_one_comes()
    {
        var rig = new Rig();
        rig.List(Light());
        rig.After(TimeSpan.FromMinutes(1));
        rig.List(Light());
        rig.After(HomeAssistantLights.ListTimeout);
        Assert.True(rig.Fader.Assigned);
        rig.Link.Sent.Clear();
        rig.After(TimeSpan.FromSeconds(1));
        rig.Board(new Slot(4, false, 0, false, string.Empty));
        Assert.False(rig.Home.Heard);
        Assert.True(rig.Home.Connected);
        Assert.Empty(rig.Home.Snapshot().Lights);
        Assert.Single(rig.Log);
        rig.After(TimeSpan.FromMinutes(10));
        Assert.Single(rig.Log);
        rig.List(Light());
        Assert.True(rig.Fader.Assigned);
    }

    [Fact]
    public void When_the_broker_goes_the_lights_go_at_once_and_it_asks_again_when_it_is_back()
    {
        var rig = new Rig();
        rig.List(Light());
        rig.Link.Sent.Clear();
        rig.Home.OnDisconnected(rig.Now);
        rig.Board(new Slot(4, false, 0, false, string.Empty));
        rig.Touch();
        rig.Lever(900);
        rig.List(Light()); // a straggler, after the connection has gone
        Assert.False(rig.Fader.Assigned);
        Assert.Empty(rig.Published);
        rig.Home.OnConnected(rig.Now);
        Assert.Equal([(HomeAssistantLights.AskTopic, string.Empty)], rig.Published);
        Assert.False(rig.Fader.Assigned);
        rig.List(Light());
        Assert.True(rig.Fader.Assigned);
    }

    // ---- The hand -------------------------------------------------------------------

    [Fact]
    public void The_lever_sets_the_brightness()
    {
        var rig = new Rig();
        rig.List(Light(brightness: 128));
        rig.Touch();
        rig.Lever(800);
        rig.Commands(On(204));
        rig.After(HomeAssistantLights.CommandInterval);
        rig.Lever(1000);
        rig.Commands(On(255));
        rig.After(HomeAssistantLights.CommandInterval);
        rig.Lever(1);
        rig.Commands(On(1));
    }

    [Fact]
    public void At_most_five_commands_a_second_and_always_the_last_position()
    {
        var rig = new Rig();
        rig.List(Light(brightness: 128));
        rig.Touch();
        // Two seconds of a moving lever, a position every 10 ms.
        for (int i = 0; i < 200; i++)
        {
            rig.Lever(600 + i * 2);
            rig.After(TimeSpan.FromMilliseconds(10));
        }
        Assert.Equal(11, rig.Published.Count); // the first at once, then one every fifth of a second
        Assert.All(rig.PublishedAt.Zip(rig.PublishedAt.Skip(1)), pair => Assert.Equal(HomeAssistantLights.CommandInterval, pair.Second - pair.First));
        rig.Published.Clear();
        rig.Lever(250);
        rig.Lever(300);
        rig.Touch(false);
        rig.Commands();
        rig.After(HomeAssistantLights.CommandInterval);
        rig.Commands(On(77));
        rig.After(TimeSpan.FromSeconds(5));
        rig.Commands();
    }

    [Fact]
    public void It_did_what_the_hand_asked_and_the_lever_is_left_where_the_hand_put_it()
    {
        var rig = new Rig();
        rig.List(Light(brightness: 64));
        rig.Touch();
        rig.Lever(500);
        rig.Commands(On(128));
        rig.List(Light(brightness: 128)); // 128 of 255 is 502 of 1000, and the hand is at 500
        rig.Touch(false);
        rig.Link.Sent.Clear();
        rig.After(HomeAssistantLights.Settle);
        rig.Board();
        Assert.Equal(500, rig.Fader.Level);
    }

    [Fact]
    public void Once_settled_the_lever_goes_to_what_the_light_really_did()
    {
        var rig = new Rig();
        rig.List(Light(brightness: 64));
        rig.Touch();
        rig.Lever(900);
        rig.Commands(On(230));
        rig.List(Light(brightness: 191)); // it would not go higher
        rig.Touch(false);
        rig.Link.Sent.Clear();
        rig.After(HomeAssistantLights.Settle);
        rig.Board(new Level(4, 749));
    }

    [Fact]
    public void A_hand_that_comes_and_goes_without_moving_the_lever_sends_nothing()
    {
        var rig = new Rig();
        rig.List(Light(brightness: 128));
        rig.Touch();
        rig.Lever(502);
        rig.Lever(503);
        rig.Touch(false);
        rig.Commands();
    }

    [Fact]
    public void The_lever_at_the_bottom_turns_it_off_and_stays_there()
    {
        var rig = new Rig();
        rig.List(Light(brightness: 128));
        rig.Touch();
        rig.Lever(300);
        rig.Lever(0);
        rig.Lever(0);
        rig.Commands(On(77));
        rig.After(HomeAssistantLights.CommandInterval);
        rig.Commands(TurnOff);
        rig.List(Light(brightness: 77)); // the answer to a place the hand passed on its way down
        rig.List(Off());
        rig.Touch(false);
        rig.Link.Sent.Clear();
        rig.After(HomeAssistantLights.Settle);
        rig.Board(); // the motor does not take it back up
        Assert.Equal(new ChannelSnapshot(true, "Desk", 0, true, false, Desk, SlotKind.Light), rig.Fader);

        // The button brings it back at the brightness it was last seen lit at, and the lever goes there.
        rig.Press();
        rig.Commands(On(77));
        rig.List(Light(brightness: 77));
        Assert.Equal(new ChannelSnapshot(true, "Desk", 302, false, false, Desk, SlotKind.Light), rig.Fader);
    }

    [Fact]
    public void A_lever_moved_on_a_light_that_is_off_turns_it_on_at_that_brightness()
    {
        var rig = new Rig();
        rig.List(Light(brightness: 128));
        rig.List(Off());
        rig.Touch();
        rig.Lever(700);
        rig.Commands(On(179));
        rig.After(HomeAssistantLights.CommandInterval);
        rig.Lever(505); // on its way: the answer is not in yet, and the light is taken as on
        rig.Commands(On(129));
    }

    [Fact]
    public void A_hand_that_rests_on_the_lever_of_a_light_that_is_off_does_not_light_it()
    {
        var rig = new Rig();
        rig.List(Light(brightness: 128));
        rig.List(Off());
        rig.Touch();
        rig.Lever(505);
        rig.Lever(497);
        rig.Lever(502 + HomeAssistantLights.WakeTravel - 1);
        rig.Touch(false);
        rig.After(TimeSpan.FromSeconds(2));
        rig.Commands();
        rig.Touch();
        rig.Lever(502 + HomeAssistantLights.WakeTravel);
        rig.Commands(On(133));
    }

    [Fact]
    public void The_button_turns_it_off_and_on_again_at_the_brightness_it_had()
    {
        var rig = new Rig();
        rig.List(Light(brightness: 128));
        rig.Link.Sent.Clear();
        rig.Press();
        rig.Commands(TurnOff);
        rig.Board(); // the fader waits for the light's answer
        rig.List(Off());
        Assert.True(rig.Fader.Muted);
        rig.After(TimeSpan.FromSeconds(3));
        rig.Press();
        rig.Commands(On(128));
        rig.List(Light(brightness: 128));
        Assert.Equal(new ChannelSnapshot(true, "Desk", 502, false, false, Desk, SlotKind.Light), rig.Fader);
    }

    [Fact]
    public void A_light_that_cannot_dim_is_switched_at_the_middle_and_rests_at_an_end()
    {
        var rig = new Rig();
        rig.List(Off(dimmable: false));
        Assert.Equal(0, rig.Fader.Level);
        rig.Touch();
        rig.Lever(499);
        rig.Commands();
        rig.Lever(500);
        rig.Lever(800);
        rig.Commands(TurnOn);
        rig.List(Light(brightness: 255, dimmable: false));
        rig.Touch(false);
        rig.Link.Sent.Clear();
        rig.After(HomeAssistantLights.Settle);
        rig.Board(new Level(4, 1000));
        rig.Touch();
        rig.Lever(300);
        rig.Commands(TurnOff);
        rig.After(TimeSpan.FromSeconds(2));
        rig.Press(); // still on, as far as Home Assistant has said
        rig.Commands(TurnOff);
        rig.List(Off(dimmable: false));
        rig.After(TimeSpan.FromSeconds(2));
        rig.Press();
        rig.Commands(TurnOn);
    }

    // ---- The button's light ---------------------------------------------------------

    [Fact]
    public void Its_button_is_lit_while_the_light_is_on_and_the_board_does_that_by_itself()
    {
        static int Lit(FaderView fader) =>
            LedLook.BrightnessAt(fader.Led, fader.LedBrightness, LedLook.Marks(fader.Kind, fader.Muted), milliseconds: 0);

        var rig = new Rig();
        rig.List(Light(brightness: 128));
        rig.Board(new Slot(4, true, 502, false, "Desk", SlotKind.Light)); // it is told the kind, and no LED message
        Assert.Equal(100, Lit(rig.Engine.Snapshot().Faders[4]));
        rig.List(Off());
        rig.Board(new Mute(4, true));
        Assert.Equal(0, Lit(rig.Engine.Snapshot().Faders[4]));
        Assert.Equal(0, Lit(rig.Engine.Snapshot().Faders[1])); // Firefox, not muted
    }

    [Fact]
    public void The_looks_from_the_settings_are_the_other_way_about_for_a_light()
    {
        var rig = new Rig();
        rig.Engine.Configure(
            new MixerSettings { Faders = new Dictionary<int, string> { [4] = Desk }, Led = new LedLook(LedMode.Pulse, LedMode.On, 80, 15) }, T0);
        rig.Link.Sent.Clear();
        rig.List(Light(brightness: 128));
        rig.Board(new Slot(4, true, 502, false, "Desk", SlotKind.Light), new Led(4, LedMode.Pulse, 80));
        rig.List(Off());
        rig.Board(new Mute(4, true), new Led(4, LedMode.On, 15));
    }

    // ---- From the window ------------------------------------------------------------

    [Fact]
    public void A_light_on_no_fader_is_set_and_switched_from_the_window()
    {
        var rig = new Rig();
        rig.List(Light("light.bed", "Bed"));
        Assert.True(rig.Engine.MoveSource("light.bed", 1000, rig.Now));
        rig.Commands("""{"id":"light.bed","on":true,"brightness":255}""");
        rig.After(TimeSpan.FromSeconds(2));
        Assert.True(rig.Engine.ToggleSource("light.bed", rig.Now));
        rig.Commands("""{"id":"light.bed","on":false}""");
        Assert.False(rig.Engine.MoveSource("light.none", 500, rig.Now));
        Assert.False(rig.Engine.ToggleSource("light.none", rig.Now));
    }

    [Fact]
    public void A_light_on_a_fader_takes_its_motor_along_and_a_hand_there_wins()
    {
        var rig = new Rig();
        rig.List(Light());
        rig.Link.Sent.Clear();
        Assert.True(rig.Engine.MoveSource(Desk, 1000, rig.Now));
        rig.Commands(On(255));
        rig.Board(new Level(4, 1000));
        rig.Touch();
        Assert.False(rig.Engine.MoveSource(Desk, 100, rig.Now));
        rig.Commands();
    }
}
