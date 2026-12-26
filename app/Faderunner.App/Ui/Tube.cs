namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

/// <summary>
/// The curve of the tube over a whole picture, in one pass on the graphics card
/// (Shaders/Tube.hlsl). It moves what is seen and not where the mouse is: <see cref="Behind"/> says
/// what is under a point of the glass.
/// </summary>
internal sealed class TubeCurve : ShaderEffect
{
    public static readonly DependencyProperty PictureProperty = RegisterPixelShaderSamplerProperty(nameof(Picture), typeof(TubeCurve), 0);

    public static readonly DependencyProperty BulgeProperty = DependencyProperty.Register(
        nameof(Bulge), typeof(double), typeof(TubeCurve), new PropertyMetadata(0.03, PixelShaderConstantCallback(0)));

    public static readonly DependencyProperty SplitProperty = DependencyProperty.Register(
        nameof(Split), typeof(double), typeof(TubeCurve), new PropertyMetadata(0.0005, PixelShaderConstantCallback(1)));

    private static readonly PixelShader Compiled = new() { UriSource = new Uri("pack://application:,,,/Faderunner;component/Ui/Shaders/Tube.ps") };

    public TubeCurve()
    {
        PixelShader = Compiled;
        UpdateShaderValue(PictureProperty);
        UpdateShaderValue(BulgeProperty);
        UpdateShaderValue(SplitProperty);
    }

    public Brush Picture
    {
        get => (Brush)GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    /// <summary>How far the glass bulges.</summary>
    public double Bulge
    {
        get => (double)GetValue(BulgeProperty);
        set => SetValue(BulgeProperty, value);
    }

    /// <summary>The point of the flat picture that is seen at a point of the glass, as Tube.hlsl works it out.</summary>
    public Point Behind(Point seen, Size size)
    {
        double x = seen.X / size.Width * 2 - 1;
        double y = seen.Y / size.Height * 2 - 1;
        double bent = 1 + Bulge * (0.6 * (x * x + y * y) - 0.45);
        return new Point((x * bent + 1) / 2 * size.Width, (y * bent + 1) / 2 * size.Height);
    }

    /// <summary>How far red and blue part at the corners.</summary>
    public double Split
    {
        get => (double)GetValue(SplitProperty);
        set => SetValue(SplitProperty, value);
    }
}

/// <summary>A part that stands still: it is drawn when its size changes and kept as a picture. It lets every click through.</summary>
internal abstract class Still : FrameworkElement
{
    private readonly VisualCollection layers;

    protected Still()
    {
        layers = new VisualCollection(this);
        IsHitTestVisible = false;
        Loaded += (_, _) => Keep();
    }

    protected override int VisualChildrenCount => layers.Count;

    protected override Visual GetVisualChild(int index) => layers[index];

    protected abstract void Draw(Size size);

    /// <summary>Another layer over the last, out of focus if a radius is given.</summary>
    protected void Layer(Action<DrawingContext> draw, double blur = 0, double opacity = 1)
    {
        var layer = new DrawingVisual { Opacity = opacity };
        if (blur > 0)
        {
            layer.Effect = new BlurEffect { Radius = blur, RenderingBias = RenderingBias.Performance };
        }
        using (DrawingContext drawing = layer.RenderOpen())
        {
            draw(drawing);
        }
        layers.Add(layer);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        layers.Clear();
        if (ActualWidth > 0 && ActualHeight > 0)
        {
            Draw(new Size(ActualWidth, ActualHeight));
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Keep();
    }

    private void Keep() =>
        CacheMode = new BitmapCache(VisualTreeHelper.GetDpi(this).DpiScaleX) { EnableClearType = false, SnapsToDevicePixels = true };
}

/// <summary>What is behind everything on the tube: the glass's own dim light.</summary>
internal sealed class TubeGround : Still
{
    private static readonly Brush Depth = Paint.Down("#063236", "#04201f", "#071410", "#0a120c", "#04282b");
    private static readonly Pen Lattice = Paint.Line("#0a46c8c8", 0.7);

    protected override void Draw(Size size) => Layer(drawing =>
    {
        drawing.DrawRectangle(Depth, null, new Rect(size));
        double lean = size.Height * 0.58;
        for (double x = -lean; x < size.Width + lean; x += 40)
        {
            drawing.DrawLine(Lattice, new Point(x, 0), new Point(x + lean, size.Height));
            drawing.DrawLine(Lattice, new Point(x, 0), new Point(x - lean, size.Height));
        }
    });
}

/// <summary>What is in front of everything on the tube: its lines, the light at its edge, its wear, and the room's light on it.</summary>
internal sealed class TubeFront : Still
{
    public const double Round = 34;

    protected override void Draw(Size size)
    {
        var box = new Rect(size);
        var random = new Random(7);
        Layer(drawing => drawing.DrawRectangle(Paint.Rows("#38000000", 3, 1), null, box));
        foreach ((double wide, double blur, string colour) in new[] { (46.0, 40.0, "#3a36e6e2"), (15.0, 12.0, "#3036e6e2"), (2.5, 2.0, "#706ff5ee") })
        {
            Layer(drawing => drawing.DrawRoundedRectangle(null, Paint.Line(colour, wide), box, Round, Round), blur);
        }
        Layer(drawing =>
        {
            for (int i = 0; i < 24; i++)
            {
                double radius = 20 + random.NextDouble() * 100;
                var smudge = new RadialGradientBrush(Color.FromArgb(56, 1, 10, 11), Color.FromArgb(0, 1, 10, 11));
                drawing.DrawEllipse(smudge, null, new Point(random.NextDouble() * size.Width, random.NextDouble() * size.Height), radius, radius);
            }
            for (int i = 0; i < 180; i++)
            {
                double turn = random.NextDouble() * Math.PI * 2;
                double length = Math.Pow(random.NextDouble(), 2) * 60;
                var from = new Point(random.NextDouble() * size.Width, random.NextDouble() * size.Height);
                drawing.DrawLine(
                    Paint.Line(Color.FromArgb((byte)random.Next(28), 190, 230, 230), 0.6),
                    from, new Point(from.X + Math.Cos(turn) * length, from.Y + Math.Sin(turn) * length));
            }
            for (int i = 0; i < 700; i++)
            {
                double wide = 0.5 + random.NextDouble() * 1.1;
                var speck = new SolidColorBrush(Color.FromArgb((byte)random.Next(42), 190, 230, 230));
                drawing.DrawRectangle(speck, null, new Rect(random.NextDouble() * size.Width, random.NextDouble() * size.Height, wide, wide));
            }
            var shine = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.55, 0.8) };
            shine.GradientStops.Add(new GradientStop(Color.FromArgb(34, 190, 225, 235), 0));
            shine.GradientStops.Add(new GradientStop(Color.FromArgb(9, 190, 225, 235), 0.32));
            shine.GradientStops.Add(new GradientStop(Color.FromArgb(0, 190, 225, 235), 0.33));
            drawing.DrawRectangle(shine, null, box);
        });
    }
}

/// <summary>Brushes and pens by their colours, frozen.</summary>
internal static class Paint
{
    public static Color Of(string colour) => (Color)ColorConverter.ConvertFromString(colour);

    public static Pen Line(string colour, double thickness) => Line(Of(colour), thickness);

    public static Pen Line(Color colour, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(colour), thickness);
        pen.Freeze();
        return pen;
    }

    /// <summary>From the first colour at the top to the last at the foot.</summary>
    public static LinearGradientBrush Down(params string[] colours)
    {
        var stops = new GradientStopCollection();
        for (int i = 0; i < colours.Length; i++)
        {
            stops.Add(new GradientStop(Of(colours[i]), i / (double)(colours.Length - 1)));
        }
        var brush = new LinearGradientBrush(stops, 90);
        brush.Freeze();
        return brush;
    }

    /// <summary>Rows across, so far apart and so high, over any height with one rectangle.</summary>
    public static DrawingBrush Rows(string colour, double apart, double high, double top = 0)
    {
        var tile = new Rect(0, 0, 8, apart);
        var brush = new DrawingBrush(new GeometryDrawing(new SolidColorBrush(Of(colour)), null, new RectangleGeometry(new Rect(0, 0, 8, high))))
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, top, 8, apart),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = tile,
            ViewboxUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
        };
        Theme.Keep(brush);
        brush.Freeze();
        return brush;
    }
}
