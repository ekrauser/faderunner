using System.Globalization;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Tests;

public class MixerEngineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeAudio : IAudioControl
    {
        public List<string> Calls { get; } = [];

        public void SetMasterVolume(double volume) => Calls.Add("master volume " + Format(volume));

        public void SetMasterMute(bool muted) => Calls.Add("master mute " + (muted ? "on" : "off"));

        public void SetMicVolume(double volume) => Calls.Add("mic volume " + Format(volume));

        public void SetMicMute(bool muted) => Calls.Add("mic mute " + (muted ? "on" : "off"));

        public void SetAppVolume(string key, double volume) => Calls.Add(key + " volume " + Format(volume));

        public void SetAppMute(string key, bool muted) => Calls.Add(key + " mute " + (muted ? "on" : "off"));

        private static string Format(double volume) => volume.ToString("0.000", CultureInfo.InvariantCulture);
    }

    private sealed class FakeLink : IDeviceLink
    {
        public List<Message> Sent { get; } = [];

        public int Resets { get; private set; }

        public void Send(Message message) => Sent.Add(message);

        public void Reset() => Resets++;
    }

    private sealed class Rig
    {
        public FakeAudio Audio { get; } = new();

        public FakeLink Link { get; } = new();

        public MixerEngine Engine { get; }

        /// <summary>What the engine wrote to the app's log.</summary>
        public List<string> Log { get; } = [];

        public Rig(AllocatorOptions? options = null, int ledBrightness = 100)
        {
            Engine = new MixerEngine(Audio, Link, new SlotAllocator(options), Log.Add, ledBrightness);
        }

        /// <summary>Master at 50 %, Firefox playing at 80 %, device connected and fully told.</summary>
        public static Rig Connected()
        {
            var rig = new Rig();
            rig.Engine.OnAudio(new MasterChanged(0.5, false, "Speakers"), T0);
            rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, false, true), T0);
            rig.Engine.OnLinkOpened(T0);
            rig.Engine.OnDevice(new DeviceHello(ProtocolConstants.Version, "test", 5), T0);
            rig.Link.Sent.Clear();
            return rig;
        }

        /// <summary>The same, with a microphone at 70 % and the master fader moved onto it.</summary>
        public static Rig OnTheMicrophone()
        {
            Rig rig = Connected();
            rig.Engine.OnAudio(new MicChanged(0.7, false, "Microphone (Yeti)"), T0);
            Assert.True(rig.Engine.ToggleMasterLayer(T0));
            rig.Engine.Tick(T0 + MixerEngine.SwitchBlink);   // the confirming blink is over
            rig.Link.Sent.Clear();
            return rig;
        }

        /// <summary>A button pressed and let go again a tenth of a second later.</summary>
        public void Tap(int channel, DateTimeOffset at)
        {
            Engine.OnDevice(new Button(channel, true), at);
            Engine.OnDevice(new Button(channel, false), at.AddMilliseconds(100));
        }

        /// <summary>A button held until the engine's clock says it is a long press, then let go.</summary>
        public void Hold(int channel, DateTimeOffset at)
        {
            Engine.OnDevice(new Button(channel, true), at);
            Engine.Tick(at + MixerEngine.LongPress);
            Engine.OnDevice(new Button(channel, false), at + MixerEngine.LongPress + TimeSpan.FromMilliseconds(200));
        }

        /// <summary>Asserts exactly these messages went to the device since the last check.</summary>
        public void ExpectSent(params Message[] expected)
        {
            Message[] actual = Link.Sent.ToArray();
            Link.Sent.Clear();
            Assert.Equal<Message>(expected, actual);
        }

        /// <summary>Asserts exactly these calls were made to Windows since the last check.</summary>
        public void ExpectCalls(params string[] expected)
        {
            string[] actual = Audio.Calls.ToArray();
            Audio.Calls.Clear();
            Assert.Equal<string>(expected, actual);
        }
    }

    [Fact]
    public void Opening_the_link_sends_hello_and_repeats_it_every_second_until_answered()
    {
        var rig = new Rig();
        rig.Engine.OnLinkOpened(T0);
        rig.ExpectSent(new Hello(ProtocolConstants.Version));

        rig.Engine.Tick(T0.AddMilliseconds(500));
        rig.ExpectSent();

        rig.Engine.Tick(T0.AddMilliseconds(1000));
        rig.ExpectSent(new Hello(ProtocolConstants.Version));
    }

    [Fact]
    public void After_the_handshake_every_channel_is_described()
    {
        var rig = new Rig();
        rig.Engine.OnAudio(new MasterChanged(0.5, false, "Speakers"), T0);
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, true, true), T0);
        rig.Engine.OnLinkOpened(T0);
        rig.Link.Sent.Clear();

        rig.Engine.OnDevice(new DeviceHello(ProtocolConstants.Version, "test", 5), T0);

        Assert.True(rig.Engine.Connected);
        rig.ExpectSent(
            new Slot(0, true, 500, false, "Speakers", SlotKind.Output),
            new Slot(1, true, 800, true, "Firefox"),
            new Slot(2, false, 0, false, ""),
            new Slot(3, false, 0, false, ""),
            new Slot(4, false, 0, false, ""));
    }

    [Fact]
    public void Nothing_is_sent_before_the_handshake()
    {
        var rig = new Rig();
        rig.Engine.OnAudio(new MasterChanged(0.5, false, "Speakers"), T0);
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, false, true), T0);
        rig.ExpectSent();
    }

    [Fact]
    public void A_device_with_another_protocol_version_is_left_alone()
    {
        var rig = new Rig();
        rig.Engine.OnLinkOpened(T0);
        rig.Link.Sent.Clear();

        rig.Engine.OnDevice(new DeviceHello(1, "old", 5), T0);

        Assert.False(rig.Engine.Connected);
        rig.ExpectSent();
    }

    [Fact]
    public void A_volume_change_in_Windows_moves_the_fader()
    {
        var rig = Rig.Connected();
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.425, false, true), T0);
        rig.ExpectSent(new Level(1, 425));

        rig.Engine.OnAudio(new MasterChanged(0.31, false, "Speakers"), T0);
        rig.ExpectSent(new Level(0, 310));
    }

    [Fact]
    public void An_unchanged_level_is_not_sent_again()
    {
        var rig = Rig.Connected();
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, false, false), T0);
        rig.ExpectSent();
    }

    [Fact]
    public void A_mute_in_Windows_reaches_the_device()
    {
        var rig = Rig.Connected();
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, true, true), T0);
        rig.ExpectSent(new Mute(1, true));
    }

    [Fact]
    public void Moving_a_fader_sets_the_volume_and_is_not_echoed_back()
    {
        var rig = Rig.Connected();
        rig.Engine.OnDevice(new Touch(1, true), T0);
        rig.Engine.OnDevice(new Position(1, 575), T0);
        rig.ExpectCalls("firefox.exe volume 0.575");

        // Windows reports the change the app just made.
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.575, false, true), T0);
        rig.ExpectSent();
    }

    [Fact]
    public void Moving_the_master_fader_sets_the_master_volume()
    {
        var rig = Rig.Connected();
        rig.Engine.OnDevice(new Touch(0, true), T0);
        rig.Engine.OnDevice(new Position(0, 250), T0);
        rig.ExpectCalls("master volume 0.250");
    }

    [Fact]
    public void While_a_fader_is_touched_Windows_changes_are_held_back_until_release()
    {
        var rig = Rig.Connected();
        rig.Engine.OnDevice(new Touch(1, true), T0);

        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.2, false, true), T0);
        rig.ExpectSent();

        rig.Engine.OnDevice(new Touch(1, false), T0);
        rig.ExpectSent(new Level(1, 200));
    }

    [Fact]
    public void On_release_the_fader_is_told_where_Windows_ended_up()
    {
        var rig = Rig.Connected();
        rig.Engine.OnDevice(new Touch(0, true), T0);
        rig.Engine.OnDevice(new Position(0, 575), T0);
        // Windows snapped the master volume to its own step.
        rig.Engine.OnAudio(new MasterChanged(0.58, false, "Speakers"), T0);
        rig.ExpectSent();

        rig.Engine.OnDevice(new Touch(0, false), T0);
        rig.ExpectSent(new Level(0, 580));
    }

    [Fact]
    public void A_fader_with_no_program_does_nothing_for_the_lever_or_a_short_press()
    {
        var rig = Rig.Connected();
        rig.Engine.OnDevice(new Touch(3, true), T0);
        rig.Engine.OnDevice(new Position(3, 900), T0);
        rig.Tap(3, T0);
        rig.Engine.OnDevice(new Touch(3, false), T0);
        rig.ExpectCalls();
        rig.ExpectSent();
    }

    [Fact]
    public void A_mute_button_toggles_the_mute_in_Windows_and_the_device_follows_Windows()
    {
        var rig = Rig.Connected();

        rig.Engine.OnDevice(new Button(1, true), T0);
        rig.ExpectCalls();   // nothing happens until the button comes up
        rig.Engine.OnDevice(new Button(1, false), T0.AddMilliseconds(120));
        rig.ExpectCalls("firefox.exe mute on");
        rig.ExpectSent();   // the device is told only once Windows confirms

        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, true, true), T0);
        rig.ExpectSent(new Mute(1, true));

        rig.Tap(1, T0.AddSeconds(1));
        rig.ExpectCalls("firefox.exe mute off");
    }

    [Fact]
    public void The_master_mute_button_toggles_the_master_mute()
    {
        var rig = Rig.Connected();
        rig.Tap(0, T0);
        rig.ExpectCalls("master mute on");
    }

    [Fact]
    public void A_new_program_fills_the_next_fader()
    {
        var rig = Rig.Connected();
        rig.Engine.OnAudio(new AppChanged("game.exe", "Some Game", 1.0, false, true), T0);
        rig.ExpectSent(new Slot(2, true, 1000, false, "Some Game"));
    }

    [Fact]
    public void A_program_that_ends_empties_its_fader()
    {
        var rig = Rig.Connected();
        rig.Engine.OnAudio(new AppRemoved("firefox.exe"), T0);
        rig.ExpectSent(new Slot(1, false, 0, false, ""));
    }

    [Fact]
    public void A_change_of_output_device_empties_the_program_faders()
    {
        var rig = Rig.Connected();
        rig.Engine.OnAudio(new AudioReset(), T0);
        rig.ExpectSent(new Slot(1, false, 0, false, ""));

        rig.Engine.OnAudio(new MasterChanged(0.9, false, "Headphones"), T0);
        rig.ExpectSent(new Slot(0, true, 900, false, "Headphones", SlotKind.Output));
    }

    [Fact]
    public void An_ignored_program_is_invisible()
    {
        var rig = new Rig(new AllocatorOptions { Ignored = new[] { "noisy.exe" } });
        rig.Engine.OnLinkOpened(T0);
        rig.Engine.OnDevice(new DeviceHello(ProtocolConstants.Version, "test", 5), T0);
        rig.Link.Sent.Clear();

        rig.Engine.OnAudio(new AppChanged("noisy.exe", "Noisy", 1.0, false, true), T0);

        rig.ExpectSent();
        Assert.False(rig.Engine.GetChannel(1).Assigned);
    }

    [Fact]
    public void The_app_pings_every_two_seconds()
    {
        var rig = Rig.Connected();
        rig.Engine.Tick(T0.AddSeconds(1));
        rig.ExpectSent();

        rig.Engine.Tick(T0.AddSeconds(2));
        rig.ExpectSent(new Ping());
    }

    [Fact]
    public void A_device_that_stops_answering_is_reconnected()
    {
        var rig = Rig.Connected();
        rig.Engine.OnDevice(new Pong(), T0.AddSeconds(2));

        rig.Engine.Tick(T0.AddSeconds(8));     // 6 s since the last pong: still inside the limit
        Assert.True(rig.Engine.Connected);
        Assert.Equal(0, rig.Link.Resets);

        rig.Engine.Tick(T0.AddSeconds(8.5));
        Assert.False(rig.Engine.Connected);
        Assert.Equal(1, rig.Link.Resets);
    }

    [Fact]
    public void After_a_reconnect_everything_is_sent_again()
    {
        var rig = Rig.Connected();
        rig.Engine.OnLinkClosed();
        rig.Engine.OnLinkOpened(T0);
        rig.Link.Sent.Clear();

        rig.Engine.OnDevice(new DeviceHello(ProtocolConstants.Version, "test", 5), T0);

        Assert.Equal(5, rig.Link.Sent.Count);
        Assert.All(rig.Link.Sent, m => Assert.IsType<Slot>(m));
    }

    [Fact]
    public void A_long_program_name_is_cut_once_and_does_not_resend()
    {
        var rig = Rig.Connected();
        string longName = "A Very Long Program Name That Will Not Fit";
        rig.Engine.OnAudio(new AppChanged("long.exe", longName, 0.5, false, true), T0);
        rig.ExpectSent(new Slot(2, true, 500, false, "A Very Long Program Name"));

        // The same program reported again must not look like a rename.
        rig.Engine.OnAudio(new AppChanged("long.exe", longName, 0.5, false, true), T0);
        rig.ExpectSent();
    }

    // ---- Buttons --------------------------------------------------------------------

    [Fact]
    public void A_button_held_for_half_a_second_does_not_mute()
    {
        var rig = Rig.Connected();
        rig.Hold(1, T0);
        rig.ExpectCalls();
        Assert.True(rig.Engine.IsPicking(1)); // PickingTests has the rest
    }

    [Fact]
    public void A_long_hold_counts_even_if_the_clock_never_ticked_while_it_was_down()
    {
        var rig = Rig.Connected();
        rig.Engine.OnDevice(new Button(1, true), T0);
        rig.Engine.OnDevice(new Button(1, false), T0.AddMilliseconds(800));
        rig.ExpectCalls();
    }

    [Fact]
    public void A_press_just_short_of_half_a_second_is_still_a_short_press()
    {
        var rig = Rig.Connected();
        rig.Engine.OnDevice(new Button(1, true), T0);
        rig.Engine.Tick(T0.AddMilliseconds(499));
        rig.Engine.OnDevice(new Button(1, false), T0.AddMilliseconds(499));
        rig.ExpectCalls("firefox.exe mute on");
    }

    [Fact]
    public void A_release_with_no_press_before_it_does_nothing()
    {
        var rig = Rig.Connected();
        rig.Engine.OnDevice(new Button(1, false), T0);
        rig.ExpectCalls();
    }

    [Fact]
    public void A_press_is_dropped_when_the_fader_changes_hands_under_it()
    {
        var rig = Rig.Connected();
        rig.Engine.OnDevice(new Button(1, true), T0);
        rig.Engine.OnAudio(new AppRemoved("firefox.exe"), T0);
        rig.Engine.OnAudio(new AppChanged("game.exe", "Some Game", 1.0, false, true), T0);
        Assert.Equal("game.exe", rig.Engine.GetChannel(1).Key);

        rig.Engine.OnDevice(new Button(1, false), T0.AddMilliseconds(100));
        rig.ExpectCalls();   // the finger went down for Firefox; the game is not muted
    }

    [Fact]
    public void A_press_is_forgotten_across_a_reconnect()
    {
        var rig = Rig.Connected();
        rig.Engine.OnDevice(new Button(1, true), T0);
        rig.Engine.OnDevice(new DeviceHello(ProtocolConstants.Version, "test", 5), T0.AddMilliseconds(50));
        rig.Engine.OnDevice(new Button(1, false), T0.AddMilliseconds(100));
        rig.ExpectCalls();
    }

    // ---- The master fader: output and microphone ---------------------------------------

    [Fact]
    public void The_microphone_is_not_shown_until_it_is_asked_for()
    {
        var rig = Rig.Connected();
        rig.Engine.OnAudio(new MicChanged(0.7, false, "Microphone (Yeti)"), T0);
        rig.ExpectSent();
        Assert.False(rig.Engine.MasterIsMic);
        Assert.Equal("Speakers", rig.Engine.GetChannel(0).Name);
    }

    [Fact]
    public void Holding_the_master_button_moves_the_master_fader_to_the_microphone()
    {
        var rig = Rig.Connected();
        rig.Engine.OnAudio(new MicChanged(0.7, false, "Microphone (Yeti)"), T0);

        rig.Engine.OnDevice(new Button(0, true), T0);
        rig.Engine.Tick(T0.AddMilliseconds(499));
        rig.ExpectSent();

        // At half a second it switches, while the button is still down, and the LED blinks to say so.
        rig.Engine.Tick(T0.AddMilliseconds(500));
        Assert.True(rig.Engine.MasterIsMic);
        rig.ExpectSent(
            new Slot(0, true, 700, false, "Microphone (Yeti)", SlotKind.Microphone),
            new Led(0, LedMode.BlinkFast, 100));

        // Letting go does nothing more: no mute, no second switch.
        rig.Engine.OnDevice(new Button(0, false), T0.AddMilliseconds(900));
        rig.ExpectCalls();
        rig.ExpectSent();

        // The blink ends by itself and the LED shows the microphone's mute.
        rig.Engine.Tick(T0.AddMilliseconds(500) + MixerEngine.SwitchBlink);
        rig.ExpectSent(new Led(0, LedMode.FollowMute, 100));
    }

    [Fact]
    public void On_the_microphone_the_fader_and_the_button_work_the_microphone()
    {
        var rig = Rig.OnTheMicrophone();

        rig.Engine.OnDevice(new Touch(0, true), T0);
        rig.Engine.OnDevice(new Position(0, 300), T0);
        rig.ExpectCalls("mic volume 0.300");
        rig.Engine.OnDevice(new Touch(0, false), T0);
        rig.ExpectSent(new Level(0, 300));

        rig.Tap(0, T0.AddSeconds(5));
        rig.ExpectCalls("mic mute on");
        rig.Engine.OnAudio(new MicChanged(0.3, true, "Microphone (Yeti)"), T0);
        rig.ExpectSent(new Mute(0, true));

        // A program changing the microphone level moves the fader.
        rig.Engine.OnAudio(new MicChanged(0.45, true, "Microphone (Yeti)"), T0);
        rig.ExpectSent(new Level(0, 450));
    }

    [Fact]
    public void On_the_microphone_the_output_device_changes_out_of_sight()
    {
        var rig = Rig.OnTheMicrophone();
        rig.Engine.OnAudio(new MasterChanged(0.9, true, "Speakers"), T0);
        rig.ExpectSent();

        // Switching back shows what the output device is now.
        Assert.True(rig.Engine.ToggleMasterLayer(T0.AddSeconds(10)));
        Assert.False(rig.Engine.MasterIsMic);
        rig.ExpectSent(
            new Slot(0, true, 900, true, "Speakers", SlotKind.Output),
            new Led(0, LedMode.BlinkFast, 100));
    }

    [Fact]
    public void Holding_the_master_button_again_goes_back_to_the_output()
    {
        var rig = Rig.OnTheMicrophone();
        rig.Hold(0, T0.AddSeconds(1));
        Assert.False(rig.Engine.MasterIsMic);
        rig.ExpectSent(
            new Slot(0, true, 500, false, "Speakers", SlotKind.Output),
            new Led(0, LedMode.BlinkFast, 100));
        rig.ExpectCalls();
    }

    [Fact]
    public void With_no_recording_device_the_master_fader_stays_on_the_output()
    {
        var rig = Rig.Connected();
        rig.Log.Clear();
        rig.Hold(0, T0);
        Assert.False(rig.Engine.MasterIsMic);
        rig.ExpectSent();
        rig.ExpectCalls();   // and the long press did not mute either
        // The long press was acted on once, while the button was down, and not again at the release.
        Assert.Single(rig.Log, line => line.Contains("No recording device"));
        Assert.False(rig.Engine.ToggleMasterLayer(T0));
    }

    [Fact]
    public void A_microphone_that_goes_away_gives_the_master_fader_back_to_the_output()
    {
        var rig = Rig.OnTheMicrophone();
        rig.Engine.OnAudio(new MicGone(), T0.AddSeconds(10));
        Assert.False(rig.Engine.MasterIsMic);
        rig.ExpectSent(new Slot(0, true, 500, false, "Speakers", SlotKind.Output));
    }

    [Fact]
    public void A_different_microphone_is_shown_by_name()
    {
        var rig = Rig.OnTheMicrophone();
        rig.Engine.OnAudio(new MicChanged(0.2, false, "Headset Microphone"), T0);
        rig.ExpectSent(new Slot(0, true, 200, false, "Headset Microphone", SlotKind.Microphone));
    }

    [Fact]
    public void The_microphone_layer_survives_a_reconnect()
    {
        var rig = Rig.OnTheMicrophone();
        rig.Engine.OnLinkClosed();
        rig.Engine.OnLinkOpened(T0);
        rig.Link.Sent.Clear();

        rig.Engine.OnDevice(new DeviceHello(ProtocolConstants.Version, "test", 5), T0);

        Assert.Equal(new Slot(0, true, 700, false, "Microphone (Yeti)", SlotKind.Microphone), rig.Link.Sent[0]);
    }

    // ---- A fader that changes hands under a finger ---------------------------------------

    [Fact]
    public void A_finger_on_the_master_fader_during_the_switch_does_not_set_the_microphone_level()
    {
        var rig = Rig.Connected();
        rig.Engine.OnAudio(new MicChanged(0.7, false, "Microphone (Yeti)"), T0);
        rig.Engine.OnDevice(new Touch(0, true), T0);
        rig.Engine.OnDevice(new Position(0, 900), T0);
        rig.ExpectCalls("master volume 0.900");

        rig.Hold(0, T0);
        Assert.True(rig.Engine.MasterIsMic);
        rig.Link.Sent.Clear();

        // The finger is still where it was for the speakers.
        rig.Engine.OnDevice(new Position(0, 905), T0.AddSeconds(1));
        rig.Engine.OnDevice(new Position(0, 910), T0.AddSeconds(1));
        rig.ExpectCalls();

        // It lifts: the fader goes to the microphone's own level.
        rig.Engine.OnDevice(new Touch(0, false), T0.AddSeconds(2));
        rig.ExpectCalls();
        rig.ExpectSent(new Level(0, 700));

        // A new touch is meant for the microphone.
        rig.Engine.OnDevice(new Touch(0, true), T0.AddSeconds(3));
        rig.Engine.OnDevice(new Position(0, 650), T0.AddSeconds(3));
        rig.ExpectCalls("mic volume 0.650");
    }

    [Fact]
    public void A_program_that_takes_over_a_touched_fader_is_not_set_from_the_finger()
    {
        var rig = Rig.Connected();
        rig.Engine.OnDevice(new Touch(1, true), T0);
        rig.Engine.OnAudio(new AppRemoved("firefox.exe"), T0);
        rig.Engine.OnAudio(new AppChanged("game.exe", "Some Game", 1.0, false, true), T0);
        rig.ExpectSent(
            new Slot(1, false, 0, false, ""),
            new Slot(1, true, 1000, false, "Some Game"));

        rig.Engine.OnDevice(new Position(1, 200), T0);
        rig.ExpectCalls();

        rig.Engine.OnDevice(new Position(1, 190), T0);
        rig.Engine.OnDevice(new Touch(1, false), T0);
        rig.ExpectCalls();
        rig.ExpectSent(new Level(1, 1000));

        rig.Engine.OnDevice(new Touch(1, true), T0);
        rig.Engine.OnDevice(new Position(1, 200), T0);
        rig.ExpectCalls("game.exe volume 0.200");
    }

    // ---- Level meters ------------------------------------------------------------------

    private static MeterReading Reading(StereoPeak master, StereoPeak mic = default, params (string Key, StereoPeak Peak)[] programs) =>
        new(master, mic, programs.ToDictionary(p => p.Key, p => p.Peak, StringComparer.OrdinalIgnoreCase));

    [Fact]
    public void Each_fader_gets_the_meter_of_what_it_controls()
    {
        var rig = Rig.Connected();
        rig.Engine.OnMeters(Reading(new StereoPeak(1.0, 0.5), default, ("firefox.exe", new StereoPeak(0.1, 0.0))));
        rig.ExpectSent(new Meter(100, 87, 58, 0, 0, 0, 0, 0, 0, 0));
    }

    [Fact]
    public void Silence_is_sent_once_and_then_nothing()
    {
        var rig = Rig.Connected();
        rig.Engine.OnMeters(MeterReading.Silent);
        rig.ExpectSent();   // the device starts with empty meters

        rig.Engine.OnMeters(Reading(new StereoPeak(0.5, 0.5)));
        rig.Engine.OnMeters(Reading(new StereoPeak(0.5, 0.5)));
        rig.ExpectSent(
            new Meter(87, 87, 0, 0, 0, 0, 0, 0, 0, 0),
            new Meter(87, 87, 0, 0, 0, 0, 0, 0, 0, 0));   // a steady level is repeated: the device times out without it

        rig.Engine.OnMeters(MeterReading.Silent);
        rig.Engine.OnMeters(MeterReading.Silent);
        rig.ExpectSent(new Meter(0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
    }

    [Fact]
    public void A_muted_channel_shows_no_meter()
    {
        var rig = Rig.Connected();
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, true, true), T0);
        rig.Engine.OnAudio(new MasterChanged(0.5, true, "Speakers"), T0);
        rig.Link.Sent.Clear();

        rig.Engine.OnMeters(Reading(new StereoPeak(1.0, 1.0), default, ("firefox.exe", new StereoPeak(1.0, 1.0))));
        rig.ExpectSent();
    }

    [Fact]
    public void A_program_with_no_fader_has_no_meter()
    {
        var rig = Rig.Connected();
        rig.Engine.OnMeters(Reading(default, default, ("elsewhere.exe", new StereoPeak(1.0, 1.0))));
        rig.ExpectSent();
    }

    [Fact]
    public void On_the_microphone_the_master_meter_is_the_microphone()
    {
        var rig = Rig.OnTheMicrophone();
        rig.Engine.OnMeters(Reading(new StereoPeak(1.0, 1.0), new StereoPeak(0.1, 0.1)));
        rig.ExpectSent(new Meter(58, 58, 0, 0, 0, 0, 0, 0, 0, 0));
    }

    [Fact]
    public void No_meters_are_sent_before_the_handshake()
    {
        var rig = new Rig();
        rig.Engine.OnAudio(new MasterChanged(0.5, false, "Speakers"), T0);
        rig.Engine.OnLinkOpened(T0);
        rig.Link.Sent.Clear();
        rig.Engine.OnMeters(Reading(new StereoPeak(1.0, 1.0)));
        rig.ExpectSent();
    }

    [Theory]
    [InlineData(1.0, 100)]
    [InlineData(2.0, 100)]       // over full scale is a full bar
    [InlineData(0.5, 87)]        // -6 dB
    [InlineData(0.1, 58)]        // -20 dB
    [InlineData(0.01, 17)]       // -40 dB
    [InlineData(0.00398, 0)]     // -48 dB: the bottom of the scale
    [InlineData(0.0001, 0)]
    [InlineData(0.0, 0)]
    [InlineData(-0.5, 0)]
    [InlineData(double.NaN, 0)]
    public void The_meter_scale_is_even_in_decibels(double peak, int bar)
    {
        Assert.Equal(bar, ProtocolConstants.ToMeter(peak));
    }

    // ---- Button LEDs -------------------------------------------------------------------

    [Fact]
    public void With_nothing_set_no_LED_message_is_needed()
    {
        // The device lights each LED from the mute by itself.
        var rig = Rig.Connected();
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, true, true), T0);
        rig.ExpectSent(new Mute(1, true));
    }

    [Fact]
    public void A_dimmer_setting_follows_every_slot()
    {
        var rig = new Rig(ledBrightness: 40);
        rig.Engine.OnAudio(new MasterChanged(0.5, false, "Speakers"), T0);
        rig.Engine.OnLinkOpened(T0);
        rig.Link.Sent.Clear();

        rig.Engine.OnDevice(new DeviceHello(ProtocolConstants.Version, "test", 5), T0);
        rig.ExpectSent(
            new Slot(0, true, 500, false, "Speakers", SlotKind.Output), new Led(0, LedMode.FollowMute, 40),
            new Slot(1, false, 0, false, ""), new Led(1, LedMode.FollowMute, 40),
            new Slot(2, false, 0, false, ""), new Led(2, LedMode.FollowMute, 40),
            new Slot(3, false, 0, false, ""), new Led(3, LedMode.FollowMute, 40),
            new Slot(4, false, 0, false, ""), new Led(4, LedMode.FollowMute, 40));

        // A slot puts the device's LED back to full, so the setting is said again after it.
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, false, true), T0);
        rig.ExpectSent(new Slot(1, true, 800, false, "Firefox"), new Led(1, LedMode.FollowMute, 40));

        // A level or a mute leaves it alone.
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.6, true, true), T0);
        rig.ExpectSent(new Level(1, 600), new Mute(1, true));
    }

    [Fact]
    public void An_LED_can_be_taken_over_and_given_back()
    {
        var rig = Rig.Connected();
        rig.Engine.SetLed(3, LedMode.Pulse);   // a fader with no program: the LED is still ours to use
        rig.ExpectSent(new Led(3, LedMode.Pulse, 100));

        rig.Engine.SetLed(3, LedMode.Pulse);
        rig.ExpectSent();   // already so

        rig.Engine.ClearLed(3);
        rig.ExpectSent(new Led(3, LedMode.FollowMute, 100));
    }

    [Fact]
    public void A_timed_LED_pattern_ends_by_itself()
    {
        var rig = Rig.Connected();
        rig.Engine.SetLed(1, LedMode.BlinkSlow, T0.AddSeconds(1));
        rig.ExpectSent(new Led(1, LedMode.BlinkSlow, 100));

        rig.Engine.Tick(T0.AddMilliseconds(900));
        rig.ExpectSent();

        rig.Engine.Tick(T0.AddSeconds(1));
        rig.ExpectSent(new Led(1, LedMode.FollowMute, 100));
    }

    [Fact]
    public void A_takeover_ends_when_the_fader_changes_hands()
    {
        var rig = Rig.Connected();
        rig.Engine.SetLed(1, LedMode.On);
        rig.Link.Sent.Clear();

        // The slot alone does it: it puts the device's LED back to following the mute.
        rig.Engine.OnAudio(new AppRemoved("firefox.exe"), T0);
        rig.ExpectSent(new Slot(1, false, 0, false, ""));
    }

    [Fact]
    public void A_takeover_is_sent_again_after_a_reconnect()
    {
        var rig = Rig.Connected();
        rig.Engine.SetLed(3, LedMode.On);
        rig.Engine.OnLinkClosed();
        rig.Engine.OnLinkOpened(T0);
        rig.Link.Sent.Clear();

        rig.Engine.OnDevice(new DeviceHello(ProtocolConstants.Version, "test", 5), T0);

        Assert.Equal(6, rig.Link.Sent.Count);
        Assert.Equal(new Slot(3, false, 0, false, ""), rig.Link.Sent[3]);
        Assert.Equal(new Led(3, LedMode.On, 100), rig.Link.Sent[4]);
    }

    [Fact]
    public void A_fader_dragged_in_the_window_sets_the_volume_and_moves_the_motor()
    {
        Rig rig = Rig.Connected();
        Assert.True(rig.Engine.Move(1, 300, T0));
        rig.ExpectCalls("firefox.exe volume 0.300");
        rig.ExpectSent(new Level(1, 300));
        Assert.Equal(300, rig.Engine.Snapshot().Faders[1].Level);
    }

    [Fact]
    public void What_Windows_says_of_the_places_it_was_dragged_through_does_not_pull_it_back()
    {
        Rig rig = Rig.Connected();
        rig.Engine.Move(1, 300, T0);
        rig.Engine.Move(1, 500, T0.AddMilliseconds(30));
        rig.Link.Sent.Clear();
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.3, false, true), T0.AddMilliseconds(40));
        rig.ExpectSent();
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.5, false, true), T0.AddMilliseconds(50));
        rig.Engine.Tick(T0.AddSeconds(1));
        Assert.DoesNotContain(rig.Link.Sent, m => m is Level);
        Assert.Equal(500, rig.Engine.Snapshot().Faders[1].Level);

        // Later it follows Windows again.
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.2, false, true), T0.AddSeconds(1));
        Assert.Contains(new Level(1, 200), rig.Link.Sent);
    }

    [Fact]
    public void A_hand_on_the_fader_is_not_overruled_and_an_empty_fader_does_nothing()
    {
        Rig rig = Rig.Connected();
        Assert.False(rig.Engine.Move(3, 300, T0));
        rig.Engine.OnDevice(new Touch(1, true), T0);
        Assert.False(rig.Engine.Move(1, 300, T0));
        rig.ExpectCalls();
        Assert.DoesNotContain(rig.Link.Sent, m => m is Level);
    }

    [Fact]
    public void With_no_board_a_fader_dragged_in_the_window_follows_Windows_again()
    {
        Rig rig = Rig.Connected();
        rig.Engine.OnLinkClosed();
        Assert.True(rig.Engine.Move(1, 300, T0));
        rig.Engine.Tick(T0.AddSeconds(1));
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.7, false, true), T0.AddSeconds(2));
        Assert.Equal(700, rig.Engine.Snapshot().Faders[1].Level);
    }

    [Fact]
    public void The_mute_square_mutes_and_unmutes_and_does_nothing_on_an_empty_fader()
    {
        Rig rig = Rig.Connected();
        Assert.False(rig.Engine.ToggleMute(3, T0));
        rig.ExpectCalls();
        Assert.True(rig.Engine.ToggleMute(1, T0));
        rig.ExpectCalls("firefox.exe mute on");
        rig.Engine.OnAudio(new AppChanged("firefox.exe", "Firefox", 0.8, true, true), T0);
        Assert.True(rig.Engine.Snapshot().Faders[1].Muted);
        Assert.Contains(new Mute(1, true), rig.Link.Sent);
        Assert.True(rig.Engine.ToggleMute(1, T0));
        rig.ExpectCalls("firefox.exe mute off");
    }
}
