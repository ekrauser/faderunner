using System.Globalization;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using System.Windows.Media.Effects;

/// <summary>
/// One fader of the instrument as a column of light on the tube: a bright edge where the fader
/// is, its light falling away under it, the sound as two bars of steps in front, and under it
/// the number and the name. The page has the mouse, and tells it when it is dragged.
///
/// The picture moves in every frame, so nothing here is drawn or blurred again for a frame's
/// sake. What stands still is a picture that is kept, and what moves smoothly is a kept
/// picture that is only moved. What is left to draw when the sound changes is a few rectangles.
/// </summary>
internal sealed class GlassStrip : FrameworkElement
{
    /// <summary>Where the column starts, from the top of the glass.</summary>
    public const double Top = 86;

    /// <summary>From the foot of the column to the foot of the glass: the number and the name are there.</summary>
    public const double Under = 206;

    private const double Rung = 8;    // a step of a level bar and the gap over it
    private const double BarWide = 30;
    private const double MeterFallPerSecond = 100 / 1.2;
    private const double PeakHoldSeconds = 1.0;

    // A second line too long for the column runs through it as it does on the display
    // (fr_display.c): it stands, runs round once, and stands again.
    private const double LineHoldSeconds = 2.0;
    private const double LinePixelsPerSecond = 25;
    private const double LineGap = 24;

    private const double Reach = 16;         // this near to its edge a press takes hold of it and does not move it
    private const double AfterDrag = 0.25;   // seconds until the mixer's own word on the level is in

    // The tube's own colours: they are the picture's, not the controls'.
    private static readonly Brush Behind = Paint.Down("#59020e0f", "#b8020e0f");
    private static readonly Pen Frame = Paint.Line("#5450e1d7", 1);
    private static readonly Brush Dots = Theme.Solid("#78e6d7", 0.2);
    private static readonly Pen Rule = Paint.Line("#cc6ef0e6", 1.4);
    private static readonly Pen Thin = Paint.Line("#736ef0e6", 1);
    private static readonly Brush Pale = Light("#ffe2a0");
    private static readonly Brush Amber = Light("#ffb03c");
    private static readonly Brush Ember = Light("#ff5c40");
    private static readonly Brush Grey = Light("#6f9a98");
    private static readonly Brush EdgePale = Theme.Solid("#fffbe8");
    private static readonly Brush EdgeAmber = Theme.Solid("#fff0cf");
    private static readonly Brush EdgeEmber = Theme.Solid("#ffd9cb");
    private static readonly Brush EdgeGrey = Theme.Solid("#8fb5b2");
    private static readonly Brush Diamond = Theme.Solid("#061415");
    private static readonly Pen DiamondEdge = Paint.Line("#e6e6fff8", 1.2);
    private static readonly Brush Loudest = Theme.Solid("#f4fffb");
    private static readonly Brush Thrown = Theme.Solid("#46f0d7");
    private static readonly Brush Bright = Theme.Solid("#e6fffa");
    private static readonly Brush Held = Theme.Solid("#ffc873");
    private static readonly Brush Soft = Theme.Solid("#6cc9c3");
    private static readonly Brush Faint = Theme.Solid("#4fc4c0");
    private static readonly Brush Dim = Theme.Solid("#5a8f8c");
    private static readonly Pen Mark = Paint.Line("#ffb040", 2);
    private static readonly Pen ButtonEdge = Paint.Line("#6fe0d8", 1.2);
    private static readonly Brush Red = Theme.Solid("#ff4a30");
    private static readonly Brush Ink = Theme.Solid("#04100f");

    private readonly int channel;
    private readonly DrawingVisual body = new();
    private readonly ContainerVisual shaft = new();
    private readonly DrawingVisual fall = new();
    private readonly DrawingVisual edge = new();
    private readonly DrawingVisual edgeGlow = Soften(9, 0.8);
    private readonly DrawingVisual[] thrown = [new(), new()];
    private readonly ScaleTransform[] reach = [new(), new()];
    private readonly DrawingVisual bars = new();
    private readonly DrawingVisual words = new();
    private readonly DrawingVisual wordsGlow = Soften(8, 0.55);
    private readonly ContainerVisual ticker = new();
    private readonly DrawingVisual tickerText = new();
    private readonly TranslateTransform run = new();
    private readonly DrawingVisual lamp = new();
    private readonly DrawingVisual lampGlow = Soften(10, 0.9);
    private readonly DrawingVisual mark = new();
    private readonly TranslateTransform lift = new();
    private readonly VisualCollection layers;

    // The geometry of the last layout.
    private Rect column;
    private int rungs;
    private readonly Rect[] block = new Rect[2];
    private Brush? steps;
    private Brush? high;

    // What is drawn now.
    private FaderView view;
    private double level;
    private double touch;
    private double glow;
    private readonly double[] bar = new double[2];
    private readonly double[] peak = new double[2];
    private readonly double[] peakAge = new double[2];
    private (int, int, int, int) barsDrawn;
    private (bool, bool, bool, SlotKind) edgeDrawn;
    private double markDrawn = -1;
    private double lampDrawn = -1;
    private (string, string, bool, bool, bool, SlotKind) wordsDrawn;
    private string line = string.Empty;
    private long lineSince;
    private double lineWidth;
    private long clock;
    private bool placed;

    // The window's hand on it.
    private double? dragged;
    private string draggedWhat = string.Empty;
    private double grip;
    private double letGo;

    public GlassStrip(int channel)
    {
        this.channel = channel;
        view = new FaderView(channel, false, string.Empty, 0, false, false, null, LedMode.Off, 0, 0, 0);
        edge.Children.Add(edgeGlow);
        words.Children.Add(wordsGlow);
        lamp.Children.Add(lampGlow);
        fall.Transform = lift;
        edge.Transform = lift;
        shaft.Children.Add(fall);
        tickerText.Transform = run;
        ticker.Children.Add(tickerText);
        for (int side = 0; side < 2; side++)
        {
            thrown[side].Transform = reach[side];
        }
        layers = new VisualCollection(this) { body, shaft, thrown[0], thrown[1], bars, edge, words, ticker, lamp, mark };
        AutomationProperties.SetName(this, Title);
        SnapsToDevicePixels = true;
        IsHitTestVisible = false;
        Loaded += (_, _) => Keep();
    }

    private string Title => channel == ProtocolConstants.MasterChannel ? "Master" : "Fader " + channel;

    private double Foot => column.Bottom;

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    protected override int VisualChildrenCount => layers.Count;

    protected override Visual GetVisualChild(int index) => layers[index];

    /// <summary>A part's glow is a blur, and a blur that is not kept is worked out again for every frame.</summary>
    private void Keep()
    {
        foreach (DrawingVisual part in new[] { body, fall, edge, thrown[0], thrown[1], words, tickerText, lamp })
        {
            part.CacheMode = new BitmapCache(VisualTreeHelper.GetDpi(this).DpiScaleX) { EnableClearType = false, SnapsToDevicePixels = true };
        }
    }

    /// <summary>New facts. They are drawn by the next <see cref="Step"/>.</summary>
    public void Show(FaderView now)
    {
        if (now.Assigned != view.Assigned || now.Name != view.Name || now.Level != view.Level || now.Muted != view.Muted
            || now.Text != view.Text || now.Kind != view.Kind)
        {
            string muted = now.Kind switch { SlotKind.Light => ", off", SlotKind.Controller => ", on", _ => ", muted" };
            // A track's level is what its program calls it: a percentage of the fader's travel says nothing about it.
            string says = now.Kind == SlotKind.Track ? now.Text : Percent(now.Level) + (now.Text.Length > 0 ? ", playing " + now.Text : string.Empty);
            AutomationProperties.SetName(this, now.Assigned
                ? $"{Title}: {now.Name}{(says.Length > 0 ? ", " + says : string.Empty)}{(now.Muted ? muted : string.Empty)}"
                : Title + ": empty");
        }
        view = now;
    }

    public int Channel => channel;

    /// <summary>It is out: muted, or a light that is off. A controller's button that is on is not that.</summary>
    private bool Out => view.Muted && view.Kind != SlotKind.Controller;

    /// <summary>What runs under the name. A track's second line is its value, and is the large thing instead.</summary>
    private string Ticker => view.Kind == SlotKind.Track ? string.Empty : view.Text;

    /// <summary>A hand is on it, the real one or the mouse.</summary>
    private bool InHand { get; set; }

    /// <summary>True where a press takes hold of the fader.</summary>
    public bool Takes(Point at) => view.Assigned && !view.Touched && at.X >= column.Left - 4 && at.X <= column.Right + 4 && at.Y >= column.Top - Reach && at.Y <= Foot + 14;

    /// <summary>True on the square under the column and close round it, and on the plate that says it is muted.</summary>
    public bool Presses(Point at) => view.Assigned
        && (Rect.Inflate(Button(), 12, 10).Contains(at) || view.Muted && new Rect(column.Right - 56, Foot + 46, 60, 28).Contains(at));

    /// <summary>Takes hold: of the edge if it is near, or brings the edge to the press.</summary>
    public int Take(Point at)
    {
        double edgeAt = Foot - column.Height * level / ProtocolConstants.MaxLevel;
        grip = Math.Abs(at.Y - edgeAt) <= Reach ? at.Y - edgeAt : 0;
        draggedWhat = view.Name;
        letGo = 0;
        return Drag(at) ?? 0;
    }

    /// <summary>The level it is dragged to, or null if it is no longer what was taken hold of, or a hand has it.</summary>
    public int? Drag(Point at)
    {
        if (!view.Assigned || view.Touched || view.Name != draggedWhat)
        {
            dragged = null;
            return null;
        }
        int to = (int)Math.Round(Math.Clamp((Foot - (at.Y - grip)) / column.Height, 0, 1) * ProtocolConstants.MaxLevel);
        dragged = to;
        return to;
    }

    public void LetGo() => letGo = AfterDrag;

    /// <summary>Moves everything on by one frame.</summary>
    public void Step(double seconds, long milliseconds)
    {
        clock = milliseconds;
        if (column.Width <= 0)
        {
            return;
        }

        // The edge follows a finger at once and glides to anything else, as the motor would.
        if (letGo > 0 && (letGo -= seconds) <= 0 || view.Touched || !view.Assigned)
        {
            dragged = null;
        }
        InHand = view.Touched || dragged is not null;
        double wanted = view.Assigned ? dragged ?? view.Level : 0;
        double gap = wanted - level;
        level = InHand || !placed || Math.Abs(gap) < 1 ? wanted : level + gap * Math.Min(1, seconds * 14);
        placed = true;
        touch = Approach(touch, InHand ? 1 : 0, seconds * 9);
        bool marked = view.Assigned && LedLook.Marks(view.Kind, view.Muted);
        double wantedGlow = LedLook.BrightnessAt(view.Led, view.LedBrightness, marked, milliseconds) / 100.0;
        glow = Approach(glow, wantedGlow, seconds * 22);

        for (int side = 0; side < 2; side++)
        {
            double target = side == 0 ? view.MeterLeft : view.MeterRight;
            bar[side] = Math.Max(target, bar[side] - MeterFallPerSecond * seconds);
            peakAge[side] += seconds;
            if (bar[side] >= peak[side])
            {
                peak[side] = bar[side];
                peakAge[side] = 0;
            }
            else if (peakAge[side] > PeakHoldSeconds)
            {
                peak[side] = Math.Max(bar[side], peak[side] - MeterFallPerSecond * seconds);
            }
        }
        DrawChanged(false);
    }

    protected override Size MeasureOverride(Size available) =>
        new(double.IsInfinity(available.Width) ? 172 : available.Width, double.IsInfinity(available.Height) ? 700 : available.Height);

    protected override Size ArrangeOverride(Size size)
    {
        double width = Math.Round(Math.Clamp(size.Width * 0.76, 104, 190) / 2) * 2;
        column = new Rect(Math.Round((size.Width - width) / 2), Top, width, Math.Max(Rung * 4, Math.Round(size.Height - Under - Top)));
        rungs = (int)((column.Height - 6) / Rung);
        double tall = rungs * Rung;
        block[0] = new Rect(column.Left + 13, Foot - 3 - tall, BarWide, tall);
        block[1] = new Rect(column.Right - 13 - BarWide, Foot - 3 - tall, BarWide, tall);
        steps = Paint.Rows("#e046f0d7", Rung, 5, block[0].Top + 3);
        high = Paint.Rows("#f0e6fff5", Rung, 5, block[0].Top + 3);
        shaft.Clip = new RectangleGeometry(column);
        return size;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Redraw();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Keep();
        Redraw();
    }

    /// <summary>All of it again, for a new size.</summary>
    public void Redraw()
    {
        if (column.Width <= 0 || ActualHeight <= 0)
        {
            return;
        }
        using (DrawingContext drawing = body.RenderOpen())
        {
            DrawBody(drawing);
        }
        for (int side = 0; side < 2; side++)
        {
            // The light a whole bar would throw: made once, and drawn out to the steps that are lit.
            reach[side].CenterY = block[side].Bottom;
            DrawingVisual spread = Soften(9, 0.42);
            using (DrawingContext drawing = spread.RenderOpen())
            {
                drawing.DrawRectangle(Thrown, null, block[side]);
            }
            thrown[side].Children.Clear();
            thrown[side].Children.Add(spread);
        }
        DrawChanged(true);
    }

    private static double Approach(double from, double to, double step) =>
        Math.Abs(to - from) <= step ? to : from + Math.Sign(to - from) * step;

    private void DrawBody(DrawingContext drawing)
    {
        drawing.DrawRectangle(Behind, null, column);
        drawing.DrawRoundedRectangle(null, Frame, new Rect(column.Left - 0.5, column.Top - 6.5, column.Width + 1, column.Height + 13), 5, 5);
        for (int tenth = 1; tenth < 10; tenth++)
        {
            double y = Math.Round(Foot - column.Height * tenth / 10);
            for (double x = column.Left + 4; x < column.Right - 3; x += 5)
            {
                drawing.DrawRectangle(Dots, null, new Rect(x, y, 1.4, 1));
            }
        }
        drawing.DrawLine(Rule, new Point(column.Left, Foot + 20), new Point(column.Right, Foot + 20));
        FormattedText tag = Letters(channel == ProtocolConstants.MasterChannel ? "MASTER" : "CH " + channel, Theme.Read, 13, Faint, 0);
        drawing.DrawText(tag, new Point(column.Left + 1, Foot + 25));
        drawing.DrawRectangle(null, ButtonEdge, Button());
        drawing.DrawLine(Thin, new Point(column.Left, Foot + 105), new Point(column.Right, Foot + 105));
    }

    /// <summary>The fader's button.</summary>
    private Rect Button() => new(column.Right - 14, Foot + 25.5, 13, 13);

    // ---- What changes ---------------------------------------------------------------

    private void DrawChanged(bool all)
    {
        lift.Y = Math.Round(Foot - column.Height * Math.Round(level) / ProtocolConstants.MaxLevel);
        var edgeNow = (view.Assigned, view.Muted, InHand, view.Kind);
        if (all || edgeNow != edgeDrawn)
        {
            edgeDrawn = edgeNow;
            using (DrawingContext drawing = fall.RenderOpen())
            {
                if (view.Assigned)
                {
                    drawing.DrawRectangle(Out ? Grey : InHand ? Amber : view.Kind == SlotKind.Light ? Ember : Pale, null,
                        new Rect(column.Left + 3, 0, column.Width - 6, column.Height));
                }
            }
            Twice(edge, edgeGlow, DrawEdge);
        }
        var barsNow = (Lit(bar[0]), Lit(bar[1]), Lit(peak[0]), Lit(peak[1]));
        if (all || barsNow != barsDrawn)
        {
            barsDrawn = barsNow;
            using (DrawingContext drawing = bars.RenderOpen())
            {
                DrawBars(drawing);
            }
            reach[0].ScaleY = barsNow.Item1 / (double)rungs;
            reach[1].ScaleY = barsNow.Item2 / (double)rungs;
        }
        var wordsNow = (view.Name, view.Kind == SlotKind.Track ? view.Text : Whole(level), view.Muted, view.Assigned, InHand, view.Kind);
        bool said = all || wordsNow != wordsDrawn;
        if (said)
        {
            wordsDrawn = wordsNow;
            Twice(words, wordsGlow, DrawWords);
        }
        if (all || Ticker != line || said && !view.Assigned)
        {
            line = Ticker;
            lineSince = clock;
            DrawTicker();
        }
        run.X = -LineRun();
        double lampNow = Math.Round(glow, 2);
        if (all || lampNow != lampDrawn)
        {
            lampDrawn = lampNow;
            Twice(lamp, lampGlow, drawing =>
            {
                drawing.PushOpacity(lampNow);
                drawing.DrawRectangle(Red, null, Rect.Inflate(Button(), -3, -3));
                drawing.Pop();
            });
        }
        double markNow = Math.Round(touch, 2);
        if (all || markNow != markDrawn)
        {
            // The machine marks the fader a hand is on, as it marks what it follows in a picture.
            markDrawn = markNow;
            using DrawingContext drawing = mark.RenderOpen();
            drawing.PushOpacity(markNow);
            var box = new Rect(column.Left - 9, column.Top - 15, column.Width + 18, column.Height + 184);
            foreach ((Point corner, int right, int down) in new[] { (box.TopLeft, 1, 1), (box.TopRight, -1, 1), (box.BottomLeft, 1, -1), (box.BottomRight, -1, -1) })
            {
                drawing.DrawLine(Mark, corner, new Point(corner.X + 16 * right, corner.Y));
                drawing.DrawLine(Mark, corner, new Point(corner.X, corner.Y + 16 * down));
            }
            drawing.Pop();
        }
    }

    private int Lit(double value) => (int)Math.Round(value / 100 * rungs);

    /// <summary>The steps from one up to another, counted from the foot, on one side.</summary>
    private Rect Rungs(int side, int from, int to) =>
        new(block[side].Left, block[side].Bottom - to * Rung, BarWide, (to - from) * Rung);

    private void DrawBars(DrawingContext drawing)
    {
        int loud = rungs * 6 / 10;
        for (int side = 0; side < 2; side++)
        {
            int on = side == 0 ? barsDrawn.Item1 : barsDrawn.Item2;
            int top = side == 0 ? barsDrawn.Item3 : barsDrawn.Item4;
            if (on > 0)
            {
                drawing.DrawRectangle(steps, null, Rungs(side, 0, Math.Min(on, loud)));
            }
            if (on > loud)
            {
                drawing.DrawRectangle(high, null, Rungs(side, loud, on));
            }
            if (top > on)
            {
                Rect one = Rungs(side, top - 1, top);
                drawing.DrawRectangle(Loudest, null, new Rect(one.Left, one.Top + 3, BarWide, 2));
            }
        }
    }

    /// <summary>Where the fader is, drawn about the height of nothing: the picture is moved to where it is.</summary>
    private void DrawEdge(DrawingContext drawing)
    {
        if (!view.Assigned)
        {
            return;
        }
        Brush colour = Out ? EdgeGrey : InHand ? EdgeAmber : view.Kind == SlotKind.Light ? EdgeEmber : EdgePale;
        drawing.DrawRectangle(colour, null, new Rect(column.Left - 3, -2, column.Width + 6, 4));
        double middle = column.Left + column.Width / 2;
        var shape = new StreamGeometry();
        using (StreamGeometryContext draw = shape.Open())
        {
            draw.BeginFigure(new Point(middle, -11), true, true);
            draw.PolyLineTo([new(middle + 8, 0), new(middle, 11), new(middle - 8, 0)], true, false);
        }
        shape.Freeze();
        drawing.DrawGeometry(Diamond, DiamondEdge, shape);
    }

    private void DrawWords(DrawingContext drawing)
    {
        double left = column.Left;
        if (!view.Assigned)
        {
            drawing.DrawText(Letters("--", Theme.Block, 52, Dim, 0), new Point(left - 1, Foot + 34));
            drawing.DrawText(Letters("NO SIGNAL", Theme.Read, 17, Dim, column.Width), new Point(left + 1, Foot + 111));
            return;
        }
        // The level is the large thing. Muted, it is still there, and dimmer.
        Brush colour = Out ? Dim : InHand ? Held : Bright;
        if (view.Kind == SlotKind.Track)
        {
            // In its program's own words, as large as the column has room for.
            double room = column.Width - 16;
            FormattedText value = Letters(view.Text, Theme.Block, 40, colour, 0);
            if (value.Width > room)
            {
                value = Letters(view.Text, Theme.Block, 40 * room / value.Width, colour, 0);
            }
            drawing.DrawText(value, new Point(left - 1, Foot + 102 - value.Height));
        }
        else
        {
            FormattedText percent = Letters(Whole(level), Theme.Block, 52, colour, 0);
            drawing.DrawText(percent, new Point(left - 2, Foot + 34));
            drawing.DrawText(Letters("%", Theme.Read, 17, Faint, 0), new Point(left + percent.Width + 3, Foot + 75));
        }
        // A long name is written smaller before it is cut.
        string called = view.Name.ToUpper(CultureInfo.CurrentCulture);
        FormattedText name = Letters(called, Theme.Read, 18, Bright, 0);
        if (name.Width > column.Width)
        {
            name = Letters(called, Theme.Read, 15, Bright, column.Width);
        }
        drawing.DrawText(name, new Point(left + 1, Foot + 111));
        if (view.Muted)
        {
            // Reversed out, as a sign says something loudly. A light is off, not muted, and a controller's button is on.
            FormattedText muted = Letters(
                view.Kind switch { SlotKind.Light => "OFF", SlotKind.Controller => "ON", _ => "MUTE" }, Theme.Block, 14, Ink, 0);
            // A track's value may be as wide as the column: its plate is over it.
            double top = view.Kind == SlotKind.Track ? Foot + 41 : Foot + 50;
            var plate = new Rect(column.Right - muted.Width - 12, top, muted.Width + 12, 20);
            drawing.DrawRectangle(Out ? Red : Held, null, plate);
            drawing.DrawText(muted, new Point(plate.Left + 6, plate.Top + (plate.Height - muted.Height) / 2));
        }
    }

    /// <summary>How far to the left the second line has run, in pixels. Nothing for one that fits.</summary>
    private int LineRun()
    {
        if (lineWidth <= column.Width)
        {
            return 0;
        }
        double round = LineHoldSeconds + (lineWidth + LineGap) / LinePixelsPerSecond;
        double into = (clock - lineSince) / 1000.0 % round;
        return into < LineHoldSeconds ? 0 : (int)((into - LineHoldSeconds) * LinePixelsPerSecond);
    }

    /// <summary>
    /// What is playing, under the name. It is written once, with its start again after its end
    /// if it is too long for the column, and that picture is then only slid along behind a slot.
    /// </summary>
    private void DrawTicker()
    {
        ticker.Clip = new RectangleGeometry(new Rect(column.Left, Foot + 130, column.Width, 22));
        using DrawingContext drawing = tickerText.RenderOpen();
        lineWidth = 0;
        if (line.Length == 0 || !view.Assigned)
        {
            return;
        }
        FormattedText text = Letters(line, Theme.Read, 14, Soft, 0);
        lineWidth = text.WidthIncludingTrailingWhitespace;
        drawing.DrawText(text, new Point(column.Left + 1, Foot + 133));
        if (lineWidth > column.Width)
        {
            drawing.DrawText(text, new Point(column.Left + 1 + lineWidth + LineGap, Foot + 133));
        }
    }

    /// <param name="room">The width it is cut to, with an ellipsis; 0 for all of it on one line.</param>
    private FormattedText Letters(string text, FontFamily family, double size, Brush colour, double room) => new(
        text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface(family, FontStyles.Normal, family == Theme.Block ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, colour,
        VisualTreeHelper.GetDpi(this).PixelsPerDip)
    {
        MaxTextWidth = room,
        MaxLineCount = 1,
        Trimming = TextTrimming.CharacterEllipsis,
    };

    private static string Whole(double level) => ((int)Math.Round(level / 10)).ToString(CultureInfo.InvariantCulture);

    private static string Percent(int value) => Math.Round(value / 10.0).ToString(CultureInfo.InvariantCulture) + " %";

    /// <summary>Draws a part, and the same once more for the part that shows it out of focus.</summary>
    private static void Twice(DrawingVisual part, DrawingVisual? spread, Action<DrawingContext> paint)
    {
        var picture = new DrawingGroup();
        using (DrawingContext drawing = picture.Open())
        {
            paint(drawing);
        }
        picture.Freeze();
        foreach (DrawingVisual? layer in new[] { part, spread })
        {
            if (layer is not null)
            {
                using DrawingContext drawing = layer.RenderOpen();
                drawing.DrawDrawing(picture);
            }
        }
    }

    /// <summary>A layer that shows what is drawn on it out of focus.</summary>
    private static DrawingVisual Soften(double radius, double strength) =>
        new() { Effect = new BlurEffect { Radius = radius, RenderingBias = RenderingBias.Performance }, Opacity = strength };

    /// <summary>A column's light: strong under the edge, and nearly gone a hand further down.</summary>
    private static LinearGradientBrush Light(string colour)
    {
        Color full = Paint.Of(colour);
        Color At(byte alpha) => Color.FromArgb(alpha, full.R, full.G, full.B);
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 230), MappingMode = BrushMappingMode.Absolute };
        brush.GradientStops.Add(new GradientStop(At(178), 0));
        brush.GradientStops.Add(new GradientStop(At(100), 0.14));
        brush.GradientStops.Add(new GradientStop(At(12), 1));
        brush.Freeze();
        return brush;
    }
}
