namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

/// <summary>What one line looks like now. Two that are equal need no drawing.</summary>
/// <param name="Cut">Its start is scrolled out of sight, and it comes from the list's edge.</param>
internal sealed record WireLook(Point From, Point To, WireKind Kind, bool Held, bool Cut);

/// <summary>
/// The lines from the sources to the faders: a bundle of threads that swells in the middle,
/// and its light. Each is kept as a picture and drawn again only when an end moves. How
/// brightly it glows follows the sound, which is only the picture's strength.
/// </summary>
internal sealed class Wires : FrameworkElement
{
    private sealed class One
    {
        public required DrawingVisual Threads { get; init; }

        public required DrawingVisual Glow { get; init; }

        public WireLook? Look { get; set; }
    }

    private const int Threads = 7;         // on each side of the middle one

    private static readonly Color Automatic = Paint.Of("#50e1d4");
    private static readonly Color Set = Paint.Of("#ebfffa");
    private static readonly Color Held = Paint.Of("#ffb040");
    private static readonly Color Waiting = Paint.Of("#6c9c98");
    private static readonly Brush Ink = Theme.Solid("#061415");

    private readonly VisualCollection layers;
    private readonly List<One> wires = [];

    public Wires()
    {
        layers = new VisualCollection(this);
        IsHitTestVisible = false;
    }

    protected override int VisualChildrenCount => layers.Count;

    protected override Visual GetVisualChild(int index) => layers[index];

    /// <summary>These lines and no others.</summary>
    public void Show(IReadOnlyList<WireLook> looks)
    {
        while (wires.Count < looks.Count)
        {
            var one = new One
            {
                Threads = new DrawingVisual(),
                Glow = new DrawingVisual { Effect = new BlurEffect { Radius = 9, RenderingBias = RenderingBias.Performance } },
            };
            // The glow is in a visual of its own, so that its strength can change without its blur being worked out again.
            var kept = new ContainerVisual();
            kept.Children.Add(one.Glow);
            Keep(kept);
            Keep(one.Threads);
            layers.Add(kept);
            layers.Add(one.Threads);
            wires.Add(one);
        }
        while (wires.Count > looks.Count)
        {
            wires.RemoveAt(wires.Count - 1);
            layers.RemoveRange(layers.Count - 2, 2);
        }
        for (int i = 0; i < looks.Count; i++)
        {
            if (looks[i] != wires[i].Look)
            {
                wires[i].Look = looks[i];
                using (DrawingContext drawing = wires[i].Threads.RenderOpen())
                {
                    Draw(drawing, looks[i], false);
                }
                using (DrawingContext drawing = wires[i].Glow.RenderOpen())
                {
                    Draw(drawing, looks[i], true);
                }
            }
        }
    }

    /// <summary>The line at a point, or the nearest one to it that is within reach; -1 for none.</summary>
    public int At(Point at)
    {
        foreach (double reach in new[] { 3.0, 8.0, 14.0 })
        {
            var pen = new Pen(Brushes.Black, reach * 2);
            int found = wires.FindIndex(one => one.Look is WireLook look && look.From != look.To && Curve(look, 0).StrokeContains(pen, at));
            if (found >= 0)
            {
                return found;
            }
        }
        return -1;
    }

    /// <summary>How loud what is on a line is, 0 to 1.</summary>
    public void Sound(int wire, double loud)
    {
        if (wire < wires.Count && VisualTreeHelper.GetParent(wires[wire].Glow) is ContainerVisual kept)
        {
            double wanted = 0.3 + 0.7 * Math.Clamp(loud, 0, 1);
            kept.Opacity += (wanted - kept.Opacity) * 0.35;
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        foreach (Visual layer in layers)
        {
            Keep((ContainerVisual)layer);
        }
    }

    private void Keep(ContainerVisual layer) =>
        layer.CacheMode = new BitmapCache(VisualTreeHelper.GetDpi(this).DpiScaleX) { EnableClearType = false };

    private static void Draw(DrawingContext drawing, WireLook look, bool glow)
    {
        Color colour = look.Held ? Held : look.Kind switch { WireKind.Fixed => Set, WireKind.Waiting => Waiting, _ => Automatic };
        double strength = look.Cut ? 0.4 : 1;
        if (look.Kind == WireKind.Waiting && !look.Held)
        {
            // Kept for something that is not there: one thin line in pieces, and no light.
            if (!glow)
            {
                var pen = new Pen(Brush(colour, 0.8 * strength), 1.2) { DashStyle = new DashStyle([4, 5], 0) };
                drawing.DrawGeometry(null, pen, Curve(look, 0));
            }
            return;
        }
        if (glow)
        {
            drawing.DrawGeometry(null, new Pen(Brush(colour, 0.9 * strength), 5), Curve(look, 0));
        }
        else
        {
            for (int thread = -Threads; thread <= Threads; thread++)
            {
                double share = Math.Exp(-thread * thread / 14.0) * strength;
                drawing.DrawGeometry(null, new Pen(Brush(colour, thread == 0 ? 0.95 * strength : 0.55 * share), thread == 0 ? 2.2 : 0.7), Curve(look, thread));
            }
        }
        drawing.DrawRectangle(Brush(colour, strength), null, new Rect(look.From.X - 4, look.From.Y - 4, 8, 8));
        drawing.DrawRectangle(Brush(colour, strength), null, new Rect(look.To.X - 4, look.To.Y - 4, 8, 8));
        if (look.Kind == WireKind.Fixed && !glow)
        {
            // Fixed there: a pin through the middle of it.
            var middle = new Point((look.From.X + look.To.X) / 2, (look.From.Y + look.To.Y) / 2);
            var pin = new StreamGeometry();
            using (StreamGeometryContext draw = pin.Open())
            {
                draw.BeginFigure(new Point(middle.X, middle.Y - 8), true, true);
                draw.PolyLineTo([new(middle.X + 8, middle.Y), new(middle.X, middle.Y + 8), new(middle.X - 8, middle.Y)], true, false);
            }
            pin.Freeze();
            drawing.DrawGeometry(Ink, new Pen(Brush(colour, strength), 1.6), pin);
        }
    }

    private static StreamGeometry Curve(WireLook look, int thread)
    {
        double reach = Math.Max(40, Math.Abs(look.To.X - look.From.X) * 0.42);
        double lean = thread * reach / 22;
        double swell = thread * 3.2;
        var curve = new StreamGeometry();
        using (StreamGeometryContext draw = curve.Open())
        {
            draw.BeginFigure(new Point(look.From.X, look.From.Y + thread * 0.4), false, false);
            draw.BezierTo(
                new Point(look.From.X + reach + lean, look.From.Y + swell), new Point(look.To.X - reach + lean, look.To.Y + swell),
                new Point(look.To.X, look.To.Y + thread * 0.4), true, false);
        }
        curve.Freeze();
        return curve;
    }

    private static SolidColorBrush Brush(Color colour, double strength)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(255 * Math.Clamp(strength, 0, 1)), colour.R, colour.G, colour.B));
        brush.Freeze();
        return brush;
    }
}
