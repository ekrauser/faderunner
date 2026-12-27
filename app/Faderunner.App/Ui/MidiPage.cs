using System.Globalization;
using Faderunner.Core.Midi;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;
using Faderunner.Core.Settings;

namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Controls;

/// <summary>
/// The two MIDI modes: whether they work now and why not, what a music program has said, how
/// to set one up, and what the five controls send.
/// </summary>
internal sealed class MidiPage : Page
{
    private sealed record Row(TextBox Name, TextBox Lever, TextBox Button, TextBlock Last);

    private readonly ControlHub hub;
    private readonly TextBlock program = Parts.Block("", 20, "Bright");
    private readonly TextBlock heard = Parts.Read("", 13, "Soft");
    private readonly TextBlock board = Parts.Block("", 20, "Bright");
    private readonly TextBlock firmware = Parts.Read("", 13, "Soft");
    private readonly TextBlock mode = Parts.Read("", 13, "Soft");
    private readonly Cable toProgram = new();
    private readonly Cable toBoard = new();
    private readonly TextBlock detail = Parts.Text("", 14, "Soft", wrap: true);
    private readonly TextBlock[] tracks = new TextBlock[MackieSurface.Shown];
    private readonly Button before;
    private readonly Button after;
    private readonly TextBox channel;
    private readonly Row[] rows = new Row[ProtocolConstants.Channels];
    private SettingsState? settingsShown;

    public MidiPage(ControlHub hub)
        : base("MIDI")
    {
        this.hub = hub;
        detail.Margin = new Thickness(0, 12, 0, 0);
        detail.MaxWidth = 900;
        detail.HorizontalAlignment = HorizontalAlignment.Left;

        Grid chain = Parts.Columns("*", "90", "*", "90", "*");
        chain.Margin = new Thickness(0, 18, 0, 0);
        chain.Children.Add(Node("This app", Parts.Block("FADERUNNER", 20, "Bright").Named("Faderunner"), mode).At(0));
        chain.Children.Add(toBoard.At(1));
        chain.Children.Add(Node("MIDI port", board, firmware).At(2));
        chain.Children.Add(toProgram.At(3));
        chain.Children.Add(Node("Music program", program, heard).At(4));

        // The DAW mode.
        Grid strips = Parts.Columns("*", "8", "*", "8", "*", "8", "*");
        for (int i = 0; i < tracks.Length; i++)
        {
            tracks[i] = Parts.Read("", 15, "Bright");
            strips.Children.Add(Parts.Slab(Parts.Stack(Parts.Label("Fader " + (i + 1)), tracks[i]), 10, 7).At(2 * i));
        }
        before = Parts.Button("Four back", () => hub.StepTracks(forward: false));
        after = Parts.Button("Four on", () => hub.StepTracks(forward: true));
        StackPanel step = Parts.Across(10, before, after);
        step.Margin = new Thickness(0, 10, 0, 14);
        StackPanel daw = Parts.Stack(
            Parts.Heading("DAW",
                "The board is a Mackie Control. Faders 1 to 4 have four tracks of the program's mix and the master has its master. A button mutes its track. The master's button goes to the next four tracks, and held, to the four before."),
            strips,
            step,
            Parts.Text(
                "In the program, add a control surface of the kind Mackie Control, and choose the board's MIDI port, \"faderunner\", as its input and its output. Do not use that port for anything else in the program.",
                13, "Soft", wrap: true));

        // The Controls mode.
        channel = Parts.Entry("The MIDI channel of the controls", typed => Number(typed, 1, 16, number => Change(m => m with { Channel = number })));
        channel.MaxLength = 2;
        channel.Width = 56;
        channel.HorizontalAlignment = HorizontalAlignment.Left;
        Grid table = Parts.Columns("70", "*", "66", "66", "48");
        void Put(UIElement element, int column, int row) => table.Children.Add(element.At(column, row));
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string[] heads = ["Fader", "Name", "Lever", "Button", "Sent"];
        for (int i = 0; i < heads.Length; i++)
        {
            TextBlock head = Parts.Label(heads[i]);
            head.Margin = new Thickness(0, 0, 0, 6);
            Put(head, i, 0);
        }
        for (int i = 0; i < rows.Length; i++)
        {
            int index = i;
            bool master = i == rows.Length - 1;
            string which = master ? "the master" : "fader " + (i + 1);
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = new Row(
                Parts.Entry("The name of the control on " + which, typed => Change(m => m.With(index,
                    m.Controls[index] with { Name = typed.Trim().Length > 0 ? Codec.CleanName(typed.Trim()) : MidiSettings.DefaultControls[index].Name }))),
                Parts.Entry("The controller number of the lever on " + which, typed => Number(typed, 0, MidiControl.MaxNumber,
                    number => Change(m => m.With(index, m.Controls[index] with { Lever = number })))),
                Parts.Entry("The controller number of the button on " + which, typed => Number(typed, 0, MidiControl.MaxNumber,
                    number => Change(m => m.With(index, m.Controls[index] with { Button = number })))),
                Parts.Read("", 15, "Bright"));
            rows[i] = row;
            row.Lever.MaxLength = row.Button.MaxLength = 3;
            Put(Parts.Read(master ? "Master" : (i + 1).ToString(CultureInfo.InvariantCulture), 15, "Bright"), 0, i + 1);
            Put(row.Name, 1, i + 1);
            Put(row.Lever, 2, i + 1);
            Put(row.Button, 3, i + 1);
            Put(row.Last, 4, i + 1);
            row.Name.Margin = row.Lever.Margin = row.Button.Margin = new Thickness(0, 0, 8, 6);
        }
        Grid on = Parts.Columns("70", "*");
        on.Margin = new Thickness(0, 4, 0, 10);
        on.Children.Add(Parts.Label("Channel").At(0));
        on.Children.Add(channel.At(1));
        StackPanel controls = Parts.Stack(
            Parts.Heading("Controls",
                "Five plain controllers, for an amp simulator or anything else that learns MIDI. A lever sends 0 to 127, and a button 127 for on and 0 for off. The numbers are controller numbers, 0 to 119."),
            on,
            table,
            Parts.Text(
                "In the program, choose the board's MIDI port, \"faderunner\", as an input. Start its MIDI learn on a knob, and move one lever.",
                13, "Soft", wrap: true));

        Lay(chain, detail, Parts.Halves(daw, controls));
    }

    public override void Frame(double seconds, long milliseconds)
    {
        toBoard.Step(seconds);
        toProgram.Step(seconds);
        MixerSnapshot mixer = hub.Mixer;
        MidiSnapshot midi = hub.Midi;
        SettingsState settings = hub.Settings;

        ModeView daw = mixer.Modes.First(m => m.Id == "daw");
        bool works = daw.Problem is null;
        string now = mixer.Modes.First(m => m.Id == mixer.Mode).Name + " mode is on";
        mode.Set(now);
        Says(board, works ? "Ready" : mixer.DeviceProblem is null ? "No board" : "Not usable", works);
        firmware.Set(works ? "The board, firmware " + mixer.Firmware : "It is in the board");
        toBoard.Set(works ? CableState.On : CableState.Broken);
        bool any = midi.Received > 0;
        Says(program, !works ? "Not reached" : midi.ProgramHeard ? "Heard" : any ? "Other MIDI" : "Not heard yet", true);
        heard.Set(!works ? string.Empty
            : any ? midi.Received.ToString("N0", CultureInfo.CurrentCulture) + " bytes received"
            : "Nothing received");
        toProgram.Set(!works || !any ? CableState.Idle : CableState.On);
        detail.Set(!works ? daw.Problem + " Until then DAW and Controls cannot be switched to."
            : midi.ProgramHeard ? "A program is writing to the board as a Mackie Control. The switch at the lower right sets the mode."
            : any ? "Something sends MIDI to the board, and none of it is for a Mackie Control. DAW mode has no tracks to show."
            : "Nothing has come from a program yet. Controls works without: its program only listens. DAW mode stays empty until a program with the board set up as a Mackie Control writes to it. "
                + "One that was running before this app may have to be started again.");
        detail.Coloured(TextBlock.ForegroundProperty, works ? "Soft" : "Alert");

        bool stepping = works && mixer.Mode == daw.Id;
        before.IsEnabled = after.IsEnabled = stepping;
        for (int i = 0; i < tracks.Length; i++)
        {
            tracks[i].Set(midi.Tracks[i].Length > 0 ? midi.Tracks[i] : "--");
        }
        for (int i = 0; i < rows.Length; i++)
        {
            rows[i].Last.Set(midi.LastSent[i]?.ToString(CultureInfo.InvariantCulture) ?? "--");
        }
        if (!ReferenceEquals(settings, settingsShown))
        {
            settingsShown = settings;
            Fill(settings.Settings.Midi);
        }
    }

    private void Fill(MidiSettings midi)
    {
        static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);
        channel.Set(Text(midi.Channel));
        for (int i = 0; i < rows.Length; i++)
        {
            rows[i].Name.Set(midi.Controls[i].Name);
            rows[i].Lever.Set(Text(midi.Controls[i].Lever));
            rows[i].Button.Set(Text(midi.Controls[i].Button));
        }
    }

    /// <summary>A number that was typed. For one that is none, or out of range, what is in force is shown again.</summary>
    private void Number(string typed, int least, int most, Action<int> taken)
    {
        if (int.TryParse(typed, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number >= least && number <= most)
        {
            taken(number);
            return;
        }
        MidiSettings midi = hub.Settings.Settings.Midi;
        channel.Text = midi.Channel.ToString(CultureInfo.InvariantCulture);
        for (int i = 0; i < rows.Length; i++)
        {
            rows[i].Lever.Text = midi.Controls[i].Lever.ToString(CultureInfo.InvariantCulture);
            rows[i].Button.Text = midi.Controls[i].Button.ToString(CultureInfo.InvariantCulture);
        }
    }

    private void Change(Func<MidiSettings, MidiSettings> change) => hub.Change(s => s with { Midi = change(s.Midi) });

    private static void Says(TextBlock block, string word, bool good)
    {
        block.Set(word.ToUpper(CultureInfo.CurrentCulture));
        block.Named(word);
        block.Coloured(TextBlock.ForegroundProperty, good ? "Bright" : "Alert");
    }

    private static Border Node(string what, TextBlock name, TextBlock more)
    {
        name.Margin = new Thickness(0, 4, 0, 2);
        return Parts.Slab(Parts.Stack(Parts.Label(what), name, more), 14, 10);
    }
}
