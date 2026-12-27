using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.App.Ui;

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

/// <summary>
/// The instrument as it is now, as a spinner's instrument would show it: five columns of light
/// with the sound as ground flown over behind them, the master on the right as on the desk.
/// </summary>
internal sealed class LivePage : Page
{
    private readonly ControlHub hub;
    private readonly Terrain ground = new();
    private readonly TextBlock output = Parts.Read(size: 14, colour: "Bright");
    private readonly TextBlock input = Parts.Read(size: 14, colour: "Bright");
    private readonly TextBlock trouble = Parts.Read(size: 14, colour: "Alert");
    private readonly TextBlock time = Parts.Read(size: 18, colour: "Bright");
    private readonly GlassStrip[] strips = [new(1), new(2), new(3), new(4), new(ProtocolConstants.MasterChannel)];
    private readonly TubeCurve curve = new();
    private readonly Grid all;
    private MixerSnapshot? named;
    private GlassStrip? held;
    private int? wanted;

    public LivePage(ControlHub hub)
        : base("Live")
    {
        this.hub = hub;
        Grid row = Parts.Columns("*", "*", "*", "*", "*");
        row.Margin = new Thickness(82, 0, 82, 0);
        for (int i = 0; i < strips.Length; i++)
        {
            row.Children.Add(strips[i].At(i));
        }

        // What the sound comes out of and goes into.
        Grid where = Parts.Columns("auto", "auto", "*", "auto");
        where.VerticalAlignment = VerticalAlignment.Top;
        where.Margin = new Thickness(48, 30, 46, 0);
        StackPanel from = Parts.Across(9, Parts.Read("OUTPUT", 12, "Soft"), output);
        StackPanel to = Parts.Across(9, Parts.Read("INPUT", 12, "Soft"), input);
        output.MaxWidth = input.MaxWidth = 260;
        to.Margin = new Thickness(44, 0, 0, 0);
        where.Children.Add(from.At(0));
        where.Children.Add(to.At(1));
        trouble.HorizontalAlignment = HorizontalAlignment.Center;
        trouble.Margin = new Thickness(20, 0, 20, 0);
        where.Children.Add(trouble.At(2));
        where.Children.Add(time.At(3));

        // The curve goes over the picture as a whole, and moves what is seen: the mouse is taken
        // by a sheet in front of it, which looks up what is behind the glass there.
        all = new Grid { Effect = curve, IsHitTestVisible = false };
        all.Children.Add(ground);
        all.Children.Add(new Scales());
        all.Children.Add(row);
        all.Children.Add(where);
        var sheet = new Border { Background = Brushes.Transparent };
        sheet.MouseLeftButtonDown += (_, e) => e.Handled = Press(e.GetPosition(all)) || Take(e.GetPosition(all)) && sheet.CaptureMouse();
        sheet.MouseMove += (_, e) =>
        {
            Point at = e.GetPosition(all);
            Drag(at);
            sheet.Cursor = held is not null || Under(at) is not null || ButtonAt(at) is not null ? Cursors.Hand : null;
        };
        sheet.MouseLeftButtonUp += (_, _) => sheet.ReleaseMouseCapture();
        sheet.LostMouseCapture += (_, _) => LetGo();
        var both = new Grid();
        both.Children.Add(all);
        both.Children.Add(sheet);
        Content = both;
    }

    /// <summary>For --demo --shots: whether a press at a point of the glass is on a mute square.</summary>
    public bool IsButton(Point seen) => ButtonAt(seen) is not null;

    /// <summary>Presses the mute square seen at a point of the glass, if there is one.</summary>
    public bool Press(Point seen)
    {
        if (ButtonAt(seen) is not GlassStrip strip)
        {
            return false;
        }
        hub.ToggleMute(strip.Channel);
        return true;
    }

    /// <summary>Takes hold of the fader seen at a point of the glass, if there is one.</summary>
    public bool Take(Point seen)
    {
        held = Under(seen);
        wanted = held?.Take(On(held, seen));
        return held is not null;
    }

    public void Drag(Point seen)
    {
        if (held is null)
        {
            return;
        }
        wanted = held.Drag(On(held, seen));
        if (wanted is null)
        {
            held = null; // something else is on the fader now, or a hand
        }
    }

    public void LetGo()
    {
        Send();
        held?.LetGo();
        held = null;
    }

    private GlassStrip? Under(Point seen) => Array.Find(strips, strip => strip.Takes(On(strip, seen)));

    private GlassStrip? ButtonAt(Point seen) => Array.Find(strips, strip => strip.Presses(On(strip, seen)));

    private Point On(GlassStrip strip, Point seen) => all.TranslatePoint(curve.Behind(seen, all.RenderSize), strip);

    /// <summary>The place it was last dragged to, once a frame at the most.</summary>
    private void Send()
    {
        if (held is not null && wanted is int level)
        {
            hub.Move(held.Channel, level);
        }
        wanted = null;
    }

    public override void Frame(double seconds, long milliseconds)
    {
        Send();
        MixerSnapshot now = hub.Mixer;
        for (int i = 0; i < strips.Length; i++)
        {
            strips[i].Show(now.Faders[i < 4 ? i + 1 : ProtocolConstants.MasterChannel]);
            strips[i].Step(seconds, milliseconds);
        }
        ground.Step(seconds, now.Faders);
        time.Set(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
        if (!ReferenceEquals(now, named))
        {
            named = now;
            output.Set((now.OutputName ?? "None").ToUpper(CultureInfo.CurrentCulture));
            input.Set((now.MicName ?? "None").ToUpper(CultureInfo.CurrentCulture));
            // Five empty faders in a mode of its own: why.
            ModeView mode = now.Modes.First(m => m.Id == now.Mode);
            trouble.Set(mode.Problem is not null ? $"{mode.Name} MODE: SEE THE MIDI PAGE".ToUpper(CultureInfo.CurrentCulture)
                : now.Mode != MixerEngine.MixerMode && !now.Faders.Any(f => f.Assigned) ? "NO TRACKS YET: SEE THE MIDI PAGE"
                : string.Empty);
        }
    }
}

/// <summary>The scale down each side of the glass, and the scan over the horizon.</summary>
internal sealed class Scales : Still
{
    private static readonly Pen Long = Paint.Line("#d9fff6", 1.6);
    private static readonly Pen Short = Paint.Line("#8cbef5eb", 1.6);

    protected override void Draw(Size size)
    {
        double foot = Math.Round(size.Height - GlassStrip.Under);
        Layer(drawing =>
        {
            for (int i = 0; i <= 20; i++)
            {
                double y = Math.Round(foot - (foot - GlassStrip.Top) * i / 20);
                (Pen pen, double length) = i % 2 == 0 ? (Long, 34.0) : (Short, 20.0);
                drawing.DrawLine(pen, new Point(38, y), new Point(38 + length, y));
                drawing.DrawLine(pen, new Point(size.Width - 38, y), new Point(size.Width - 38 - length, y));
            }
            var random = new Random(4);
            for (int i = 0; i < 19; i++)
            {
                double y = 70 + i * 8.5 + random.NextDouble() * 8;
                Pen scan = Paint.Line(Color.FromArgb((byte)(26 + random.Next(80)), 50, 235, 205), 0.8);
                drawing.DrawLine(scan, new Point(120 + random.NextDouble() * 140, y + 34 - i * 1.5), new Point(size.Width - 110 - random.NextDouble() * 150, y - 7 + random.NextDouble() * 14));
            }
        });
    }
}
