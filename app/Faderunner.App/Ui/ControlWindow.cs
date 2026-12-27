using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Faderunner.Core.Mixing;
using Microsoft.Win32;

namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;

/// <summary>
/// The control window: the live view and the settings, opened from the tray. Closing it only
/// hides it. While it is hidden or minimised nothing in it runs and it asks for nothing.
///
/// It is one machine: a tube set in worn metal, with its keys in a column beside it. Whatever
/// page is in front is on the glass.
///
/// The live page is a new picture in every frame, so nothing in the window may be costly to
/// draw again: what stands still is kept as a picture (the metal, the light in the glass, its
/// wear), and what moves is small.
/// </summary>
internal sealed class ControlWindow : Window
{
    private const double HeaderHeight = 44;

    private readonly ControlHub hub;
    private readonly Page[] pages;
    private readonly NavRail rail;
    private readonly ContentControl front = new() { Focusable = false };
    private readonly Grid sheet;
    private readonly Grid glass = new();
    private readonly DispatcherTimer frames = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Grid root = new();
    private readonly StackPanel modes = new();
    private readonly TextBlock link = Parts.Read(size: 13);
    private readonly TextBlock linkDetail = Parts.Read(size: 13, colour: "Soft");
    private readonly Border linkLamp = new() { Width = 20, Height = 9, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel board;
    private readonly TextBlock title = Parts.Block(size: 26, colour: "Bright");
    private readonly Path zoom = Glyph(string.Empty);
    private double last;
    private bool dark;
    private bool forGood;
    private bool active;
    private int current;
    private MixerSnapshot? modesShown;

    public ControlWindow(ControlHub hub)
    {
        this.hub = hub;

        // The pages, in order. This list is all there is to adding, moving or dropping one.
        pages =
        [
            new LivePage(hub),
            new FadersPage(hub),
            new LightsPage(hub),
            new CalibratePage(hub),
            new HomePage(hub),
            new MidiPage(hub),
            new AppPage(hub),
        ];

        Title = "Faderunner";
        Icon = AppIcons.WindowImage;
        Width = 1200;
        Height = 800;
        MinWidth = 1080;
        MinHeight = 700;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;
        FontFamily = Theme.Read;
        FontSize = 14;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = HeaderHeight - 6,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0, 0, 0, 1), // keeps the shadow
            CornerRadius = default,
            UseAeroCaptionButtons = false,
        });
        Resources.MergedDictionaries.Add(new ResourceDictionary());
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Faderunner;component/Ui/Theme.xaml", UriKind.Relative) });
        dark = Theme.IsDark;
        Resources.MergedDictionaries[0] = Theme.Build(dark);

        // It says to see the App page, so a click on it goes there.
        board = Parts.Across(0, linkLamp, link, linkDetail);
        board.Background = Brushes.Transparent;
        board.MouseLeftButtonDown += (_, _) => GoTo(Array.FindIndex(pages, page => page is AppPage));

        rail = new NavRail(pages.Select(page => page.Title), Bring);
        WindowChrome.SetIsHitTestVisibleInChrome(rail, true);
        sheet = Sheet();
        glass.Margin = Housing.Around;
        glass.Children.Add(new TubeGround());
        glass.Children.Add(pages[0]);
        glass.Children.Add(sheet);
        glass.Children.Add(new TubeFront());
        glass.SizeChanged += (_, _) => glass.Clip = new RectangleGeometry(new Rect(glass.RenderSize), TubeFront.Round, TubeFront.Round);
        root.Coloured(Panel.BackgroundProperty, "Ground");
        root.Children.Add(new Housing());
        root.Children.Add(glass);
        root.Children.Add(Header());
        root.Children.Add(Keys());
        Content = root;
        rail.Selected = 0;

        frames.Tick += (_, _) => Frame();
        IsVisibleChanged += (_, _) => Wake();
        StateChanged += (_, _) =>
        {
            // A maximised window with its own chrome hangs over the screen's edge by its border.
            double over = WindowState == WindowState.Maximized ? SystemParameters.WindowResizeBorderThickness.Left + 4 : 0;
            root.Margin = new Thickness(over);
            zoom.Data = Geometry.Parse(WindowState == WindowState.Maximized ? "M0,3 H8 V11 H0 Z M3,3 V0 H11 V8 H8" : "M0,0 H10 V10 H0 Z");
            Wake();
        };
        SystemEvents.UserPreferenceChanged += OnPreference;
        // The app's message loop is Windows Forms'; without this it swallows the window's keys.
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
    }

    public int PageCount => pages.Length;

    /// <summary>Shows the window, whatever state it was in, and brings it to the front.</summary>
    public void Reveal()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
    }

    /// <summary>Shows the window at the page of this kind.</summary>
    public void Reveal(Type page)
    {
        GoTo(Array.FindIndex(pages, page.IsInstanceOfType));
        Reveal();
    }

    public void GoTo(int page) => rail.Selected = page;

    /// <summary>For --demo --shots: presses a mode's key, if it can be pressed.</summary>
    public void ChooseMode(string id)
    {
        int at = hub.Mixer.Modes.ToList().FindIndex(m => m.Id == id);
        if (modes.Children[0] is ListBox keys && keys.Items[at] is ListBoxItem { IsEnabled: true })
        {
            keys.SelectedIndex = at;
        }
    }

    public Page PageAt(int page) => pages[page];

    public FrameworkElement Everything => root;

    public void UseTheme(bool wanted)
    {
        dark = wanted;
        Resources.MergedDictionaries[0] = Theme.Build(dark);
        foreach (Page page in pages)
        {
            page.Recolour();
        }
        InvalidateDrawings(root);
    }

    /// <summary>Ends it when the app does.</summary>
    public void CloseForGood()
    {
        forGood = true;
        frames.Stop();
        SystemEvents.UserPreferenceChanged -= OnPreference;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!forGood)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        int round = 2; // DWMWCP_ROUND; Windows 10 does not know it and answers with an error
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, sizeof(int));
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Ctrl+1, Ctrl+2 and so on for the pages.
        int page = e.Key - Key.D1;
        if (Keyboard.Modifiers == ModifierKeys.Control && page >= 0 && page < pages.Length)
        {
            GoTo(page);
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    // ---- Layout ---------------------------------------------------------------------

    /// <summary>Along the top of the metal: the name, whether the board is there, the window's buttons.</summary>
    private Grid Header()
    {
        Grid header = Parts.Columns("auto", "auto", "*", "auto", "auto");
        header.Height = HeaderHeight;
        header.VerticalAlignment = VerticalAlignment.Top;
        header.Background = Brushes.Transparent;
        TextBlock name = Parts.Block("F A D E R U N N E R", 15, "CaseInk").Named("Faderunner");
        name.Margin = new Thickness(34, 0, 0, 4);
        header.Children.Add(name.At(0));
        header.Children.Add(new Louvres { Leaning = true, Width = 200, Height = 14, Margin = new Thickness(16, 0, 24, 4) }.At(1));

        link.Margin = new Thickness(11, 0, 0, 0);
        linkDetail.Margin = new Thickness(12, 0, 0, 0);
        linkDetail.MaxWidth = 420;
        board.HorizontalAlignment = HorizontalAlignment.Right;
        board.Margin = new Thickness(0, 0, 18, 4);
        header.Children.Add(board.At(2));

        var buttons = Parts.Across(0,
            Caption("Minimise", Glyph("M0,5 H10"), () => WindowState = WindowState.Minimized),
            Caption("Maximise or restore", zoom, () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized),
            Caption("Close to the tray", Glyph("M0,0 L10,10 M10,0 L0,10"), Close));
        zoom.Data = Geometry.Parse("M0,0 H10 V10 H0 Z");
        buttons.VerticalAlignment = VerticalAlignment.Top;
        header.Children.Add(buttons.At(4));
        return header;
    }

    /// <summary>In the metal beside the glass: the pages, and at the foot the mode.</summary>
    private Grid Keys()
    {
        var keys = new Grid { Width = 92, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 62, 10, 26) };
        keys.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        keys.RowDefinitions.Add(new RowDefinition());
        keys.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        keys.Children.Add(rail.At(0, 0));
        keys.Children.Add(new Louvres { Width = 68 }.At(0, 1));
        keys.Children.Add(modes.At(0, 2));
        return keys;
    }

    /// <summary>What a page other than the live one is on: its name across the top, the page under it.</summary>
    private Grid Sheet()
    {
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        title.Margin = new Thickness(26, 0, 26, 8);
        Border under = Parts.Rule("Faint");
        under.Margin = new Thickness(26, 0, 26, 0);
        var inside = new Grid { Margin = new Thickness(18, 22, 18, 20), MaxWidth = 1120, Visibility = Visibility.Collapsed };
        inside.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inside.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inside.RowDefinitions.Add(new RowDefinition());
        inside.Children.Add(title);
        inside.Children.Add(under.At(0, 1));
        inside.Children.Add(front.At(0, 2));
        return inside;
    }

    private static Button Caption(string name, Path glyph, Action pressed)
    {
        Button button = Parts.Button(string.Empty, pressed).Named(name);
        button.SetResourceReference(StyleProperty, "Caption");
        button.Content = glyph;
        glyph.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = button });
        button.ToolTip = Parts.Text(name, 12);
        button.IsTabStop = false; // Alt+F4 and the system menu do the same from the keyboard
        WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        return button;
    }

    private static Path Glyph(string data) => new()
    {
        Data = data.Length > 0 ? Geometry.Parse(data) : null,
        StrokeThickness = 1.4,
        SnapsToDevicePixels = true,
    };

    // ---- Running --------------------------------------------------------------------

    private void Bring(int index)
    {
        pages[current].Shown(false);
        current = index;
        bool live = index == 0;
        front.Content = live ? null : pages[index];
        pages[0].Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        sheet.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        string name = pages[index].Title;
        title.Set(name.ToUpper(CultureInfo.CurrentCulture));
        AutomationProperties.SetName(title, name);
        pages[index].Frame(0, clock.ElapsedMilliseconds);
        pages[index].Shown(active);
    }

    /// <summary>Starts or stops everything that moves, by whether anyone can see it.</summary>
    private void Wake()
    {
        bool now = IsVisible && WindowState != WindowState.Minimized;
        if (now == active)
        {
            return;
        }
        active = now;
        hub.Watching = now;
        frames.IsEnabled = now;
        last = clock.Elapsed.TotalSeconds;
        pages[current].Shown(now);
    }

    private void Frame()
    {
        double now = clock.Elapsed.TotalSeconds;
        double seconds = Math.Min(now - last, 0.1);
        last = now;
        ShowLink();
        ShowModes();
        pages[current].Frame(seconds, clock.ElapsedMilliseconds);
    }

    private void ShowLink()
    {
        MixerSnapshot mixer = hub.Mixer;
        UpdateState updates = hub.Updates.State;
        string? problem = mixer.DeviceProblem ?? (hub.PortProblem is null ? null : "Its serial port is in use by another program.");
        // A load, and a board that is in its loader, are the App page's to explain.
        bool loading = updates.Busy;
        bool inLoader = !loading && !mixer.Connected && updates.Board.InLoader;
        link.Set(loading ? "LOADING FIRMWARE" : mixer.Connected ? "BOARD CONNECTED" : inLoader ? "BOARD IN ITS LOADER" : problem is null ? "NO BOARD" : "BOARD NOT USABLE");
        linkDetail.Set(
            loading ? "See the App page"
            : mixer.Connected ? $"{hub.Port ?? "USB"}, firmware {mixer.Firmware}"
            : inLoader ? "No firmware is running: see the App page"
            : problem ?? "Waiting for one on USB");
        linkDetail.ToolTip = problem is null ? null : linkDetail.Text; // a long one is cut
        bool leads = loading || inLoader;
        if (WindowChrome.GetIsHitTestVisibleInChrome(board) != leads)
        {
            WindowChrome.SetIsHitTestVisibleInChrome(board, leads); // otherwise the window is dragged by it
            board.Cursor = leads ? Cursors.Hand : null;
        }
        string lamp = loading || mixer.Connected ? "Accent" : inLoader || problem is not null ? "Alert" : "Faint";
        if (!Equals(linkLamp.Tag, lamp))
        {
            linkLamp.Tag = lamp;
            linkLamp.Coloured(Border.BackgroundProperty, lamp);
        }
    }

    private void ShowModes()
    {
        MixerSnapshot mixer = hub.Mixer;
        if (modesShown is not null && modesShown.Mode == mixer.Mode && modesShown.Modes.SequenceEqual(mixer.Modes))
        {
            return;
        }
        modesShown = mixer;
        modes.Children.Clear();
        ListBox pick = Parts.Segments("Mode", mixer.Modes.Select(m => m.Name), i => hub.SetMode(mixer.Modes[i].Id));
        pick.SetResourceReference(StyleProperty, "Caps");
        for (int i = 0; i < mixer.Modes.Count; i++)
        {
            var key = (ListBoxItem)pick.Items[i];
            key.Content = mixer.Modes[i].Name.ToUpper(CultureInfo.CurrentCulture); // a screen reader keeps the name as it is
            if (mixer.Modes[i].Problem is string problem)
            {
                // It cannot be switched to, and says why. The MIDI page says it too, without a pointer over anything.
                key.IsEnabled = false;
                key.ToolTip = Parts.Text(problem, wrap: true);
                key.Named(mixer.Modes[i].Name + ", not available: " + problem);
                ToolTipService.SetShowOnDisabled(key, true);
            }
        }
        pick.Set(mixer.Modes.ToList().FindIndex(m => m.Id == mixer.Mode));
        modes.Children.Add(pick);
    }

    private void OnPreference(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (Theme.IsDark != dark)
                {
                    UseTheme(!dark);
                }
            });
        }
    }

    /// <summary>The drawn parts took their colours when they were drawn.</summary>
    private static void InvalidateDrawings(DependencyObject from)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(from, i);
            if (child is Lamp)
            {
                ((UIElement)child).InvalidateVisual();
            }
            InvalidateDrawings(child);
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
