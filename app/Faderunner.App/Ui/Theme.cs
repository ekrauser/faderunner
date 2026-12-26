using Microsoft.Win32;

namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

/// <summary>
/// The window is a machine: a tube set in worn metal (Housing, TubeGround, TubeFront). What is
/// written on the glass is pale; what is lit, chosen or held is amber; what is wrong is red.
/// The live view's own colours are with the parts that draw it (GlassStrip, Terrain); here are
/// the colours of everything written or pressed. The control templates in Theme.xaml take
/// their colours from these keys.
/// </summary>
internal static class Theme
{
    private static readonly Uri Fonts = new(System.IO.Packaging.PackUriHelper.UriSchemePack + "://application:,,,/Faderunner;component/Ui/Fonts/");

    /// <summary>The tube's reading letters, all of one width, and a face for the signs they do not have.</summary>
    public static readonly FontFamily Read = new(Fonts, "./#Share Tech Mono, ./#DotGothic16");

    /// <summary>Headings and large numbers, and what is printed on the metal.</summary>
    public static readonly FontFamily Block = new(Fonts, "./#Chakra Petch");

    /// <summary>The grain is a square of this many pixels, repeated.</summary>
    public const int GrainSize = 128;

    /// <summary>Dark or light whatever Windows says; null follows Windows.</summary>
    public static bool? Forced { get; set; }

    /// <summary>Windows' setting for apps.</summary>
    public static bool IsDark => Forced ?? !SystemIsLight();

    /// <param name="dark">Not looked at: the tube is dark whatever Windows is set to.</param>
    public static ResourceDictionary Build(bool dark)
    {
        var d = new ResourceDictionary();
        d["Ground"] = Solid("#04070a");
        d["Tower"] = Solid("#070b10");
        d["Slab"] = Solid("#46c8be", 0.12);
        d["SlabLit"] = Solid("#ffa028", 0.3);
        d["Popup"] = Solid("#081218");
        d["Hover"] = Solid("#143340");
        d["Line"] = Solid("#1d3b46");
        d["Faint"] = Solid("#44707b");
        d["Soft"] = Solid("#9cc4cd");
        d["Text"] = Solid("#d2eef3");
        d["Bright"] = Solid("#f4feff");
        d["Accent"] = Solid(BrandArt.Sun);
        d["AccentText"] = Solid("#ffb548");
        d["OnAccent"] = Solid("#05080b");
        d["Alert"] = Solid("#ff4d38");
        d["Cap"] = Solid("#eefbff");
        d["Unlit"] = Solid("#0e1e25");
        d["LampOn"] = Solid(BrandArt.Ember);
        d["Focus"] = d["Accent"];
        d["CaseInk"] = Solid(BrandArt.Paper);
        d["Gaps"] = Tiled(new GeometryDrawing(Solid("#0d1a22"), null, new RectangleGeometry(new Rect(0, 0, 2, 8))), new Rect(0, 0, 9, 8));
        d["Grain"] = Noise();
        d["ReadFont"] = Read;
        return d;
    }

    public static SolidColorBrush Solid(string colour, double opacity = 1.0)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour)) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }

    private static DrawingBrush Tiled(Drawing drawing, Rect tile)
    {
        var brush = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile,
            Viewport = tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = tile,
            ViewboxUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
        };
        Keep(brush);
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// A pattern is drawn once and kept. Left to itself WPF draws every tile brush again for
    /// every frame it is used in, and with rain over the whole picture that is every frame.
    /// </summary>
    public static void Keep(TileBrush brush)
    {
        RenderOptions.SetCachingHint(brush, CachingHint.Cache);
        RenderOptions.SetCacheInvalidationThresholdMinimum(brush, 0.5);
        RenderOptions.SetCacheInvalidationThresholdMaximum(brush, 2.0);
    }

    /// <summary>Film grain: grey specks, most of them nearly clear. It roughens the metal.</summary>
    private static ImageBrush Noise()
    {
        var random = new Random(7);
        byte[] pixels = new byte[GrainSize * GrainSize * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte grey = (byte)random.Next(256);
            pixels[i] = pixels[i + 1] = pixels[i + 2] = grey;
            pixels[i + 3] = (byte)random.Next(12);
        }
        var picture = BitmapSource.Create(GrainSize, GrainSize, 96, 96, PixelFormats.Bgra32, null, pixels, GrainSize * 4);
        picture.Freeze();
        return new ImageBrush(picture)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, GrainSize, GrainSize),
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
        };
    }

    private static bool SystemIsLight()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is not 0;
    }
}
