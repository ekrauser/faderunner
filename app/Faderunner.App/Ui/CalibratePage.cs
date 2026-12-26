using System.Globalization;
using Faderunner.Core.Bench;

namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Controls;

/// <summary>
/// Calibration and the board's tuned numbers, over its console port. The port is held only
/// while this page is in front of someone, so that a terminal or a firmware load can have it.
/// </summary>
internal sealed class CalibratePage : Page
{
    private sealed record Row(string Name, TextBox Box, TextBlock Saved);

    private static readonly string[] Groups =
        [Tuning.Movement, Tuning.Limits, Tuning.Calibration, Tuning.Touch, Tuning.Hardware];

    private readonly ControlHub hub;
    private readonly TextBlock status = Parts.Text("", 14, "Soft", wrap: true);
    private readonly StackPanel working = new();
    private readonly TextBlock[] words = new TextBlock[5];
    private readonly TextBlock[] details = new TextBlock[5];
    private readonly Travel[] travels = new Travel[5];
    private readonly Button[] starts = new Button[5];
    private readonly Button startAll;
    private readonly Border warning;
    private readonly TextBlock warningTitle = Parts.Block("", 20, "Alert");
    private readonly TextBlock warningText = Parts.Text("", 14, "Text", wrap: true);
    private readonly Button go;
    private readonly Button cancel;
    private readonly ListBox group;
    private readonly StackPanel rows = new();
    private readonly List<Row> shown = [];
    private readonly TextBlock notice = Parts.Text("", 13, "Soft", wrap: true);
    private readonly Button save;
    private readonly Button defaults;
    private readonly Button read;
    private ConsoleSnapshot? last;
    private int? asked; // the fader a calibration has been asked for and not yet confirmed; -1 for all

    public CalibratePage(ControlHub hub)
        : base("Calibrate and tune")
    {
        this.hub = hub;
        status.Margin = new Thickness(0, 14, 0, 0);

        var cards = new StackPanel();
        for (int i = 0; i < 5; i++)
        {
            int fader = (i + 1) % 5;
            words[fader] = Parts.Read("", 16);
            details[fader] = Parts.Read("", 13, "Soft");
            travels[fader] = new Travel { Margin = new Thickness(0, 0, 20, 0), VerticalAlignment = VerticalAlignment.Center };
            starts[fader] = Parts.Button("Calibrate", () => Ask(fader)).Named("Calibrate " + Called(fader));
            starts[fader].VerticalAlignment = VerticalAlignment.Center;
            Grid inside = Parts.Columns("46", "230", "*", "auto");
            inside.Children.Add(Parts.Block(fader == 0 ? "M" : fader.ToString(CultureInfo.InvariantCulture), 34, "Bright").Named(Called(fader)).At(0));
            StackPanel said = Parts.Stack(words[fader], details[fader]);
            said.Margin = new Thickness(0, 0, 14, 0);
            said.VerticalAlignment = VerticalAlignment.Center;
            inside.Children.Add(said.At(1));
            inside.Children.Add(travels[fader].At(2));
            inside.Children.Add(starts[fader].At(3));
            Border card = Parts.Slab(inside, 13, 7);
            card.Margin = new Thickness(0, 0, 0, 6);
            cards.Children.Add(card);
        }
        startAll = Parts.Button("Calibrate all five", () => Ask(-1));

        go = Parts.Button("Start", Start, primary: true);
        cancel = Parts.Button("Cancel", () => Ask(null));
        StackPanel choose = Parts.Across(12, go, cancel);
        choose.Margin = new Thickness(0, 14, 0, 0);
        warningText.MaxWidth = 700;
        warningText.HorizontalAlignment = HorizontalAlignment.Left;
        warning = Parts.Slab(Parts.Stack(warningTitle, warningText, choose), 18, 14);
        warning.Margin = new Thickness(0, 0, 0, 10);
        warning.BorderThickness = new Thickness(2);
        warning.Coloured(Border.BorderBrushProperty, "Alert");

        group = Parts.Segments("Group of settings", Groups, _ => ShowRows());
        group.SelectedIndex = 0;
        group.Margin = new Thickness(0, 0, 0, 14);
        Grid head = Columns();
        head.Margin = new Thickness(12, 0, 12, 6);
        head.Children.Add(Parts.Label("Setting").At(0));
        head.Children.Add(Parts.Label("In use now").At(1));
        head.Children.Add(Parts.Label("Unit").At(2));
        head.Children.Add(Parts.Label("Saved on the board").At(3));

        save = Parts.Button("Save to the board", hub.Console.Save, primary: true);
        defaults = Parts.Button("Use the firmware's own", hub.Console.Defaults);
        read = Parts.Button("Read again", hub.Console.Read);
        StackPanel bar = Parts.Across(12, save, defaults, read);
        bar.Margin = new Thickness(0, 18, 0, 0);
        notice.Margin = new Thickness(0, 12, 0, 0);

        working.Children.Add(Parts.Heading("Calibration", "The board learns where each fader's two ends are. A new fader needs it once, and so does one whose plug was turned.", startAll));
        working.Children.Add(warning);
        working.Children.Add(cards);
        working.Children.Add(Parts.Heading("Tuning", "A number is used as soon as you enter it. The board forgets it at the next reset unless you save it."));
        working.Children.Add(group);
        working.Children.Add(head);
        working.Children.Add(rows);
        working.Children.Add(bar);
        working.Children.Add(notice);
        Lay(status, working);
    }

    public override void Shown(bool shown)
    {
        if (shown)
        {
            hub.Console.Open();
        }
        else
        {
            hub.Console.Close();
            asked = null;
            last = null;
        }
    }

    public override void Frame(double seconds, long milliseconds)
    {
        ConsoleSnapshot now = hub.ConsoleState;
        if (!ReferenceEquals(now, last))
        {
            last = now;
            Show(now);
        }
        foreach (Travel travel in travels)
        {
            travel.Step(seconds);
        }
    }

    /// <summary>The first of the two clicks that it takes to run a motor.</summary>
    public void Ask(int? fader)
    {
        asked = fader;
        Show(hub.ConsoleState);
        if (fader is not null)
        {
            // Not on Start: a second press of the same key must not be what runs it.
            cancel.Focus();
        }
    }

    private void Start()
    {
        if (asked is int fader)
        {
            asked = null;
            hub.Console.Calibrate(fader);
        }
    }

    private void Show(ConsoleSnapshot now)
    {
        bool ready = now.Status == ConsoleStatus.Ready;
        working.ShowIf(ready);
        status.Set(now.Status switch
        {
            ConsoleStatus.Ready =>
                $"Board on {now.Port}, firmware {now.Firmware}. "
                + (now.MotorSupplyOn == true ? "The motors have power." : "The motors have no power.")
                + (now.Fault is null ? string.Empty : " Fault: " + now.Fault + "."),
            ConsoleStatus.InUse =>
                "Another program has the board's console port. Close the terminal, or let the firmware load finish. This page tries again every second.",
            ConsoleStatus.Reading => now.Notice ?? "Reading the board's settings.",
            _ => "No board on USB. Plug it in and this page fills itself.",
        });
        if (!ready)
        {
            asked = null;
            return;
        }

        for (int fader = 0; fader < 5; fader++)
        {
            BoardFader its = now.Faders[fader];
            words[fader].Set(its.Calibrating ? "Calibrating" : its.State switch
            {
                "hand" => "Hand on it",
                "move" => "Moving",
                "CUT" => "Motor cut",
                _ => its.Calibrated ? "Calibrated" : "Not calibrated",
            });
            words[fader].Coloured(TextBlock.ForegroundProperty,
                its.Calibrating || its.State == "CUT" || its.Result is not null && !its.ResultIsGood ? "Alert" : its.Calibrated ? "Text" : "Soft");
            details[fader].Set(its.Result is not null && !its.ResultIsGood ? its.Result
                : its.Calibrated ? its.Flipped ? "Counted from the other end." : "It knows both ends."
                : "Its motor stays off.");
            // What is said of a calibration that failed can be longer than its line.
            details[fader].ToolTip = its.Result is not null && !its.ResultIsGood ? Parts.Text(its.Result, wrap: true) : null;
            travels[fader].Set(its.Calibrated, its.Low, its.High, its.Flipped, its.Calibrating, its.Level);
            travels[fader].Named(its.Calibrated ? $"Ends read {its.Low} and {its.High}" : "No ends known");
            starts[fader].IsEnabled = !now.Calibrating;
        }
        startAll.IsEnabled = !now.Calibrating;

        warning.ShowIf(asked is not null || now.Calibrating);
        go.ShowIf(!now.Calibrating);
        cancel.ShowIf(!now.Calibrating);
        if (now.Calibrating)
        {
            warningTitle.Set("Hands off the levers");
            warningText.Set("The motor is running a fader to both ends. To stop it, unplug the board.");
        }
        else if (asked is int which)
        {
            warningTitle.Set("Take your hands off the levers");
            warningText.Set(
                (which < 0 ? "All five faders will run" : Called(which) + " will run") + " to both ends by motor" + (which < 0 ? ", a few seconds each. " : ". ")
                + "There is no stop button: to stop it, unplug the board. The result is saved to the board by itself"
                + (now.Unsaved ? ", and the numbers below that are not saved yet are saved with it." : "."));
        }

        if (!now.Settings.Select(s => s.Name).SequenceEqual(known))
        {
            known = now.Settings.Select(s => s.Name).ToArray();
            ShowRows();
        }
        foreach (Row row in shown)
        {
            BoardSetting? setting = now.Settings.FirstOrDefault(s => s.Name == row.Name);
            if (setting is null)
            {
                continue;
            }
            row.Box.Set(setting.InUse.ToString(CultureInfo.InvariantCulture));
            row.Saved.Set(setting.Saved is int saved
                ? saved == setting.InUse ? "The same" : $"{saved}, not this"
                : setting.ChangedHere ? "Not this one" : "Not known");
            row.Saved.Coloured(TextBlock.ForegroundProperty, setting.ChangedHere ? "AccentText" : "Soft");
        }
        save.IsEnabled = !now.Busy;
        defaults.IsEnabled = !now.Busy;
        read.IsEnabled = !now.Busy;
        notice.Set(now.Notice ?? (now.SavedAt is DateTime at
            ? "Saved at " + at.ToString("t", CultureInfo.CurrentCulture) + "."
            : "The board does not say what it has saved. After a save from here this page knows."));
        notice.Coloured(TextBlock.ForegroundProperty, now.NoticeIsError ? "Alert" : "Soft");
    }

    private string[] known = [];

    private void ShowRows()
    {
        if (group is null || group.SelectedIndex < 0)
        {
            return;
        }
        string wanted = Groups[group.SelectedIndex];
        shown.Clear();
        rows.Children.Clear();
        foreach (string name in known)
        {
            // One this version does not know is shown with the hardware's, by its own name.
            TuningInfo? info = Tuning.Find(name);
            if ((info?.Group ?? Tuning.Hardware) != wanted)
            {
                continue;
            }
            TextBlock label = Parts.Read(info?.Label ?? name, 15, "Bright");
            TextBlock hint = Parts.Text(info is null ? "This version of the app does not know it" : $"{info.Hint} {info.Min} to {info.Max}", 12, "Soft", wrap: true);
            TextBox box = Parts.Entry(info?.Label ?? name, typed => Enter(name, info, typed));
            box.VerticalAlignment = VerticalAlignment.Center;
            TextBlock unit = Parts.Text(info?.Unit ?? string.Empty, 12, "Soft", wrap: true);
            unit.Margin = new Thickness(12, 0, 8, 0);
            TextBlock saved = Parts.Text("", 13, "Soft");
            Grid line = Columns();
            line.Children.Add(Parts.Stack(label, hint).At(0));
            line.Children.Add(box.At(1));
            line.Children.Add(unit.At(2));
            line.Children.Add(saved.At(3));
            Border slab = Parts.Slab(line, 12, 6);
            slab.Margin = new Thickness(0, 0, 0, 5);
            rows.Children.Add(slab);
            shown.Add(new Row(name, box, saved));
        }
        if (last is not null)
        {
            Show(last);
        }
    }

    private void Enter(string name, TuningInfo? info, string typed)
    {
        if (int.TryParse(typed.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value))
        {
            value = info is null ? value : Math.Clamp(value, info.Min, info.Max);
            hub.Console.Set(name, value);
        }
        // What the board answers is what is shown, whatever was typed.
        last = null;
    }

    private static string Called(int fader) => fader == 0 ? "The master" : "Fader " + fader;

    private static Grid Columns() => Parts.Columns("*", "110", "150", "150");
}
