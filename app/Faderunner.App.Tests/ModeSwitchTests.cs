using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Faderunner.App.Ui;
using Faderunner.Core.Mixing;

namespace Faderunner.App.Tests;

/// <summary>The mode switch as a hand, a keyboard and a screen reader meet it, with an engine that answers a moment later.</summary>
public sealed class ModeSwitchTests
{
    private static readonly string[] Ids = ["mixer", "daw", "controls"];

    private static ModeView[] Modes(string? daw = null, string? controls = null) =>
        [new("mixer", "Mixer"), new("daw", "DAW", daw), new("controls", "Controls", controls)];

    private sealed class Rig
    {
        public Rig(ModeView[] modes, string on = "mixer")
        {
            Now = modes;
            On = on;
            Switch = new ModeSwitch(id => Asked.Add(id));
            var host = new Grid { Resources = ThemeTests.Both(Theme.Build(true)) };
            host.Children.Add(Switch);
            ThemeTests.Lay(host);
            Switch.Show(Now, On);
            ThemeTests.Lay(host);
            Host = host;
        }

        public Grid Host { get; }

        public ModeView[] Now { get; set; }

        public string On { get; set; }

        public ModeSwitch Switch { get; }

        public List<string> Asked { get; } = [];

        public ListBox List => Switch.Children.OfType<ListBox>().Single();

        /// <summary>The engine takes up the last mode that was asked for, and the knob comes to rest.</summary>
        public void Settle(bool engineTakesIt = true)
        {
            if (engineTakesIt && Asked.Count > 0)
            {
                On = Asked[^1];
            }
            for (int i = 0; i < 40; i++)
            {
                Switch.Show(Now, On);
                Switch.Step(0.033);
            }
        }

        public void Stands(string id)
        {
            int at = Array.IndexOf(Ids, id);
            Assert.Equal(Switch.Plan.Angles[at], Switch.Angle, 3);
            Assert.Equal(at, List.SelectedIndex);
        }

        public Point Knob(double angle) => DialPlan.At(Switch.Plan.Centre, angle, 18);

        public void Click()
        {
            Switch.Press(Knob(0));
            Switch.Release();
        }

        public void Wheel(int delta) =>
            Switch.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.MouseWheelEvent });
    }

    [Fact]
    public void A_click_on_the_knob_goes_round_and_so_does_the_wheel() => ThemeTests.OnTheWindowsThread(() =>
    {
        var rig = new Rig(Modes());
        rig.Stands("mixer");
        foreach (string next in new[] { "daw", "controls", "mixer" })
        {
            rig.Click();
            Assert.Equal(next, rig.Asked[^1]);
            rig.Settle();
            rig.Stands(next);
        }
        rig.Asked.Clear();
        rig.Wheel(120);
        rig.Settle();
        rig.Wheel(-120);
        rig.Settle();
        rig.Wheel(-120);
        Assert.Equal(["controls", "mixer", "daw"], rig.Asked);
    });

    [Fact]
    public void A_word_a_mark_and_a_turn_by_hand_choose_too() => ThemeTests.OnTheWindowsThread(() =>
    {
        var rig = new Rig(Modes());
        Rect word = rig.Switch.Plan.Words[2];
        rig.Switch.Press(new Point(word.X + 3, word.Y + 3));
        rig.Settle();
        rig.Stands("controls");
        rig.Switch.Press(DialPlan.At(rig.Switch.Plan.Centre, 60, 38));
        rig.Settle();
        rig.Stands("daw");
        rig.Switch.Press(rig.Knob(100)); // taken anywhere, not only by the pointer
        rig.Switch.Drag(rig.Knob(80));
        rig.Switch.Drag(rig.Knob(55));
        Assert.Equal(15, rig.Switch.Angle, 3);
        rig.Switch.Drag(rig.Knob(-10));
        Assert.Equal(-50, rig.Switch.Angle, 3);
        Assert.Empty(rig.Asked.Skip(2)); // nothing is chosen until it is let go
        rig.Switch.Release();
        rig.Settle();
        rig.Stands("mixer");
    });

    [Fact]
    public void The_knob_stands_where_the_engine_is_whoever_changed_it() => ThemeTests.OnTheWindowsThread(() =>
    {
        var rig = new Rig(Modes());
        rig.On = "controls"; // from the tray menu
        rig.Settle();
        rig.Stands("controls");
        rig.Click();
        rig.Settle(engineTakesIt: false); // refused
        rig.Stands("controls");
        rig.Switch.Press(rig.Knob(180));
        rig.Switch.Drag(rig.Knob(70));
        rig.Switch.Release();
        rig.Settle(engineTakesIt: false);
        rig.Stands("controls");
    });

    [Fact]
    public void A_mode_that_does_not_work_is_passed_over_and_says_why() => ThemeTests.OnTheWindowsThread(() =>
    {
        var rig = new Rig(Modes(daw: "Not now."));
        rig.Switch.Press(new Point(rig.Switch.Plan.Words[1].X + 2, rig.Switch.Plan.Words[1].Y + 2));
        Assert.Empty(rig.Asked);
        rig.Click();
        Assert.Equal(["controls"], rig.Asked);
        rig.Settle();
        rig.Stands("controls");
        rig.Wheel(120);
        Assert.Equal(["controls", "mixer"], rig.Asked);
        var daw = (ListBoxItem)rig.List.Items[1];
        Assert.False(daw.IsEnabled);
        Assert.NotNull(daw.ToolTip);
        Assert.True(ToolTipService.GetShowOnDisabled(daw));

        var none = new Rig(Modes("No board.", "No board."));
        none.Click();
        Assert.Empty(none.Asked);
        Assert.NotNull(none.Switch.Children.OfType<Dial>().Single().ToolTip);
    });

    [Fact]
    public void The_arrow_keys_and_a_screen_reader_find_a_list_of_modes() => ThemeTests.OnTheWindowsThread(() =>
    {
        var rig = new Rig(Modes(daw: "Not now."));
        using var source = new HwndSource(new HwndSourceParameters("test") { WindowStyle = 0 }) { RootVisual = rig.Host };
        void Press(Key key) => ((ListBoxItem)rig.List.Items[0]).RaiseEvent(
            new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Press(Key.Down);
        rig.Settle();
        rig.Stands("controls");
        Press(Key.Left);
        rig.Settle();
        rig.Stands("mixer");
        Press(Key.End);
        rig.Settle();
        rig.Stands("controls");

        AutomationPeer list = UIElementAutomationPeer.CreatePeerForElement(rig.List);
        Assert.Equal("Mode", list.GetName());
        Assert.Equal(AutomationControlType.List, list.GetAutomationControlType());
        List<AutomationPeer> items = list.GetChildren();
        Assert.Equal(["Mixer", "DAW, not available: Not now.", "Controls"], items.Select(i => i.GetName()));
        Assert.Equal([true, false, true], items.Select(i => i.IsEnabled()));
        var choices = items.Select(i => (ISelectionItemProvider)i.GetPattern(PatternInterface.SelectionItem)).ToArray();
        Assert.Equal([false, false, true], choices.Select(c => c.IsSelected));
        choices[0].Select();
        Assert.Equal("mixer", rig.Asked[^1]);
        rig.Settle();
        rig.Stands("mixer");
    });
}
