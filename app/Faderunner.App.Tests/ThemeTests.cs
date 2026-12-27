using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Faderunner.App.Ui;

namespace Faderunner.App.Tests;

/// <summary>
/// The control window's theme is two dictionaries: the colours, built in Theme.cs, and
/// the controls, in Theme.xaml, which is looked in first. A name in both hides the colour.
/// </summary>
public class ThemeTests
{
    /// <summary>
    /// The outline a control gets when the keyboard reaches it. WPF draws it the first
    /// time Tab is pressed in the window, and an outline it cannot draw ends the app.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheKeyboardFocusOutlineIsDrawnInTheFocusColour(bool dark)
    {
        OnTheWindowsThread(() =>
        {
            ResourceDictionary colours = Theme.Build(dark);
            var host = new Grid { Resources = Both(colours) };
            var button = new Button();
            host.Children.Add(button);
            Lay(host);
            Assert.NotNull(button.FocusVisualStyle);

            // What WPF's own adorner does with that style: a control wearing it, measured.
            var outline = new Control { Style = button.FocusVisualStyle };
            host.Children.Add(outline);
            Lay(host);

            var line = Assert.IsType<Rectangle>(VisualTreeHelper.GetChild(outline, 0));
            Assert.Same(colours["Focus"], line.Stroke);
        });
    }

    [Fact]
    public void NoNameIsBothAColourAndAControlStyle()
    {
        OnTheWindowsThread(() =>
        {
            ResourceDictionary controls = Controls();
            foreach (bool dark in new[] { true, false })
            {
                foreach (object key in Theme.Build(dark).Keys)
                {
                    Assert.False(controls.Contains(key), $"Theme.xaml has its own \"{key}\", which hides the colour of that name.");
                }
            }
        });
    }

    /// <summary>The two dictionaries in the order the control window merges them.</summary>
    internal static ResourceDictionary Both(ResourceDictionary colours)
    {
        var both = new ResourceDictionary();
        both.MergedDictionaries.Add(colours);
        both.MergedDictionaries.Add(Controls());
        return both;
    }

    private static ResourceDictionary Controls() =>
        (ResourceDictionary)Application.LoadComponent(new Uri("/Faderunner;component/Ui/Theme.xaml", UriKind.Relative));

    internal static void Lay(UIElement element)
    {
        element.Measure(new Size(400, 200));
        element.Arrange(new Rect(0, 0, 400, 200));
        element.UpdateLayout();
    }

    /// <summary>WPF's controls are made on a single-threaded apartment, which a test's own thread is not.</summary>
    internal static void OnTheWindowsThread(Action test)
    {
        ExceptionDispatchInfo? failed = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception e)
            {
                failed = ExceptionDispatchInfo.Capture(e);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failed?.Throw();
    }
}
