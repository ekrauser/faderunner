using Faderunner.Core.Lights;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;
using Faderunner.Core.Settings;

namespace Faderunner.App.Ui;

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

/// <summary>
/// What each fader controls: everything that can be on one down the left, the five faders down
/// the right, and a line between what is joined. A line is moved by dragging it, by any part
/// of it, to another fader. The strip along the foot does the same, and sets a program's rule, with
/// buttons for what is chosen on the left: nothing here needs a mouse.
/// </summary>
internal sealed class FadersPage : Page
{
    private sealed record Row(MapSource Source, ListBoxItem Item, TextBlock Name, TextBlock State);

    private static readonly (string Id, string Word)[] Kinds =
    [
        (SourceIds.Programs, "Programs"),
        (SourceIds.Microphone, "Microphone"),
        (SourceIds.Output, "Output volume"),
        (SourceIds.Nothing, "Nothing"),
    ];

    private static readonly string[] Rules =
        ["Automatic", "Always on fader 1", "Always on fader 2", "Always on fader 3", "Always on fader 4", "Never on a fader"];

    private static readonly string[] Places = ["On no fader", "On fader 1", "On fader 2", "On fader 3", "On fader 4"];

    private const double Port = 14;      // from a row or a fader to the end of its line

    private readonly ControlHub hub;
    private readonly Grid table = new();
    private readonly ListBox list = new();
    private readonly Wires wires = new();
    private readonly Border[] cards = new Border[ProtocolConstants.Channels];
    private readonly TextBlock[] numbers = new TextBlock[ProtocolConstants.Channels];
    private readonly TextBlock[] holds = new TextBlock[ProtocolConstants.Channels];
    private readonly TextBlock[] why = new TextBlock[ProtocolConstants.Channels];
    private readonly ComboBox[] kinds = new ComboBox[ProtocolConstants.Channels];

    // What each line of a fader's list stands for: a source's id, or null for a heading.
    private readonly List<string?>[] choices = new List<string?>[ProtocolConstants.Channels];
    private readonly string?[] listed = new string?[ProtocolConstants.Channels];
    private readonly ListBox masterLayer;

    private TextBlock onTheBoard = new();
    private readonly TextBlock otherMode = Parts.Read("", 13, "Alert");

    private readonly TextBlock chosenName = Parts.Block(size: 22, colour: "AccentText");
    private readonly TextBlock chosenId = Parts.Read(size: 13, colour: "Soft");
    private readonly ListBox now;
    private readonly ListBox place;
    private readonly ListBox rule;
    private readonly StackPanel forProgram;
    private readonly StackPanel forOther;

    private readonly List<Row> rows = [];
    private IReadOnlyList<MapWire> joined = [];
    private FaderMap map;
    private MixerSnapshot? mixerShown;
    private SettingsState? settingsShown;
    private LightsSnapshot? lightsShown;

    // A line being dragged.
    private Row? held;
    private int heldFrom = -1;
    private Point pressedAt;
    private Point pointer;
    private bool dragging;

    public FadersPage(ControlHub hub)
        : base("Faders")
    {
        this.hub = hub;
        map = new FaderMap(hub.Mixer, hub.Settings.Settings, LightsSnapshot.None);
        masterLayer = Parts.Segments("The master fader controls", ["Output", "Mic"], i => hub.SetMasterToMic(i == 1));

        list.SetResourceReference(StyleProperty, "Sources");
        list.Named("What can be on a fader");
        list.SelectionChanged += (_, _) => ShowChosen();
        list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => DrawWires()));

        now = Left(Parts.Segments("Put it on fader now", ["1", "2", "3", "4"], i => Chosen(source => hub.PutOnFader(source.Id, i + 1))));
        rule = Left(Parts.Segments("Its rule", ["Automatic", "Always 1", "Always 2", "Always 3", "Always 4", "Never"], i => Chosen(source => SetRule(source.Id, i))));
        for (int i = 0; i < Rules.Length; i++)
        {
            ((ListBoxItem)rule.Items[i]).Named(Rules[i]);
        }
        ((ListBoxItem)rule.Items[0]).ToolTip = Parts.Text("It takes the first free fader when it plays, and keeps it until it closes.");
        place = Left(Parts.Segments("The fader it is on", ["None", "1", "2", "3", "4"], i => Chosen(source => Give(source, map.GivenTo(source.Id), i))));
        for (int i = 0; i < Places.Length; i++)
        {
            ((ListBoxItem)place.Items[i]).Named(Places[i]);
        }

        forProgram = Parts.Across(28, Under("Fader now", now), Under("Rule", rule));
        forOther = Under("On fader", place);

        Content = Whole();
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(DrawWires, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private Row? Picked => rows.Find(row => row.Item.IsSelected);

    // ---- Layout ---------------------------------------------------------------------

    private Grid Whole()
    {
        var whole = new Grid { Margin = new Thickness(26, 14, 26, 6) };
        whole.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        whole.RowDefinitions.Add(new RowDefinition());
        whole.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        whole.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid top = Columns();
        top.Margin = new Thickness(0, 0, 0, 8);
        top.Children.Add(Parts.Read("SOUND AND LIGHT", 14, "Soft").Named("Sound and light").At(0));
        TextBlock hint = Parts.Read("DRAG A LINE TO MOVE IT", 13, "Soft").Named("Drag a line to move it");
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        top.Children.Add(hint.At(1));
        top.Children.Add(Parts.Read("FADER", 14, "Soft").Named("Fader").At(2));
        whole.Children.Add(top);

        table.Background = Brushes.Transparent; // so that a drag is followed between the two lists too
        foreach (ColumnDefinition column in Columns().ColumnDefinitions)
        {
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = column.Width });
        }
        table.Children.Add(list.At(0));
        var faders = new Grid();
        for (int i = 0; i < ProtocolConstants.Channels; i++)
        {
            int channel = i < 4 ? i + 1 : ProtocolConstants.MasterChannel;
            faders.RowDefinitions.Add(new RowDefinition { MaxHeight = 84 });
            faders.Children.Add(Card(channel).At(0, i));
        }
        table.Children.Add(faders.At(2));
        Grid.SetColumnSpan(wires, 3);
        table.Children.Add(wires);
        whole.Children.Add(table.At(0, 1));

        Grid strip = Parts.Columns("*", "auto");
        strip.Height = 58;
        chosenName.VerticalAlignment = VerticalAlignment.Top;
        StackPanel who = Parts.Stack(chosenName, chosenId);
        who.Margin = new Thickness(0, 0, 16, 0);
        strip.Children.Add(who.At(0));
        strip.Children.Add(forProgram.At(1));
        strip.Children.Add(forOther.At(1));
        Border line = Parts.Rule("Accent");
        line.Margin = new Thickness(0, 12, 0, 9);
        whole.Children.Add(Parts.Stack(line, strip).At(0, 2));

        TextBlock board = Parts.Read("On the board: hold a button until it pulses, press for the next choice, hold again to take it.", 13, "Soft");
        board.Margin = new Thickness(0, 6, 0, 0);
        whole.Children.Add(Parts.Stack(board, otherMode).At(0, 3));
        otherMode.Margin = new Thickness(0, 6, 0, 0);
        otherMode.ShowIf(false);
        onTheBoard = board;
        return whole;
    }

    private Border Card(int channel)
    {
        bool master = channel == ProtocolConstants.MasterChannel;
        string name = master ? "Master" : "Fader " + channel.ToString(CultureInfo.InvariantCulture);
        numbers[channel] = Parts.Block(master ? "M" : channel.ToString(CultureInfo.InvariantCulture), 36, "Bright").Named(name);
        holds[channel] = Parts.Read(size: 17, colour: "Bright");
        why[channel] = Parts.Read(size: 13, colour: "Soft");
        FrameworkElement pick = masterLayer;
        if (!master)
        {
            List<string?> ids = choices[channel] = [];
            pick = kinds[channel] = Parts.Choice($"Fader {channel} controls", [], choice =>
            {
                if (choice < ids.Count && ids[choice] is string id)
                {
                    hub.Change(s => s.WithFader(channel, id));
                }
            });
            pick.SetResourceReference(StyleProperty, "Change");
        }
        pick.VerticalAlignment = VerticalAlignment.Center;
        Grid inside = Parts.Columns("46", "*", "auto");
        StackPanel words = Parts.Stack(holds[channel], why[channel]);
        words.VerticalAlignment = VerticalAlignment.Center;
        words.Margin = new Thickness(0, 0, 8, 0);
        inside.Children.Add(numbers[channel].At(0));
        inside.Children.Add(words.At(1));
        inside.Children.Add(pick.At(2));
        cards[channel] = new Border
        {
            Child = inside,
            Padding = new Thickness(13, 0, 12, 0),
            Margin = new Thickness(0, 0, 0, 8),
            BorderThickness = new Thickness(1),
        };
        return cards[channel].Coloured(Border.BackgroundProperty, "Slab").Coloured(Border.BorderBrushProperty, "Line");
    }

    private static Grid Columns() => Parts.Columns("34*", "28*", "38*");

    private static StackPanel Under(string word, UIElement what)
    {
        TextBlock label = Parts.Read(word.ToUpper(CultureInfo.CurrentCulture), 13, "Soft").Named(word);
        label.Margin = new Thickness(0, 0, 0, 5);
        StackPanel all = Parts.Stack(label, what);
        all.VerticalAlignment = VerticalAlignment.Top;
        return all;
    }

    private static ListBox Left(ListBox segments)
    {
        segments.HorizontalAlignment = HorizontalAlignment.Left;
        return segments;
    }

    // ---- What is shown --------------------------------------------------------------

    public override void Frame(double seconds, long milliseconds)
    {
        MixerSnapshot mixer = hub.Mixer;
        for (int i = 0; i < joined.Count; i++)
        {
            FaderView fader = mixer.Faders[joined[i].Fader];
            wires.Sound(i, mixer.Mode == MixerEngine.MixerMode ? (fader.MeterLeft + fader.MeterRight) / 140.0 : 0);
        }
        SettingsState settings = hub.Settings;
        LightsSnapshot lights = hub.Lights;
        bool listOpen = Array.Exists(kinds, box => box is { IsDropDownOpen: true });
        if (dragging || ReferenceEquals(mixer, mixerShown) && ReferenceEquals(settings, settingsShown)
            && (ReferenceEquals(lights, lightsShown) || listOpen))
        {
            return; // nothing is moved about under a line that is being dragged
        }
        mixerShown = mixer;
        settingsShown = settings;
        if (!listOpen)
        {
            lightsShown = lights; // a list that is open is not changed under the pointer
        }
        map = new FaderMap(mixer, settings.Settings, lightsShown ?? LightsSnapshot.None);
        joined = map.Wires();
        ShowFaders(mixer, settings.Settings, lightsShown ?? LightsSnapshot.None);
        ShowSources();
        ShowChosen();
    }

    public override void Shown(bool shown)
    {
        if (!shown)
        {
            LetGo(null);
        }
    }

    private void ShowSources()
    {
        IReadOnlyList<MapSource> sources = map.Sources();
        if (!sources.Select(s => (s.Group, s.Id)).SequenceEqual(rows.Select(r => (r.Source.Group, r.Source.Id))))
        {
            string? chosen = Picked?.Source.Id;
            rows.Clear();
            list.Items.Clear();
            SourceGroup? group = null;
            foreach (MapSource source in sources)
            {
                TextBlock name = Parts.Read(size: 16, colour: "Bright");
                TextBlock state = Parts.Read(size: 13, colour: "Soft");
                state.Margin = new Thickness(10, 0, 0, 0);
                Grid line = Parts.Columns("*", "auto");
                line.Children.Add(name.At(0));
                line.Children.Add(state.At(1));
                var item = new ListBoxItem { Content = line };
                if (group is not null && group != source.Group)
                {
                    item.Margin = new Thickness(0, 10, 0, 6);
                }
                group = source.Group;
                rows.Add(new Row(source, item, name, state));
                list.Items.Add(item);
            }
            Row? again = rows.Find(row => row.Source.Id == chosen) ?? rows.Find(row => joined.Any(wire => Joins(wire, row.Source))) ?? rows[0];
            again.Item.IsSelected = true;
            Dispatcher.BeginInvoke(DrawWires, System.Windows.Threading.DispatcherPriority.Loaded);
        }
        for (int i = 0; i < rows.Count; i++)
        {
            rows[i] = rows[i] with { Source = sources[i] };
            Row row = rows[i];
            row.Name.Set(row.Source.Name.ToUpper(CultureInfo.CurrentCulture));
            row.State.Set(row.Source.State);
            MapWire[] on = joined.Where(wire => Joins(wire, row.Source)).ToArray();
            row.Name.Opacity = on.Length > 0 ? 1 : 0.65;
            row.Item.Named($"{row.Source.Name}, {row.Source.State}, "
                + (on.Length == 0 ? "on no fader" : "on " + string.Join(" and ", on.Select(w => w.Fader == ProtocolConstants.MasterChannel ? "the master" : "fader " + w.Fader))));
        }
    }

    private void ShowFaders(MixerSnapshot mixer, AppSettings settings, LightsSnapshot lights)
    {
        bool here = mixer.Mode == MixerEngine.MixerMode;
        otherMode.Set(here ? string.Empty : $"{mixer.Modes.First(m => m.Id == mixer.Mode).Name} mode is on. This is what the faders have in Mixer mode, and changes here show when you go back to it.");
        otherMode.ShowIf(!here);
        onTheBoard.ShowIf(here);
        foreach (FaderView shown in mixer.Faders)
        {
            FaderView fader = here ? shown : InMixer(shown);
            holds[fader.Channel].Set(fader.Assigned ? fader.Name.ToUpper(CultureInfo.CurrentCulture) : "EMPTY");
            holds[fader.Channel].Opacity = fader.Assigned ? 1 : 0.6;
            if (fader.Channel == ProtocolConstants.MasterChannel)
            {
                why[fader.Channel].Set("Or hold its button");
                masterLayer.Set(mixer.MasterIsMic ? 1 : 0);
                ((ListBoxItem)masterLayer.Items[1]).IsEnabled = mixer.MicName is not null;
                continue;
            }
            string setting = map.Setting(fader.Channel);
            string[] pinned = settings.Pins.Where(p => p.Value == fader.Channel).Select(p => p.Key).ToArray();
            why[fader.Channel].Set(
                SourceIds.IsLight(setting) && !fader.Assigned ? "Waiting for " + setting
                : setting != SourceIds.Programs ? "Set here"
                : pinned.Length > 0 ? "Kept for " + string.Join(", ", pinned)
                : fader.Assigned ? "Automatic" : "Free for the next program");
            Fill(fader.Channel, lights, setting);
            kinds[fader.Channel].Set(choices[fader.Channel].FindIndex(id => id is not null && FaderMap.Same(id, setting)));
        }
    }

    /// <summary>What a fader has in the mixer while another mode is on: what its line comes from.</summary>
    private FaderView InMixer(FaderView fader)
    {
        MapWire? wire = joined.FirstOrDefault(w => w.Fader == fader.Channel && w.Kind != WireKind.Waiting);
        MapSource? source = wire is null ? null : map.Sources().FirstOrDefault(s => Joins(wire, s));
        return fader with { Assigned = source is not null, Name = source?.Name ?? string.Empty };
    }

    /// <summary>The strip along the foot, for what is chosen on the left.</summary>
    private void ShowChosen()
    {
        if (Picked is Row { Source: MapSource source })
        {
            chosenName.Set(source.Name.ToUpper(CultureInfo.CurrentCulture));
            bool program = source.Group == SourceGroup.Program;
            chosenId.Set(program || source.Group == SourceGroup.Light ? source.Id : source.State);
            forProgram.ShowIf(program);
            forOther.ShowIf(!program);
            if (program)
            {
                ProgramView? running = map.Running(source.Id);
                now.Set(running is null || running.Fader == 0 ? -1 : running.Fader - 1);
                for (int i = 0; i < 4; i++)
                {
                    ((ListBoxItem)now.Items[i]).IsEnabled = running is not null && running.MayUse[i];
                }
                rule.Set(map.Ignored(source.Id) ? 5 : map.Pin(source.Id));
            }
            else
            {
                place.Set(map.GivenTo(source.Id));
            }
        }
        DrawWires();
    }

    /// <summary>
    /// A fader's list: what it has always had, then Home Assistant's lights under the area
    /// each is in, then the light the settings name if it is not among them.
    /// </summary>
    private void Fill(int channel, LightsSnapshot lights, string setting)
    {
        ComboBox box = kinds[channel];
        bool missing = SourceIds.IsLight(setting) && !lights.Lights.Any(light => FaderMap.Same(light.Id, setting));
        string text = string.Join("\n", lights.Lights.Select(light => $"{light.Id}\t{light.Name}\t{light.Area}")) + "\n" + (missing ? setting : string.Empty);
        if (text == listed[channel] || box.IsDropDownOpen)
        {
            return;
        }
        listed[channel] = text;
        List<string?> ids = choices[channel];
        ids.Clear();
        box.Items.Clear();
        foreach ((string id, string word) in Kinds)
        {
            ids.Add(id);
            box.Items.Add(word);
        }
        string? area = string.Empty;
        foreach (LightInfo light in lights.Lights)
        {
            if (light.Area != area)
            {
                area = light.Area;
                Head(box, ids, area ?? "Lights in no area");
            }
            ids.Add(light.Id);
            // An item of its own, and not the name as it is: two lights may have the same one.
            box.Items.Add(new ComboBoxItem { Content = light.Name }.Named(light.Name));
        }
        if (missing)
        {
            Head(box, ids, "Not there now");
            ids.Add(setting);
            box.Items.Add(new ComboBoxItem { Content = setting }.Named(setting));
        }
    }

    private static void Head(ComboBox box, List<string?> ids, string word)
    {
        TextBlock heading = Parts.Read(word.ToUpperInvariant(), 13, "Soft");
        ids.Add(null);
        box.Items.Add(new ComboBoxItem { Content = heading, IsEnabled = false, Focusable = false }.Named(word));
    }

    /// <summary>For --demo --shots: opens a fader's list and returns it, so that it can be drawn. Null closes them all.</summary>
    public FrameworkElement? OpenList(int? channel)
    {
        foreach (ComboBox? box in kinds)
        {
            if (box is not null)
            {
                box.IsDropDownOpen = false;
            }
        }
        if (channel is not int fader || kinds[fader] is not ComboBox wanted)
        {
            return null;
        }
        wanted.ApplyTemplate();
        wanted.IsDropDownOpen = true;
        return (wanted.Template.FindName("PART_Popup", wanted) as System.Windows.Controls.Primitives.Popup)?.Child as FrameworkElement;
    }

    /// <summary>For --demo --shots: a line from a source held over a fader, as a hand would hold it.</summary>
    public void Hold(string id, int fader)
    {
        if (rows.Find(row => row.Source.Id == id) is not Row row)
        {
            return;
        }
        row.Item.IsSelected = true;
        held = row;
        heldFrom = joined.FirstOrDefault(wire => Joins(wire, row.Source))?.Fader ?? -1;
        dragging = true;
        pointer = PortOf(fader) - new Vector(10, 0);
        Over();
    }

    /// <summary>For --demo --shots: the same, with the line taken hold of by its middle. False if there is none there.</summary>
    public bool HoldMiddle(int from, int to)
    {
        if (!joined.Any(wire => wire.Fader == from) || rows.Find(row => joined.Any(wire => wire.Fader == from && Joins(wire, row.Source))) is not Row row)
        {
            return false;
        }
        Point start = PortOf(row).At;
        Point end = PortOf(from);
        TakeLine(new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2 + 2));
        if (held?.Item != row.Item || heldFrom != from)
        {
            return false;
        }
        dragging = true;
        pointer = PortOf(to) - new Vector(10, 0);
        Over();
        return true;
    }

    /// <summary>For --demo --shots: lets go of the line where it is.</summary>
    public void LetGo() => LetGo(Aimed());

    // ---- Lines ----------------------------------------------------------------------

    private static bool Joins(MapWire wire, MapSource source) => wire.Group == source.Group && FaderMap.Same(wire.Id, source.Id);

    private void DrawWires()
    {
        if (!IsLoaded || table.ActualHeight <= 0 || rows.Count == 0)
        {
            return;
        }
        MapSource? picked = Picked?.Source;
        var looks = new List<WireLook>();
        foreach (MapWire wire in joined)
        {
            Row? row = rows.Find(r => Joins(wire, r.Source));
            if (row is null)
            {
                looks.Add(new WireLook(PortOf(wire.Fader), PortOf(wire.Fader), WireKind.Waiting, false, true));
                continue;
            }
            (Point from, bool cut) = PortOf(row);
            if (dragging && wire.Fader == heldFrom && row.Item == held?.Item)
            {
                looks.Add(new WireLook(from, Aimed() is int fader ? PortOf(fader) : pointer, WireKind.Automatic, true, cut));
                continue;
            }
            looks.Add(new WireLook(from, PortOf(wire.Fader), wire.Kind, !dragging && picked is not null && Joins(wire, picked), cut));
        }
        if (dragging && held is not null && !joined.Any(wire => wire.Fader == heldFrom && Joins(wire, held.Source)))
        {
            (Point from, bool cut) = PortOf(held);
            looks.Add(new WireLook(from, Aimed() is int fader ? PortOf(fader) : pointer, WireKind.Automatic, true, cut));
        }
        wires.Show(looks);
        foreach (int channel in Enumerable.Range(0, ProtocolConstants.Channels))
        {
            bool lit = dragging ? Aimed() == channel : picked is not null && joined.Any(wire => wire.Fader == channel && Joins(wire, picked));
            cards[channel].Coloured(Border.BorderBrushProperty, lit ? "Accent" : "Line");
            cards[channel].Opacity = dragging && held is not null && !map.May(held.Source, channel) && channel != heldFrom ? 0.4 : 1;
            numbers[channel].Coloured(TextBlock.ForegroundProperty, lit ? "AccentText" : "Bright");
        }
    }

    /// <summary>Where a row's line starts. One that is scrolled out of sight has it at the edge it went over.</summary>
    private (Point At, bool Cut) PortOf(Row row)
    {
        if (!row.Item.IsDescendantOf(table))
        {
            return (new Point(list.ActualWidth, 0), true);
        }
        double y = row.Item.TranslatePoint(new Point(0, row.Item.ActualHeight / 2), table).Y;
        double seen = Math.Clamp(y, 6, Math.Max(6, list.ActualHeight - 6));
        return (new Point(list.ActualWidth + Port - 4, Math.Round(seen)), Math.Abs(seen - y) > 1);
    }

    private Point PortOf(int channel)
    {
        Point at = cards[channel].TranslatePoint(new Point(0, cards[channel].ActualHeight / 2), table);
        return new Point(Math.Round(at.X - Port), Math.Round(at.Y));
    }

    // ---- Dragging -------------------------------------------------------------------

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        Point at = e.GetPosition(table);
        held = null;
        if (at.Y < 0 || at.Y > table.ActualHeight || OnScrollBar(e.OriginalSource as DependencyObject))
        {
            return;
        }
        pressedAt = at;
        if (at.X >= 0 && at.X <= list.ActualWidth + Port + 8)
        {
            // From a row, or from the end of the line beside it.
            held = rows.Find(row => row.Item.IsVisible && row.Item.TranslatePoint(new Point(0, 0), table).Y is double top
                && at.Y >= top && at.Y < top + row.Item.ActualHeight);
            heldFrom = held is null ? -1 : joined.FirstOrDefault(wire => Joins(wire, held.Source))?.Fader ?? -1;
            return;
        }
        TakeLine(at);
    }

    /// <summary>Takes hold of the line at a point, by any part of it. A click on it chooses what it comes from.</summary>
    private void TakeLine(Point at)
    {
        if (LineAt(at) is MapWire line)
        {
            held = rows.Find(row => Joins(line, row.Source));
            heldFrom = line.Fader;
            if (held is not null)
            {
                held.Item.IsSelected = true;
            }
        }
    }

    /// <summary>The line at a point between the two lists. One that waits for something that is not there cannot be taken.</summary>
    private MapWire? LineAt(Point at)
    {
        int line = at.X > list.ActualWidth && at.X < PortOf(1).X + Port && at.Y >= 0 && at.Y <= table.ActualHeight ? wires.At(at) : -1;
        return line >= 0 && line < joined.Count && joined[line].Kind != WireKind.Waiting ? joined[line] : null;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (held is null || e.LeftButton != MouseButtonState.Pressed)
        {
            table.Cursor = LineAt(e.GetPosition(table)) is null ? null : Cursors.Hand;
            return;
        }
        pointer = e.GetPosition(table);
        if (!dragging)
        {
            // Up and down in the list is choosing; sideways, or from outside it, is taking hold of a line.
            Vector moved = pointer - pressedAt;
            if ((pressedAt.X <= list.ActualWidth ? Math.Abs(moved.X) : moved.Length) < 6)
            {
                return;
            }
            dragging = CaptureMouse();
            if (dragging)
            {
                held.Item.IsSelected = true;
                held.Item.Focus(); // so that Escape comes here
            }
        }
        if (dragging)
        {
            Over();
            e.Handled = true;
        }
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        if (dragging)
        {
            pointer = e.GetPosition(table);
            LetGo(Aimed());
            e.Handled = true;
        }
        held = null;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (dragging && e.Key == Key.Escape)
        {
            LetGo(null);
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (dragging && ReferenceEquals(e.OriginalSource, this))
        {
            LetGo(null);
        }
    }

    private static bool OnScrollBar(DependencyObject? at)
    {
        for (; at is Visual; at = VisualTreeHelper.GetParent(at))
        {
            if (at is System.Windows.Controls.Primitives.ScrollBar)
            {
                return true;
            }
        }
        return false;
    }

    private void Over()
    {
        Cursor = held is not null && Aimed() is null && pointer.X > PortOf(1).X - 30 ? Cursors.No : Cursors.Hand;
        DrawWires();
    }

    /// <summary>The fader the line would go to if it were let go of now, or null for none.</summary>
    private int? Aimed()
    {
        for (int channel = 0; held is not null && channel < ProtocolConstants.Channels; channel++)
        {
            Border card = cards[channel];
            Point corner = card.TranslatePoint(new Point(0, 0), table);
            if (pointer.X >= corner.X - 46 && pointer.X <= corner.X + card.ActualWidth && pointer.Y >= corner.Y && pointer.Y <= corner.Y + card.ActualHeight)
            {
                return map.May(held.Source, channel) ? channel : null;
            }
        }
        return null;
    }

    /// <summary>Lets go of the line: on a fader, or where it changes nothing.</summary>
    private void LetGo(int? fader)
    {
        if (!dragging)
        {
            return;
        }
        dragging = false; // first: giving the mouse back comes round to here again
        ReleaseMouseCapture();
        ClearValue(CursorProperty);
        if (held is not null && fader is int to && to != heldFrom)
        {
            MapSource source = held.Source;
            if (source.Group != SourceGroup.Program)
            {
                Give(source, heldFrom, to);
            }
            else if (map.Pin(source.Id) > 0)
            {
                hub.Pin(source.Id, to); // it is kept on a fader: from now on on this one
            }
            else
            {
                hub.PutOnFader(source.Id, to);
            }
        }
        held = null;
        heldFrom = -1;
        mixerShown = null; // what came meanwhile is shown now
        DrawWires();
    }

    private void Give(MapSource source, int from, int to)
    {
        if (to == ProtocolConstants.MasterChannel && source.Group == SourceGroup.Windows)
        {
            hub.SetMasterToMic(source.Id == SourceIds.Microphone);
        }
        hub.Change(s => FaderMap.Given(s, source.Id, from, to));
    }

    private void SetRule(string key, int choice)
    {
        if (choice is >= 1 and <= 4)
        {
            hub.Pin(key, choice);
        }
        else
        {
            hub.Change(s => choice == 5 ? s.WithIgnored(key) : s.WithPin(key, 0));
        }
    }

    private void Chosen(Action<MapSource> change)
    {
        if (Picked is Row row)
        {
            change(row.Source);
        }
    }
}
