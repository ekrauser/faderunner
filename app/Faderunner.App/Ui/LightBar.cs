namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

/// <summary>
/// A light's row on the Home Assistant page as something to use: dragged across it is the
/// light's brightness, clicked it turns the light on or off. From the keyboard the arrows dim
/// and Space switches. It draws nothing; the row is drawn behind it.
/// </summary>
internal sealed class LightBar : Slider
{
    private const double Slack = 4;          // a click moves no further than this
    private const double Answer = 1.2;       // seconds until what the light says of the last change is in

    private double pressed;
    private bool down;
    private bool dragging;
    private bool unsent;
    private double waiting;

    public LightBar()
    {
        Maximum = 1000;
        SmallChange = 20;
        LargeChange = 100;
        Height = double.NaN;
        var clear = new FrameworkElementFactory(typeof(Border));
        clear.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        Template = new ControlTemplate(typeof(Slider)) { VisualTree = clear };
        ValueChanged += (_, _) =>
        {
            if (!Parts.IsBeingSet(this))
            {
                unsent = true;
                waiting = Answer;
            }
        };
    }

    /// <summary>The brightness asked for, 0 to 1000. At most once a frame.</summary>
    public event Action<int>? Moved;

    public event Action? Switched;

    /// <summary>It shows what was asked for, and not yet what the light says.</summary>
    public bool Asking => dragging || waiting > 0;

    public void Step(double seconds)
    {
        if (unsent)
        {
            unsent = false;
            Moved?.Invoke((int)Value);
        }
        if (!dragging && waiting > 0)
        {
            waiting -= seconds;
        }
    }

    public void Press(double x) => (pressed, down, dragging) = (x, true, false);

    public void Drag(double x)
    {
        dragging |= down && Math.Abs(x - pressed) > Slack;
        if (dragging && ActualWidth > 0)
        {
            Value = Math.Round(Math.Clamp(x / ActualWidth, 0, 1) * Maximum);
        }
    }

    public void Release()
    {
        bool click = down && !dragging;
        down = dragging = false;
        if (click)
        {
            Switch();
        }
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (CaptureMouse())
        {
            Press(e.GetPosition(this).X);
        }
        e.Handled = true;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        Drag(e.GetPosition(this).X);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        Release();
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        down = dragging = false;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter)
        {
            if (!e.IsRepeat)
            {
                Switch();
            }
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    private void Switch()
    {
        waiting = 0; // what the light says next is the answer to this
        unsent = false;
        Switched?.Invoke();
    }
}
