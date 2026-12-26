using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Media;

/// <summary>
/// What a button's light does, as a trace: the last four seconds, now at the right. The wave
/// is drawn when the pattern or the brightness changes, and after that only moved.
/// </summary>
internal sealed class Scope : FrameworkElement
{
    private const int Shown = 4000;      // milliseconds across
    private const int Period = 2000;     // every pattern comes round in this

    private static readonly Pen Trace = Paint.Line(BrandArt.Ember, 1.8);
    private static readonly Pen Glow = Paint.Line("#38ff6a3c", 7);
    private static readonly Pen Mark = Paint.Line("#2650e1d4", 1);
    private static readonly Brush Back = Theme.Solid("#020b0c", 0.55);

    private readonly VisualCollection layers;
    private readonly ContainerVisual window = new();
    private readonly DrawingVisual wave = new();
    private readonly TranslateTransform along = new();
    private (LedMode Mode, int Brightness, Size Size) drawn;

    public Scope()
    {
        wave.Transform = along;
        window.Children.Add(wave);
        layers = new VisualCollection(this) { window };
        IsHitTestVisible = false;
    }

    protected override int VisualChildrenCount => layers.Count;

    protected override Visual GetVisualChild(int index) => layers[index];

    public void Step(LedMode mode, int brightness, long milliseconds)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }
        if (drawn != (mode, brightness, RenderSize))
        {
            drawn = (mode, brightness, RenderSize);
            window.Clip = new RectangleGeometry(new Rect(RenderSize));
            wave.CacheMode = new BitmapCache(VisualTreeHelper.GetDpi(this).DpiScaleX);
            Draw(mode, brightness);
        }
        along.X = -(milliseconds % Period) * ActualWidth / Shown;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        drawing.DrawRectangle(Back, null, new Rect(RenderSize));
        for (int i = 1; i < 8; i++)
        {
            double x = Math.Round(ActualWidth * i / 8) + 0.5;
            drawing.DrawLine(Mark, new Point(x, 0), new Point(x, ActualHeight));
        }
        double middle = Math.Round(ActualHeight / 2) + 0.5;
        drawing.DrawLine(Mark, new Point(0, middle), new Point(ActualWidth, middle));
    }

    private void Draw(LedMode mode, int brightness)
    {
        const int step = 25; // finer than the shortest thing any pattern does
        double Height(int at) => ActualHeight - 8 - (ActualHeight - 16) * LedLook.BrightnessAt(mode, brightness, true, at) / 100.0;
        double Across(int at) => at * ActualWidth / Shown;

        var line = new StreamGeometry();
        using (StreamGeometryContext draw = line.Open())
        {
            double last = Height(0);
            draw.BeginFigure(new Point(0, last), false, false);
            for (int at = step; at <= Shown + Period; at += step)
            {
                double next = Height(at);
                if (Math.Abs(next - last) > ActualHeight / 6)
                {
                    draw.LineTo(new Point(Across(at), last), true, false); // switched, not faded
                }
                draw.LineTo(new Point(Across(at), next), true, false);
                last = next;
            }
        }
        line.Freeze();
        using DrawingContext drawing = wave.RenderOpen();
        drawing.DrawGeometry(null, Glow, line);
        drawing.DrawGeometry(null, Trace, line);
    }
}

internal enum CableState
{
    /// <summary>Nothing goes over it.</summary>
    Idle,

    /// <summary>Something is under way: as far as it has got, or going round if that is not known.</summary>
    Busy,

    On,

    /// <summary>It should carry something and does not.</summary>
    Broken,
}

/// <summary>What joins two boxes that stand side by side, and whether it carries anything.</summary>
internal sealed class Cable : FrameworkElement
{
    private const int Threads = 6;       // on each side of the middle one

    private static readonly Color On = Paint.Of("#50e1d4");
    private static readonly Color Busy = Paint.Of("#ffb040");
    private static readonly Color Broken = Paint.Of("#ff4d38");
    private static readonly Color Idle = Paint.Of("#6c9c98");

    private CableState state = (CableState)(-1);
    private double done;
    private double round;

    public Cable() => IsHitTestVisible = false;

    /// <param name="share">How much of what is under way is done, 0 to 1; less than 0 if that is not known.</param>
    public void Set(CableState now, double share = -1)
    {
        if (now != state || share != done)
        {
            (state, done) = (now, share);
            InvalidateVisual();
        }
    }

    public void Step(double seconds)
    {
        if (state == CableState.Busy && done < 0)
        {
            round = (round + seconds / 1.4) % 1;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawing)
    {
        double wide = ActualWidth;
        double middle = Math.Round(ActualHeight / 2);
        if (wide < 30)
        {
            return;
        }
        switch (state)
        {
            case CableState.On:
                Bundle(drawing, 6, wide - 6, middle, On, 1);
                End(drawing, 6, middle, On);
                End(drawing, wide - 6, middle, On);
                break;

            case CableState.Busy:
                Bundle(drawing, 6, wide - 6, middle, Idle, 0.4);
                double from = done < 0 ? round * 0.8 : 0;
                double to = done < 0 ? from + 0.2 : Math.Clamp(done, 0, 1);
                drawing.PushClip(new RectangleGeometry(new Rect(6 + (wide - 12) * from, 0, (wide - 12) * (to - from), ActualHeight)));
                Bundle(drawing, 6, wide - 6, middle, Busy, 1);
                drawing.Pop();
                End(drawing, 6, middle, Busy);
                End(drawing, wide - 6, middle, done >= 1 ? Busy : Idle);
                break;

            case CableState.Broken:
                double half = wide / 2;
                Bundle(drawing, 6, half - 13, middle, Broken, 0.9);
                Bundle(drawing, half + 13, wide - 6, middle, Broken, 0.45);
                Pen cross = Pen(Broken, 1, 2);
                drawing.DrawLine(cross, new Point(half - 5, middle - 5), new Point(half + 5, middle + 5));
                drawing.DrawLine(cross, new Point(half - 5, middle + 5), new Point(half + 5, middle - 5));
                End(drawing, 6, middle, Broken);
                End(drawing, wide - 6, middle, Broken);
                break;

            default:
                var dashed = new Pen(new SolidColorBrush(Idle), 1.2) { DashStyle = new DashStyle([4, 5], 0) };
                drawing.DrawLine(dashed, new Point(6, middle), new Point(wide - 6, middle));
                End(drawing, 6, middle, Idle);
                End(drawing, wide - 6, middle, Idle);
                break;
        }
    }

    private static void Bundle(DrawingContext drawing, double from, double to, double y, Color colour, double strength)
    {
        drawing.DrawLine(Pen(colour, 0.16 * strength, 9), new Point(from, y), new Point(to, y));
        for (int thread = -Threads; thread <= Threads; thread++)
        {
            double share = thread == 0 ? 0.95 : 0.5 * Math.Exp(-thread * thread / 12.0);
            var line = new StreamGeometry();
            using (StreamGeometryContext draw = line.Open())
            {
                double reach = (to - from) / 3;
                draw.BeginFigure(new Point(from, y), false, false);
                draw.BezierTo(new Point(from + reach, y + thread * 2.6), new Point(to - reach, y + thread * 2.6), new Point(to, y), true, false);
            }
            line.Freeze();
            drawing.DrawGeometry(null, Pen(colour, share * strength, thread == 0 ? 2.2 : 0.7), line);
        }
    }

    private static void End(DrawingContext drawing, double x, double y, Color colour) =>
        drawing.DrawRectangle(new SolidColorBrush(colour), null, new Rect(x - 4, y - 4, 8, 8));

    private static Pen Pen(Color colour, double strength, double thickness) =>
        Paint.Line(Color.FromArgb((byte)(255 * strength), colour.R, colour.G, colour.B), thickness);
}

/// <summary>
/// One fader's travel on the scale its position is read on, 0 to 4095: the two ends the board
/// has learned, what lies between them, and where the lever stands now.
/// </summary>
internal sealed class Travel : FrameworkElement
{
    private const double Full = 4095;    // counts: the controller's converter has 12 bits
    private const double FullLevel = 1000;

    private static readonly Pen Edge = Paint.Line("#4450e1d4", 1);
    private static readonly Pen Tick = Paint.Line("#5a8fd8d0", 1);
    private static readonly Pen EndLine = Paint.Line("#f4feff", 2);
    private static readonly Pen Lever = Paint.Line("#ffb548", 2.4);
    private static readonly Brush Between = Theme.Solid("#50e1d4", 0.2);
    private static readonly Brush Running = Theme.Solid("#ff4d38", 0.3);
    private static readonly Brush Ink = Theme.Solid("#061415");
    private static readonly Brush Words = Theme.Solid("#9cc4cd");
    private static readonly Pen Unknown = Dashed();

    private (bool Known, int Low, int High, bool Flipped, bool Runs) its;
    private double wanted = -1;
    private double at = -1;

    public Travel()
    {
        Height = 40;
        IsHitTestVisible = false;
    }

    public void Set(bool known, int low, int high, bool flipped, bool runs, int level)
    {
        wanted = known ? Math.Clamp(level / FullLevel, 0, 1) : -1;
        if (its != (known, low, high, flipped, runs))
        {
            its = (known, low, high, flipped, runs);
            at = wanted;
            InvalidateVisual();
        }
    }

    /// <summary>The board says where the levers are a few times a second; the mark glides between.</summary>
    public void Step(double seconds)
    {
        if (Math.Abs(wanted - at) < 0.001)
        {
            return;
        }
        at = at < 0 || wanted < 0 ? wanted : at + (wanted - at) * Math.Min(1, seconds * 9);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        double wide = Math.Max(0, ActualWidth - 2);
        double X(double counts) => Math.Round(1 + wide * Math.Clamp(counts / Full, 0, 1));
        const double top = 7;
        const double foot = 24;
        for (int i = 0; i <= 16; i++)
        {
            double x = X(Full * i / 16) + 0.5;
            drawing.DrawLine(Tick, new Point(x, i % 4 == 0 ? 0 : 3), new Point(x, 5));
        }
        var box = new Rect(1.5, top + 0.5, Math.Max(0, wide - 1), foot - top);
        if (!its.Known)
        {
            drawing.DrawRectangle(its.Runs ? Running : null, Unknown, box);
            return;
        }
        drawing.DrawRectangle(null, Edge, box);
        double low = X(its.Low);
        double high = X(its.High);
        drawing.DrawRectangle(its.Runs ? Running : Between, null, new Rect(low, top + 1, Math.Max(0, high - low), foot - top - 1));
        drawing.DrawLine(EndLine, new Point(low, top - 2), new Point(low, foot + 3));
        drawing.DrawLine(EndLine, new Point(high, top - 2), new Point(high, foot + 3));
        Number(drawing, its.Low, low, foot + 3);
        Number(drawing, its.High, high, foot + 3);
        if (at >= 0)
        {
            double lever = low + (high - low) * (its.Flipped ? 1 - at : at);
            double middle = (top + foot) / 2 + 0.5;
            drawing.DrawLine(Lever, new Point(lever, top - 1), new Point(lever, foot + 2));
            var mark = new StreamGeometry();
            using (StreamGeometryContext draw = mark.Open())
            {
                draw.BeginFigure(new Point(lever, middle - 7), true, true);
                draw.PolyLineTo([new(lever + 7, middle), new(lever, middle + 7), new(lever - 7, middle)], true, false);
            }
            mark.Freeze();
            drawing.DrawGeometry(Ink, Lever, mark);
        }
    }

    private void Number(DrawingContext drawing, int counts, double x, double y)
    {
        var text = new FormattedText(
            counts.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, new Typeface(Theme.Read, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 12, Words,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        drawing.DrawText(text, new Point(Math.Clamp(x - text.Width / 2, 0, Math.Max(0, ActualWidth - text.Width)), y));
    }

    private static Pen Dashed()
    {
        var pen = new Pen(Theme.Solid("#6c9c98"), 1) { DashStyle = new DashStyle([4, 4], 0) };
        pen.Freeze();
        return pen;
    }
}
