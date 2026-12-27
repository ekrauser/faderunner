using System.Globalization;
using Faderunner.Core.Mixing;

namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

/// <summary>
/// Where everything is on a rotary switch, worked out from its words alone: a position to each,
/// evenly round the knob and clockwise from the upper left, and each word by its mark, over the
/// knob or under it. One that would be on another word, or on the knob, goes further out until
/// it is not, and a line leads to it if that is far.
/// </summary>
internal sealed class DialPlan
{
    public const double Wide = 92;       // the rail's
    public const double Knob = 28;       // the radii of the knob, of the well it sits in, and of the marks round it
    public const double Well = 32;
    public const double MarkFrom = 35;
    public const double MarkTo = 41;

    public DialPlan(IReadOnlyList<Size> words)
    {
        int count = words.Count;
        double step = Math.Min(120, 360.0 / Math.Max(1, count));
        Angles = Enumerable.Range(0, count).Select(i => count == 1 ? 0 : i * step - step / 2).ToArray();

        var placed = new Rect[count];
        var done = new List<Rect>();
        for (int i = 0; i < count; i++)
        {
            Point mark = At(default, Angles[i], MarkTo + 2);
            double left = Math.Clamp(mark.X - words[i].Width / 2, -Wide / 2, Math.Max(-Wide / 2, Wide / 2 - words[i].Width));
            bool over = mark.Y <= 0;
            var word = new Rect(new Point(left, over ? mark.Y - words[i].Height : mark.Y), words[i]);
            while (OnKnob(word) || done.Any(other => Rect.Inflate(other, 3, 0).IntersectsWith(word)))
            {
                word.Offset(0, over ? -1 : 1);
            }
            placed[i] = word;
            done.Add(word);
        }

        // Two that are beside each other stand on one line, the outer one's.
        for (int i = 0; i < count; i++)
        {
            bool over = placed[i].Bottom <= 0;
            IEnumerable<double> beside = placed.Where(other => other.Bottom <= 0 == over && other.Top < placed[i].Bottom && other.Bottom > placed[i].Top).Select(other => other.Top);
            placed[i].Y = over ? beside.Min() : beside.Max();
        }

        double top = placed.Select(word => word.Top).Append(-MarkTo).Min();
        Centre = new Point(Wide / 2, Math.Ceiling(-top));
        Height = Centre.Y + Math.Ceiling(placed.Select(word => word.Bottom).Append(Well + 4).Max());
        Words = placed.Select(word => new Rect(word.X + Centre.X, word.Y + Centre.Y, word.Width, word.Height)).ToArray();
    }

    /// <summary>Degrees from straight up, clockwise.</summary>
    public IReadOnlyList<double> Angles { get; }

    public IReadOnlyList<Rect> Words { get; }

    public Point Centre { get; }

    public double Height { get; }

    public static Point At(Point centre, double angle, double radius) =>
        new(centre.X + Math.Sin(angle * Math.PI / 180) * radius, centre.Y - Math.Cos(angle * Math.PI / 180) * radius);

    /// <summary>The angle of a point as seen from the centre, -180 to 180.</summary>
    public double AngleOf(Point at) => Math.Atan2(at.X - Centre.X, Centre.Y - at.Y) * 180 / Math.PI;

    /// <summary>The position nearest to an angle, of those that may be used; -1 if none may.</summary>
    public int Nearest(double angle, Func<int, bool> may) =>
        Enumerable.Range(0, Angles.Count).Where(may).OrderBy(i => Math.Abs(Short(Angles[i] - angle))).DefaultIfEmpty(-1).First();

    /// <summary>A turn by the short way round, -180 to 180.</summary>
    public static double Short(double turn) => turn - 360 * Math.Round(turn / 360);

    private static bool OnKnob(Rect word)
    {
        double x = Math.Clamp(0, word.Left, word.Right);
        double y = Math.Clamp(0, word.Top, word.Bottom);
        return x * x + y * y < (MarkTo - 3) * (MarkTo - 3);
    }
}

/// <summary>
/// The mode, as a rotary switch in the metal: one worn knob, and a position for every mode the
/// engine has. The page keys over it are caps; this turns, so that neither is taken for the other.
///
/// The knob stands at the mode the engine is in, and follows when something else changes it. A
/// mode that does not work now has its word dimmed and says why, and the knob goes past it.
/// The words are the items of a list, which is what the keyboard and a screen reader meet.
/// </summary>
internal sealed class ModeSwitch : Canvas
{
    private const double TurnSeconds = 0.16;    // from one position to another, however far
    private const double AfterPick = 0.3;       // seconds until the engine's own word on the mode is in

    private static readonly Brush Chosen = Theme.Solid("#ffcf8a");
    private static readonly Brush ChosenAndStuck = Theme.Solid("#b08a58");
    private static readonly Brush Plain = Theme.Solid("#8f9795");
    private static readonly Brush Over = Theme.Solid("#d2eef3");
    private static readonly Brush Unusable = Theme.Solid("#5d6462");

    private readonly Action<string> picked;
    private readonly ListBox list = new() { Width = DialPlan.Wide };
    private readonly Dial dial = new();
    private IReadOnlyList<ModeView> modes = [];
    private DialPlan plan = new([]);
    private int on;

    // The knob's own movement.
    private double angle;
    private double from;
    private double turned = 1;
    private int heading = -1;

    // A hand on it.
    private bool pressed;
    private bool dragged;
    private double grip;
    private Point pressedAt;
    private int asked = -1;
    private double askedFor;

    public ModeSwitch(Action<string> picked)
    {
        this.picked = picked;
        Width = DialPlan.Wide;
        Background = Brushes.Transparent;
        list.SetResourceReference(StyleProperty, "Dial");
        list.Named("Mode");
        list.SelectionChanged += (_, _) =>
        {
            // From a screen reader; the mouse and the keyboard are answered below.
            if (list.SelectedIndex >= 0 && !Parts.IsBeingSet(list))
            {
                Pick(list.SelectedIndex);
            }
        };
        list.PreviewKeyDown += OnKey;
        Children.Add(dial);
        Children.Add(list);
    }

    /// <summary>Where the knob points, in degrees from straight up.</summary>
    public double Angle => angle;

    /// <summary>Where each word is, and the knob's middle.</summary>
    public DialPlan Plan => plan;

    /// <summary>What there is to choose and what is on. Cheap when nothing has changed.</summary>
    public void Show(IReadOnlyList<ModeView> now, string mode)
    {
        bool first = modes.Count == 0;
        int was = on;
        on = Math.Max(0, now.ToList().FindIndex(m => m.Id == mode));
        if (!now.SequenceEqual(modes))
        {
            bool same = now.Select(m => m.Name).SequenceEqual(modes.Select(m => m.Name));
            modes = now;
            if (!same)
            {
                Lay();
            }
            for (int i = 0; i < modes.Count; i++)
            {
                var word = (ListBoxItem)list.Items[i];
                string? problem = modes[i].Problem;
                word.IsEnabled = problem is null;
                word.ToolTip = problem is null ? null : Parts.Text(problem, wrap: true);
                word.Named(problem is null ? modes[i].Name : $"{modes[i].Name}, not available: {problem}");
            }
            // With nowhere to turn to, the knob says why as well.
            string? stuck = modes.Where((m, i) => i != on).All(m => m.Problem is not null) ? modes.FirstOrDefault(m => m.Problem is not null)?.Problem : null;
            dial.ToolTip = stuck is null ? null : Parts.Text(stuck, wrap: true);
            Colour();
        }
        else if (was != on)
        {
            Colour();
        }
        list.Set(on);
        if (first && plan.Angles.Count > 0)
        {
            angle = plan.Angles[on];
            heading = on;
            dial.Turn(angle);
        }
    }

    /// <summary>Moves the knob on by one frame.</summary>
    public void Step(double seconds)
    {
        if (plan.Angles.Count == 0 || dragged)
        {
            return;
        }
        askedFor -= seconds;
        int to = askedFor > 0 && asked >= 0 && asked < plan.Angles.Count ? asked : on;
        if (to != heading)
        {
            heading = to;
            from = angle;
            turned = 0;
        }
        if (turned >= 1)
        {
            return;
        }
        turned = SystemParameters.ClientAreaAnimation ? Math.Min(1, turned + seconds / TurnSeconds) : 1;
        double eased = 1 - (1 - turned) * (1 - turned);
        angle = from + DialPlan.Short(plan.Angles[to] - from) * eased;
        if (turned >= 1)
        {
            angle = plan.Angles[to];
        }
        dial.Turn(angle);
    }

    // ---- Choosing -------------------------------------------------------------------

    private bool May(int position) => modes[position].Problem is null;

    private void Pick(int position)
    {
        if (position >= 0 && position < modes.Count && position != on && May(position))
        {
            picked(modes[position].Id);
        }
    }

    /// <summary>The next position the knob can stand at; none there is where it stands.</summary>
    private int Next(int step, bool round)
    {
        for (int i = 1; i < modes.Count; i++)
        {
            int at = on + i * step;
            if (!round && (at < 0 || at >= modes.Count))
            {
                break;
            }
            at = (at % modes.Count + modes.Count) % modes.Count;
            if (May(at))
            {
                return at;
            }
        }
        return on;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        int to = e.Key switch
        {
            Key.Left or Key.Up => Next(-1, round: false),
            Key.Right or Key.Down => Next(1, round: false),
            Key.Space or Key.Enter => Next(1, round: true),
            Key.Home => Enumerable.Range(0, modes.Count).FirstOrDefault(May, on),
            Key.End => Enumerable.Range(0, modes.Count).LastOrDefault(May, on),
            _ => -1,
        };
        if (to < 0)
        {
            return;
        }
        e.Handled = true;
        Pick(to);
        ((ListBoxItem)list.Items[to]).Focus();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        e.Handled = true;
        Pick(Next(e.Delta < 0 ? 1 : -1, round: true));
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true; // the list would choose by itself, and the pointer waits for the engine
        Press(e.GetPosition(this));
        if (pressed)
        {
            CaptureMouse();
        }
        ((ListBoxItem)list.Items[on]).Focus();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Point at = e.GetPosition(this);
        Drag(at);
        Cursor = pressed || Hits(at) ? Cursors.Hand : null;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        Release();
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        pressed = false; // taken away in the middle of a turn: the knob goes back
        dragged = false;
        heading = -1;
    }

    /// <summary>A press: on a word or by its mark it goes there; on the knob it is the start of a turn or of a click.</summary>
    public void Press(Point at)
    {
        if (OnKnob(at))
        {
            pressed = true;
            dragged = false;
            pressedAt = at;
            grip = plan.AngleOf(at) - angle;
        }
        else
        {
            Pick(PositionAt(at));
        }
    }

    public void Drag(Point at)
    {
        if (!pressed || !dragged && (at - pressedAt).Length < 5)
        {
            return;
        }
        dragged = true;
        angle = plan.AngleOf(at) - grip;
        dial.Turn(angle);
    }

    public void Release()
    {
        if (!pressed)
        {
            return;
        }
        pressed = false;
        if (!dragged)
        {
            Pick(Next(1, round: true));
            return;
        }
        dragged = false;
        heading = -1;
        asked = plan.Nearest(angle, i => May(i) || i == on);
        askedFor = AfterPick;
        Pick(asked);
    }

    private bool OnKnob(Point at) => (at - plan.Centre).Length <= DialPlan.Knob + 2;

    private bool Hits(Point at) => OnKnob(at) || PositionAt(at) is int position && position >= 0 && May(position);

    /// <summary>The position whose word or mark is at a point, or -1.</summary>
    private int PositionAt(Point at)
    {
        for (int i = 0; i < plan.Words.Count; i++)
        {
            if (plan.Words[i].Contains(at) || (at - DialPlan.At(plan.Centre, plan.Angles[i], (DialPlan.MarkFrom + DialPlan.MarkTo) / 2)).Length < 8)
            {
                return i;
            }
        }
        return -1;
    }

    // ---- Layout ---------------------------------------------------------------------

    private void Lay()
    {
        list.Items.Clear();
        var sizes = new List<Size>();
        foreach (ModeView mode in modes)
        {
            var word = new ListBoxItem { Content = mode.Name.ToUpper(CultureInfo.CurrentCulture) };
            ToolTipService.SetShowOnDisabled(word, true);
            word.MouseEnter += (_, _) => Colour();
            word.MouseLeave += (_, _) => Colour();
            list.Items.Add(word);
            var text = new FormattedText(
                (string)word.Content, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(Theme.Read, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), Dial.Letters, Brushes.White, 1);
            sizes.Add(new Size(Math.Ceiling(text.Width), Math.Ceiling(text.Height)));
        }
        plan = new DialPlan(sizes);
        Height = list.Height = dial.Height = plan.Height;
        dial.Width = DialPlan.Wide;
        for (int i = 0; i < modes.Count; i++)
        {
            var word = (ListBoxItem)list.Items[i];
            SetLeft(word, plan.Words[i].Left);
            SetTop(word, plan.Words[i].Top);
            (word.Width, word.Height) = (plan.Words[i].Width, plan.Words[i].Height);
        }
        heading = -1;
    }

    private void Colour()
    {
        for (int i = 0; i < modes.Count; i++)
        {
            var word = (ListBoxItem)list.Items[i];
            word.Foreground = i == on ? May(i) ? Chosen : ChosenAndStuck : !May(i) ? Unusable : word.IsMouseOver ? Over : Plain;
        }
        dial.Mark(plan, on, May);
    }
}

/// <summary>The drawn part of the switch: the well, the marks and the lines to the words, and the knob. The light on it stays where it is as it turns.</summary>
internal sealed class Dial : FrameworkElement
{
    /// <summary>The words are as large as the page keys'.</summary>
    public const double Letters = 12.5;

    private static readonly Brush Seat = Theme.Solid("#030404");
    private static readonly Brush Skirt = Paint.Down("#8b897c", "#4a4a43", "#23241f");
    private static readonly Brush Face = Paint.Down("#a8a696", "#7d7c70", "#57564d");
    private static readonly Pen Edge = Paint.Line("#73fffff5", 1.2);
    private static readonly Pen Foot = Paint.Line("#8c000000", 1.6);
    private static readonly Pen Cut = Paint.Line("#050606", 2.4);
    private static readonly Pen CutEdge = Paint.Line("#38bec8c8", 0.8);
    private static readonly Pen Lead = Paint.Line("#667a807e", 1);
    private static readonly Pen LeadDim = Paint.Line("#334f5654", 1);
    private static readonly Pen LeadLit = Paint.Line("#b3ffb03c", 1);
    private static readonly Pen Lit = Paint.Line("#ffc873", 2.6);
    private static readonly Pen LitWide = Paint.Line("#66ffa028", 7);
    private static readonly Brush Bulb = Glow();
    private static readonly Pen Groove = Paint.Line("#1a1712", 6);
    private static readonly Pen Pointer = Paint.Line("#ffb548", 3);
    private static readonly Pen Notch = Paint.Line("#8c14140f", 1.7);
    private static readonly Pen NotchEdge = Paint.Line("#40fffff0", 0.7);

    private readonly DrawingVisual still = new();
    private readonly DrawingVisual marks = new();
    private readonly DrawingVisual under = new();
    private readonly DrawingVisual turning = new();
    private readonly RotateTransform turn = new();
    private readonly VisualCollection layers;
    private Point centre;

    public Dial()
    {
        layers = new VisualCollection(this) { marks, still, under, turning };
        turning.Transform = turn;
        Loaded += (_, _) => Keep();
    }

    protected override int VisualChildrenCount => layers.Count;

    protected override Visual GetVisualChild(int index) => layers[index];

    public void Turn(double angle) => turn.Angle = angle;

    /// <summary>The marks, with the one that is on lit. A new layout draws the knob again too.</summary>
    public void Mark(DialPlan plan, int on, Func<int, bool> may)
    {
        if (plan.Centre != centre)
        {
            centre = plan.Centre;
            (turn.CenterX, turn.CenterY) = (centre.X, centre.Y);
            DrawKnob();
        }
        using DrawingContext drawing = marks.RenderOpen();
        for (int i = 0; i < plan.Angles.Count; i++)
        {
            Point inner = DialPlan.At(centre, plan.Angles[i], DialPlan.MarkFrom);
            Point outer = DialPlan.At(centre, plan.Angles[i], DialPlan.MarkTo);
            Rect word = plan.Words[i];
            bool over = word.Bottom <= centre.Y;
            var end = new Point(Math.Clamp(outer.X, word.Left + 5, word.Right - 5), over ? word.Bottom : word.Top);
            if (Math.Abs(end.Y - outer.Y) > 18)
            {
                drawing.DrawLine(i == on ? LeadLit : may(i) ? Lead : LeadDim, outer, end);
            }
            if (i == on)
            {
                Point middle = inner + (outer - inner) / 2;
                drawing.DrawEllipse(Bulb, null, middle, 24, 24);
                drawing.DrawLine(LitWide, inner, outer);
                drawing.DrawLine(Lit, inner, outer);
            }
            else
            {
                drawing.DrawLine(Cut, inner, outer);
                drawing.DrawLine(CutEdge, inner + new Vector(1.6, 0.6), outer + new Vector(1.6, 0.6));
            }
        }
    }

    protected override void OnRender(DrawingContext drawing) =>
        drawing.DrawEllipse(Brushes.Transparent, null, centre, DialPlan.Well, DialPlan.Well); // for its tool tip

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Keep();
    }

    private static RadialGradientBrush Glow()
    {
        var brush = new RadialGradientBrush(Paint.Of("#8cffa546"), Paint.Of("#00ff8c32"));
        brush.Freeze();
        return brush;
    }

    private void Keep()
    {
        foreach (DrawingVisual part in new[] { still, under, marks })
        {
            part.CacheMode = new BitmapCache(VisualTreeHelper.GetDpi(this).DpiScaleX) { EnableClearType = false };
        }
    }

    private void DrawKnob()
    {
        const double r = DialPlan.Knob;
        using (DrawingContext drawing = still.RenderOpen())
        {
            drawing.DrawEllipse(Seat, null, centre, DialPlan.Well, DialPlan.Well);
            drawing.DrawEllipse(null, Paint.Line(Color.FromArgb(56, 190, 200, 200), 1), centre + new Vector(0, 0.8), DialPlan.Well, DialPlan.Well);
            drawing.DrawEllipse(Skirt, null, centre, r, r);
        }
        using (DrawingContext drawing = under.RenderOpen())
        {
            // The face, lit from above like the caps. It is turned metal, so its light lies in two fans.
            drawing.DrawEllipse(Theme.Solid("#000000", 0.45), null, centre + new Vector(0, 1.8), r - 5, r - 5);
            drawing.DrawEllipse(Face, null, centre, r - 6, r - 6);
            for (int i = 0; i < 90; i++)
            {
                double at = i * 4;
                double shine = Math.Pow(Math.Cos((at + 35) * Math.PI / 180), 6);
                drawing.DrawLine(Paint.Line(Color.FromArgb((byte)(12 + 58 * shine), 255, 252, 235), 1.2), centre, DialPlan.At(centre, at, r - 7));
            }
            drawing.DrawEllipse(null, Edge, centre + new Vector(0, 0.6), r - 6.4, r - 6.4);
            drawing.DrawEllipse(null, Foot, centre + new Vector(0, -0.6), r - 5.4, r - 5.4);
        }
        using (DrawingContext drawing = turning.RenderOpen())
        {
            // What goes round with it: the grip cut in its skirt, its scratches, and the pointer.
            for (int i = 0; i < 30; i++)
            {
                double at = i * 12 + 6;
                drawing.DrawLine(Notch, DialPlan.At(centre, at, r - 4.2), DialPlan.At(centre, at, r - 0.4));
                drawing.DrawLine(NotchEdge, DialPlan.At(centre, at + 3.2, r - 4.2), DialPlan.At(centre, at + 3.2, r - 0.6));
            }
            var random = new Random(11);
            for (int i = 0; i < 16; i++)
            {
                Point start = DialPlan.At(centre, random.NextDouble() * 360, Math.Sqrt(random.NextDouble()) * (r - 12));
                double lean = random.NextDouble() * Math.PI;
                double length = 3 + random.NextDouble() * 8;
                Color colour = random.NextDouble() < 0.7 ? Color.FromArgb((byte)(40 + random.Next(80)), 36, 30, 20) : Color.FromArgb((byte)random.Next(90), 255, 250, 235);
                Point end = start + new Vector(Math.Cos(lean) * length, Math.Sin(lean) * length);
                if ((end - centre).Length < r - 7)
                {
                    drawing.DrawLine(Paint.Line(colour, 0.7), start, end);
                }
            }
            for (int i = 0; i < 120; i++)
            {
                Point speck = DialPlan.At(centre, random.NextDouble() * 360, Math.Sqrt(random.NextDouble()) * (r - 7));
                drawing.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)random.Next(60), 30, 24, 16)), null, new Rect(speck, new Size(1, 1)));
            }
            drawing.DrawLine(Groove, DialPlan.At(centre, 0, 5), DialPlan.At(centre, 0, r - 1));
            drawing.DrawLine(Pointer, DialPlan.At(centre, 0, 6), DialPlan.At(centre, 0, r - 2.5));
        }
        InvalidateVisual();
    }
}
