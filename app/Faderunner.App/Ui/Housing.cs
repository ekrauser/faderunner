namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Media;

/// <summary>The metal the tube is set in: worn, screwed down, and lit a little by the glass. It fills the window.</summary>
internal sealed class Housing : Still
{
    private static readonly Brush Metal = Paint.Down("#2b2f30", "#1d2021", "#181a1b", "#141617", "#0c0d0e");
    private static readonly Brush Lip = Paint.Down("#050606", "#0c0e0e", "#1d2122", "#4b5151");
    private static readonly Brush Well = Theme.Solid("#070808");

    /// <summary>What is left of the metal on each side of the glass.</summary>
    public static readonly Thickness Around = new(28, 52, 126, 44);

    protected override void Draw(Size size)
    {
        var all = new Rect(size);
        var random = new Random(5);
        var glass = new Rect(Around.Left, Around.Top, Math.Max(0, size.Width - Around.Left - Around.Right), Math.Max(0, size.Height - Around.Top - Around.Bottom));
        Layer(drawing =>
        {
            drawing.DrawRectangle(Metal, null, all);
            var light = new RadialGradientBrush(Color.FromArgb(46, 150, 175, 185), Color.FromArgb(0, 150, 175, 185));
            drawing.DrawEllipse(light, null, new Point(size.Width * 0.25, -60), 900, 700);
            drawing.DrawRectangle((Brush)FindResource("Grain"), null, all);
            for (int i = 0; i < 170; i++)
            {
                double turn = (random.NextDouble() - 0.5) * 0.8;
                double length = Math.Pow(random.NextDouble(), 2) * 90;
                var from = new Point(random.NextDouble() * size.Width, random.NextDouble() * size.Height);
                Color colour = random.NextDouble() < 0.6 ? Color.FromArgb((byte)random.Next(24), 200, 205, 200) : Color.FromArgb((byte)random.Next(76), 0, 0, 0);
                drawing.DrawLine(Paint.Line(colour, 0.7), from, new Point(from.X + Math.Cos(turn) * length, from.Y + Math.Sin(turn) * length));
            }
        });
        Layer(drawing => drawing.DrawRoundedRectangle(Brushes.Black, null, Rect.Inflate(glass, 15, 15), 47, 47), 24, 0.8);
        Layer(drawing =>
        {
            drawing.DrawRoundedRectangle(Lip, null, Rect.Inflate(glass, 13, 13), 45, 45);
            drawing.DrawRoundedRectangle(Well, null, Rect.Inflate(glass, 10, 10), 42, 42);
        });
        Layer(drawing => drawing.DrawRoundedRectangle(null, Paint.Line("#36e6e2", 7), Rect.Inflate(glass, 3, 3), 37, 37), 14, 0.42);
        Layer(drawing =>
        {
            foreach (Point at in new Point[] { new(14, 14), new(14, 44), new(size.Width - 14, 44), new(14, size.Height - 14), new(size.Width - 14, size.Height - 14) })
            {
                Screw(drawing, at, random.NextDouble() * 3);
            }
        });
    }

    private static void Screw(DrawingContext drawing, Point at, double turn)
    {
        drawing.DrawEllipse(Paint.Down("#0a0b0b", "#565c5c"), null, at, 7, 7);
        drawing.DrawEllipse(Paint.Down("#565c5c", "#1a1c1d"), null, at, 5.4, 5.4);
        var slot = new Vector(4 * Math.Cos(turn), 4 * Math.Sin(turn));
        drawing.DrawLine(Paint.Line("#070808", 1.6), at - slot, at + slot);
    }
}

/// <summary>Slots cut in the metal, as many as there is room for.</summary>
internal sealed class Louvres : Still
{
    /// <summary>Leaning side by side, or lying over each other.</summary>
    public bool Leaning { get; init; }

    protected override void Draw(Size size) => Layer(drawing =>
    {
        Pen cut = Paint.Line("#060707", Leaning ? 3 : 4);
        Pen edge = Paint.Line("#2ea0aaaa", 0.8);
        if (Leaning)
        {
            for (double x = 8; x < size.Width - 2; x += 7)
            {
                drawing.DrawLine(cut, new Point(x, 0), new Point(x - 6, size.Height));
                drawing.DrawLine(edge, new Point(x + 2, 0), new Point(x - 4, size.Height));
            }
            return;
        }
        int slots = (int)Math.Min(9, (size.Height - 24) / 9);
        for (int i = 0; i < slots; i++)
        {
            double y = Math.Round((size.Height - (slots - 1) * 9) / 2) + i * 9;
            drawing.DrawLine(cut, new Point(0, y), new Point(size.Width, y));
            drawing.DrawLine(edge, new Point(0, y + 3), new Point(size.Width, y + 3));
        }
    });
}

/// <summary>A moulded cap with a bulb behind it, worn at its edges. No two are worn alike. The label is under it, on the metal.</summary>
internal sealed class KeyCap : FrameworkElement
{
    public const double Wide = 48;
    public const double High = 36;

    public static readonly DependencyProperty IsLitProperty = DependencyProperty.Register(
        nameof(IsLit), typeof(bool), typeof(KeyCap), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsOverProperty = DependencyProperty.Register(
        nameof(IsOver), typeof(bool), typeof(KeyCap), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush Seat = Theme.Solid("#030404");
    private static readonly Brush Plain = Paint.Down("#a8a696", "#6b6a5f");
    private static readonly Brush Under = Paint.Down("#c3c1b0", "#838274");
    private static readonly Brush Warm = Paint.Down("#f0b468", "#c4762c");
    private static readonly Pen Top = Paint.Line("#73fffff5", 1.4);
    private static readonly Pen Foot = Paint.Line("#73000000", 2.4);

    private static int made;
    private readonly int seed = ++made * 31;

    public KeyCap()
    {
        Width = Wide;
        Height = High;
        Loaded += (_, _) => Keep();
    }

    public bool IsLit
    {
        get => (bool)GetValue(IsLitProperty);
        set => SetValue(IsLitProperty, value);
    }

    public bool IsOver
    {
        get => (bool)GetValue(IsOverProperty);
        set => SetValue(IsOverProperty, value);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Keep();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var random = new Random(seed);
        var box = new Rect(0, 0, Wide, High);
        var middle = new Point(Wide * 0.48, High * 0.54);
        drawing.DrawRoundedRectangle(Seat, null, new Rect(-4, -4, Wide + 8, High + 9), 5, 5);
        drawing.DrawLine(Paint.Line("#38bec8c8", 1), new Point(-2, High + 5), new Point(Wide + 2, High + 5));
        if (IsLit)
        {
            drawing.DrawEllipse(Glow("#80ffa546", "#00ff8c32"), null, middle, 58, 50);
        }
        drawing.PushClip(new RectangleGeometry(box, 3, 3));
        drawing.DrawRectangle(IsLit ? Warm : IsOver ? Under : Plain, null, box);
        if (IsLit)
        {
            drawing.DrawEllipse(Glow("#fffffae1", "#d9ffe2a0", "#00ffbe64"), null, middle, 30, 26);
        }
        for (int i = 0; i < 220; i++)
        {
            Color speck = random.NextDouble() < 0.6 ? Color.FromArgb((byte)random.Next(36), 30, 24, 16) : Color.FromArgb((byte)random.Next(36), 255, 250, 235);
            drawing.DrawRectangle(new SolidColorBrush(speck), null, new Rect(random.NextDouble() * Wide, random.NextDouble() * High, 1, 1));
        }
        for (int i = 0; i < 5; i++)
        {
            var from = new Point(random.NextDouble() * Wide, random.NextDouble() * High);
            double turn = random.NextDouble() - 0.5;
            drawing.DrawLine(
                Paint.Line(Color.FromArgb((byte)random.Next(85), 40, 32, 22), 0.7), from,
                new Point(from.X + Math.Cos(turn) * 14, from.Y + Math.Sin(turn) * 14));
        }
        drawing.DrawEllipse(Glow("#7823180e", "#0023180e"), null, box.BottomRight, 34, 26);
        drawing.DrawLine(Top, new Point(1, High - 2), new Point(1, 1));
        drawing.DrawLine(Top, new Point(1, 1), new Point(Wide - 2, 1));
        drawing.DrawLine(Foot, new Point(Wide - 0.6, 1), new Point(Wide - 0.6, High));
        drawing.DrawLine(Foot, new Point(Wide, High - 0.8), new Point(1, High - 0.8));
        drawing.Pop();
    }

    private static RadialGradientBrush Glow(params string[] colours)
    {
        var brush = new RadialGradientBrush();
        for (int i = 0; i < colours.Length; i++)
        {
            brush.GradientStops.Add(new GradientStop(Paint.Of(colours[i]), i / (double)(colours.Length - 1)));
        }
        brush.Freeze();
        return brush;
    }

    private void Keep() => CacheMode = new BitmapCache(VisualTreeHelper.GetDpi(this).DpiScaleX) { EnableClearType = false };
}
