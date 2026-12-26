using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;
using Faderunner.Core.Settings;

namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

/// <summary>The button lights, and what the displays show.</summary>
internal sealed class LightsPage : Page
{
    private sealed record Light(Lamp Lamp, Scope Trace, ListBox Pattern, Slider Brightness, TextBlock Percent);

    private sealed record NameRow(string Id, TextBlock Own, TextBox Box);

    private static readonly LedMode[] Patterns = [LedMode.Off, LedMode.On, LedMode.BlinkSlow, LedMode.BlinkFast, LedMode.Pulse];
    private static readonly string[] PatternWords = ["Off", "On", "Slow blink", "Fast blink", "Pulse"];

    /// <summary>A slider is written down when it has been still this long.</summary>
    private const double SliderRest = 0.25;

    private readonly ControlHub hub;
    private readonly Light muted;
    private readonly Light live;
    private readonly CheckBox meters;
    private readonly CheckBox nowPlaying;
    private readonly StackPanel names = new();
    private readonly List<NameRow> rows = [];
    private double unsaved = -1;
    private MixerSnapshot? mixerShown;
    private SettingsState? settingsShown;

    public LightsPage(ControlHub hub)
        : base("Lights and displays")
    {
        this.hub = hub;
        muted = Build("while muted", mode => hub.Change(s => s with { Led = s.Led with { Muted = mode } }), out FrameworkElement mutedPanel, "While a fader is muted");
        live = Build("while not muted", mode => hub.Change(s => s with { Led = s.Led with { Live = mode } }), out FrameworkElement livePanel, "While it is not muted");

        meters = Parts.Switch("Show level meters on the displays", on => hub.Change(s => s with { Meters = on }));
        meters.HorizontalAlignment = HorizontalAlignment.Left;
        nowPlaying = Parts.Switch("Show what is playing on the displays", on => hub.Change(s => s with { NowPlaying = on }));
        nowPlaying.HorizontalAlignment = HorizontalAlignment.Left;
        nowPlaying.Margin = new Thickness(0, 14, 0, 0);
        TextBlock playing = Parts.Text("The artist and title a program gives Windows, under its name while it plays. Not every program gives one.", 13, "Soft", wrap: true);
        playing.Margin = new Thickness(29, 4, 0, 0);

        Lay(
            Parts.Heading("Button lights"),
            Parts.Halves(mutedPanel, livePanel),
            Parts.Halves(
                Parts.Stack(Parts.Heading("On the displays"), Parts.Slab(Parts.Stack(meters, nowPlaying, playing), down: 14)),
                Parts.Stack(
                    Parts.Heading("Names on the displays", "A program is shown by the name it gives itself. Type another to use that instead, up to 24 characters. Clear it to go back."),
                    names)));
    }

    public override void Frame(double seconds, long milliseconds)
    {
        MixerSnapshot mixer = hub.Mixer;
        SettingsState settings = hub.Settings;
        if (unsaved >= 0 && (unsaved += seconds) > SliderRest && !muted.Brightness.IsMouseCaptureWithin && !live.Brightness.IsMouseCaptureWithin)
        {
            unsaved = -1;
            int one = (int)muted.Brightness.Value;
            int two = (int)live.Brightness.Value;
            hub.Change(s => s with { Led = s.Led with { Brightness = one, LiveBrightness = two } });
        }
        else if (!ReferenceEquals(settings, settingsShown) && unsaved < 0)
        {
            settingsShown = settings;
            mixerShown = null;
            LedLook led = settings.Settings.Led;
            Show(muted, led.Muted, led.Brightness);
            Show(live, led.Live, led.LiveBrightness);
            meters.Set(settings.Settings.Meters);
            nowPlaying.Set(settings.Settings.NowPlaying);
        }
        Animate(muted, milliseconds);
        Animate(live, milliseconds);

        if (!ReferenceEquals(mixer, mixerShown))
        {
            mixerShown = mixer;
            ShowNames(mixer, settings.Settings);
        }
    }

    public override void Shown(bool shown)
    {
        if (!shown && unsaved >= 0)
        {
            unsaved = SliderRest;
            Frame(1, 0);
        }
    }

    /// <summary>For --demo --shots: two patterns, as if they had been picked.</summary>
    public void Choose(LedMode whileMuted, LedMode whileNot) =>
        hub.Change(s => s with { Led = s.Led with { Muted = whileMuted, Live = whileNot } });

    private Light Build(string name, Action<LedMode> picked, out FrameworkElement panel, string title)
    {
        var lamp = new Lamp { Cursor = Cursors.Hand, ToolTip = Parts.Text("Click for the next pattern") }.Named("Next pattern " + name);
        var trace = new Scope { Margin = new Thickness(12, 0, 0, 0) };
        ListBox pattern = Parts.Segments("Light " + name, PatternWords, i => picked(Patterns[i]));
        lamp.MouseLeftButtonDown += (_, _) => pattern.SelectedIndex = (pattern.SelectedIndex + 1) % Patterns.Length;
        var slider = new Slider { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10 }.Named("Brightness " + name);
        TextBlock percent = Parts.Read("", 16, "Bright");
        percent.TextAlignment = TextAlignment.Right;
        slider.ValueChanged += (_, _) =>
        {
            percent.Set((int)slider.Value + " %");
            if (!Parts.IsBeingSet(slider))
            {
                unsaved = 0;
                if (slider.Value > 0 && pattern.SelectedIndex == 0)
                {
                    pattern.SelectedIndex = 1; // turned up, a light that is off comes on
                }
            }
        };
        Grid brightness = Parts.Columns("*", "58");
        brightness.Children.Add(slider.At(0));
        brightness.Children.Add(percent.At(1));

        TextBlock word = Parts.Label(title);
        word.Margin = new Thickness(0, 0, 0, 10);
        Grid picture = Parts.Columns("auto", "*");
        picture.Margin = new Thickness(0, 0, 0, 14);
        picture.Children.Add(lamp.At(0));
        picture.Children.Add(trace.At(1));
        TextBlock label = Parts.Label("Brightness");
        label.Margin = new Thickness(0, 14, 0, 0);
        panel = Parts.Slab(Parts.Stack(word, picture, pattern, label, brightness), 16, 12);
        return new Light(lamp, trace, pattern, slider, percent);
    }

    private static void Show(Light light, LedMode mode, int brightness)
    {
        light.Pattern.Set(Array.IndexOf(Patterns, mode));
        light.Brightness.Set(brightness);
    }

    private static void Animate(Light light, long milliseconds)
    {
        int pattern = light.Pattern.SelectedIndex;
        LedMode mode = pattern < 0 ? LedMode.Off : Patterns[pattern];
        light.Lamp.Step(mode, (int)light.Brightness.Value, milliseconds);
        light.Trace.Step(mode, (int)light.Brightness.Value, milliseconds);
    }

    private void ShowNames(MixerSnapshot mixer, AppSettings settings)
    {
        var own = new List<(string Id, string Name)>
        {
            (SourceIds.Output, mixer.OutputName ?? "No output device"),
            (SourceIds.Microphone, mixer.MicName ?? "No microphone"),
        };
        own.AddRange(mixer.Programs.Select(p => (p.Key, p.Name)));
        own.AddRange(settings.Names.Keys.Where(id => !own.Exists(o => string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase))).Select(id => (id, id)));

        if (!own.Select(o => o.Id).SequenceEqual(rows.Select(r => r.Id)))
        {
            rows.Clear();
            names.Children.Clear();
            foreach ((string id, _) in own)
            {
                TextBlock its = Parts.Read("", 15, "Bright");
                TextBox box = Parts.Entry("Name shown for " + id, typed => hub.Change(s => s.WithName(id, typed)));
                box.MaxLength = ProtocolConstants.MaxNameBytes;
                Grid line = Parts.Columns("*", "12", "210");
                TextBlock what = Parts.Text(id == SourceIds.Output ? "Output volume" : id == SourceIds.Microphone ? "Microphone" : id, 12, "Soft");
                line.Children.Add(Parts.Stack(its, what).At(0));
                line.Children.Add(box.At(2));
                Border slab = Parts.Slab(line, 12, 6);
                slab.Margin = new Thickness(0, 0, 0, 5);
                names.Children.Add(slab);
                rows.Add(new NameRow(id, its, box));
            }
        }
        for (int i = 0; i < rows.Count; i++)
        {
            rows[i].Own.Set(own[i].Name);
            rows[i].Box.Tag = own[i].Name;
            rows[i].Box.Set(settings.Names.GetValueOrDefault(rows[i].Id, string.Empty));
        }
    }
}
