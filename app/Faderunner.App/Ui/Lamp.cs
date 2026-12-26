using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Media;

/// <summary>A button with a light in it, doing what a pattern says.</summary>
internal sealed class Lamp : FrameworkElement
{
    private double drawn = -1;

    public Lamp()
    {
        Width = 96;
        Height = 96;
    }

    public void Step(LedMode mode, int brightness, long milliseconds)
    {
        double now = Math.Round(LedLook.BrightnessAt(mode, brightness, true, milliseconds) / 100.0, 2);
        if (now != drawn)
        {
            drawn = now;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawing) =>
        DrawButton(drawing, new Point(ActualWidth / 2, ActualHeight / 2), 21, Math.Max(0, drawn), this);

    /// <summary>A button with its light, 0 to 1.</summary>
    private static void DrawButton(DrawingContext drawing, Point centre, double radius, double light, FrameworkElement colours)
    {
        var ember = (SolidColorBrush)colours.FindResource("LampOn");
        if (light > 0)
        {
            Color colour = ember.Color;
            var halo = new RadialGradientBrush(
                Color.FromArgb((byte)(150 * light), colour.R, colour.G, colour.B), Color.FromArgb(0, colour.R, colour.G, colour.B));
            drawing.DrawEllipse(halo, null, centre, radius * 2.4, radius * 2.4);
        }
        drawing.DrawEllipse((Brush)colours.FindResource("Tower"), new Pen((Brush)colours.FindResource("Soft"), 2), centre, radius, radius);
        drawing.DrawEllipse((Brush)colours.FindResource("Unlit"), null, centre, radius - 4.5, radius - 4.5);
        if (light > 0)
        {
            drawing.PushOpacity(light);
            drawing.DrawEllipse(ember, null, centre, radius - 4.5, radius - 4.5);
            drawing.Pop();
        }
    }
}
