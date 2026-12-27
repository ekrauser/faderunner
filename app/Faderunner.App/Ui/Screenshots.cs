using Faderunner.Core.Loading;
using Faderunner.Core.Protocol;

namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

/// <summary>For --demo --shots: a picture of each page, of the window's own drawing and not of the screen.</summary>
internal static class Screenshots
{
    /// <param name="pretend">The made-up board behind the mock: it is loaded, unplugged and plugged in for the App page's pictures.</param>
    public static async Task Take(ControlWindow window, MockDevice board, SimulatedBoard pretend, string folder, Action done)
    {
        try
        {
            Directory.CreateDirectory(folder);
            window.ShowActivated = false;
            window.Show();
            await Task.Delay(1800);

            // A hand on fader 2, so that the live view shows one.
            board.TouchDown(2);
            board.Move(2, 540);
            foreach (bool dark in new[] { true, false })
            {
                string theme = dark ? "dark" : "light";
                window.UseTheme(dark);
                for (int page = 0; page < window.PageCount; page++)
                {
                    window.GoTo(page);
                    await Task.Delay(window.PageAt(page) is CalibratePage ? 2200 : 700);
                    string name = $"{theme}-{page + 1}-{window.PageAt(page).Title.ToLowerInvariant().Replace(' ', '-')}";
                    Save(window, Path.Combine(folder, name + ".png"), 1);
                    if (page == 0)
                    {
                        Save(window, Path.Combine(folder, name + "-200.png"), 2);
                    }
                    else if (window.PageAt(page).Content is ScrollViewer { ScrollableHeight: > 0 } scroll)
                    {
                        scroll.ScrollToEnd();
                        await Task.Delay(200);
                        Save(window, Path.Combine(folder, name + "-end.png"), 1);
                        scroll.ScrollToTop();
                        await Task.Delay(100);
                    }
                    if (window.PageAt(page) is FadersPage faders && faders.OpenList(4) is FrameworkElement list)
                    {
                        // A list is a window of its own, so it gets a picture of its own.
                        await Task.Delay(400);
                        Save(list, Path.Combine(folder, name + "-list.png"), 1);
                        faders.OpenList(null);
                        faders.Hold("spotify.exe", 1);
                        await Task.Delay(200);
                        Save(window, Path.Combine(folder, name + "-drag.png"), 1);
                        faders.LetGo();
                        await Task.Delay(400);
                        Save(window, Path.Combine(folder, name + "-dropped.png"), 1);
                        faders.Hold("spotify.exe", 2); // and back
                        faders.LetGo();
                    }
                    if (window.PageAt(page) is LightsPage lights)
                    {
                        lights.Choose(LedMode.BlinkSlow, LedMode.Pulse);
                        await Task.Delay(400);
                        Save(window, Path.Combine(folder, name + "-patterns.png"), 1);
                        lights.Choose(LedMode.On, LedMode.Off);
                    }
                    if (window.PageAt(page) is HomePage home)
                    {
                        // The states the made-up house never gets into, in the words the real connection uses.
                        (string, HomeStatus)[] states =
                        [
                            ("refused", new HomeStatus(HomeState.Refused, "The broker refused the login \"faderunner\": wrong name or password.")),
                            ("lost", new HomeStatus(HomeState.Waiting, "The broker's certificate was not accepted: it ran out on 2027-02-09. Nothing was sent to it. Trying again in 60 s.")),
                            ("not-set-up", new HomeStatus(HomeState.NotSetUp, "No broker is set.")),
                        ];
                        foreach ((string word, HomeStatus status) in states)
                        {
                            home.Pretend = status;
                            await Task.Delay(200);
                            Save(window, Path.Combine(folder, $"{name}-{word}.png"), 1);
                        }
                        home.Pretend = null;
                    }
                    if (window.PageAt(page) is CalibratePage calibrate)
                    {
                        calibrate.Ask(1);
                        await Task.Delay(300);
                        Save(window, Path.Combine(folder, name + "-ask.png"), 1);
                        calibrate.Ask(null);
                    }
                }
            }
            window.UseTheme(true);
            (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
            for (int page = 0; page < window.PageCount; page++)
            {
                window.GoTo(page);
                await Task.Delay(window.PageAt(page) is CalibratePage ? 2200 : 500);
                Save(window, Path.Combine(folder, $"smallest-{page + 1}.png"), 1);
            }
            board.TouchUp(2);
            (window.Width, window.Height) = (1200, 800);
            await Dragged(window, folder);
            await Midi(window, board, folder);
            await Firmware(window, board, pretend, folder);
        }
        catch (Exception ex)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "failed.txt"), ex.ToString());
        }
        finally
        {
            done();
        }
    }

    /// <summary>
    /// The live page with its first fader dragged down, taken hold of where its edge is seen,
    /// and a moment after it was let go: the edge is to be where the mouse is.
    /// </summary>
    private static async Task Dragged(ControlWindow window, string folder)
    {
        window.GoTo(0);
        await Task.Delay(700);
        var live = (LivePage)window.PageAt(0);
        var glass = (UIElement)live.Content;
        live.Take(window.TranslatePoint(new Point(197, 219), glass));
        for (int y = 219; y <= 400; y += 10)
        {
            live.Drag(window.TranslatePoint(new Point(197, y), glass));
            await Task.Delay(33);
        }
        live.Drag(window.TranslatePoint(new Point(197, 400), glass));
        await Task.Delay(200);
        Save(window, Path.Combine(folder, "dark-1-live-dragged.png"), 1);
        live.LetGo();
        await Task.Delay(900);
        Save(window, Path.Combine(folder, "dark-1-live-let-go.png"), 1);

        // The mute square of the first fader, found by pressing about where it is seen.
        Rect seen = Rect.Empty;
        for (double y = 560; y < 700; y += 2)
        {
            for (double x = 120; x < 330; x += 2)
            {
                if (live.IsButton(window.TranslatePoint(new Point(x, y), glass)))
                {
                    seen.Union(new Point(x, y));
                }
            }
        }
        File.WriteAllText(Path.Combine(folder, "mute-square.txt"), seen.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var middle = window.TranslatePoint(new Point(seen.X + seen.Width / 2, seen.Y + seen.Height / 2), glass);
        live.Press(middle);
        await Task.Delay(700);
        Save(window, Path.Combine(folder, "dark-1-live-muted.png"), 1);
        live.Press(middle);
        await Task.Delay(700);
        Save(window, Path.Combine(folder, "dark-1-live-unmuted.png"), 1);

        // A line taken by its middle, and the rows of two lights: one dragged, one clicked.
        window.GoTo(At<FadersPage>(window));
        await Task.Delay(700);
        var faders = (FadersPage)window.PageAt(At<FadersPage>(window));
        if (!faders.HoldMiddle(1, 2))
        {
            throw new InvalidOperationException("The line of fader 1 was not found at its middle.");
        }
        faders.LetGo();
        await Task.Delay(700);
        Save(window, Path.Combine(folder, "dark-2-faders-by-the-middle.png"), 1);
        window.GoTo(At<HomePage>(window));
        await Task.Delay(700);
        var home = (HomePage)window.PageAt(At<HomePage>(window));
        LightBar couch = home.BarOf("light.loft_couch")!;
        couch.Press(couch.ActualWidth * 0.5);
        for (double share = 0.5; share > 0.3; share -= 0.02)
        {
            couch.Drag(couch.ActualWidth * share);
            await Task.Delay(33);
        }
        couch.Release();
        LightBar bed = home.BarOf("light.loft_bed")!;
        bed.Press(100);
        bed.Release();
        await Task.Delay(1800);
        Save(window, Path.Combine(folder, "dark-5-home-assistant-used.png"), 1);
    }

    private static int At<T>(ControlWindow window)
        where T : Page => Enumerable.Range(0, window.PageCount).First(i => window.PageAt(i) is T);

    /// <summary>
    /// The two MIDI modes against the made-up music program, worked by a hand on the made-up
    /// board: a strip moved, one muted, the next four tracks; and two controls moved, one
    /// button on.
    /// </summary>
    private static async Task Midi(ControlWindow window, MockDevice board, string folder)
    {
        async Task Shot(string name, int wait = 900)
        {
            await Task.Delay(wait);
            Save(window, Path.Combine(folder, name + ".png"), 1);
        }
        async Task Press(int channel, int milliseconds = 80)
        {
            board.ButtonDown(channel);
            await Task.Delay(milliseconds);
            board.ButtonUp(channel);
        }
        ModeSwitch modes = window.Switch;
        Point Word(int i) => new(modes.Plan.Words[i].X + 6, modes.Plan.Words[i].Y + 6);
        Point Knob(double angle) => DialPlan.At(modes.Plan.Centre, angle, 18);
        async Task Expect(int position)
        {
            await Task.Delay(500);
            if (Math.Abs(modes.Angle - modes.Plan.Angles[position]) > 0.01)
            {
                throw new InvalidOperationException($"The mode switch stands at {modes.Angle:0} degrees and not at position {position}.");
            }
        }
        window.GoTo(0);
        await Expect(0);
        modes.Press(Word(1)); // a word
        await Expect(1);
        SaveSwitch(window, Path.Combine(folder, "switch-2-daw.png"));
        modes.Press(Knob(0)); // a click on the knob: on, and on again round to the first
        modes.Release();
        await Expect(2);
        SaveSwitch(window, Path.Combine(folder, "switch-3-controls.png"));
        modes.Press(Knob(0));
        modes.Release();
        await Expect(0);
        SaveSwitch(window, Path.Combine(folder, "switch-1-mixer.png"));
        modes.Press(Knob(-60)); // taken by its pointer and turned most of the way to the second
        modes.Drag(Knob(-20));
        modes.Drag(Knob(25));
        await Task.Delay(100);
        SaveSwitch(window, Path.Combine(folder, "switch-in-hand.png"));
        modes.Release();
        await Expect(1);
        await Shot("midi-daw-live", 1000);
        board.TouchDown(2);
        board.Move(2, 860);
        await Press(3);
        await Shot("midi-daw-worked");
        board.TouchUp(2);
        await Press(ProtocolConstants.MasterChannel);
        await Shot("midi-daw-next-four", 1500);
        window.GoTo(At<MidiPage>(window));
        await Shot("midi-daw-page");
        window.GoTo(At<FadersPage>(window));
        await Shot("midi-daw-faders-page");
        await Press(ProtocolConstants.MasterChannel, 900);

        modes.Press(Word(2));
        await Expect(2);
        foreach ((int channel, int level) in new[] { (1, 590), (0, 250) })
        {
            board.TouchDown(channel);
            board.Move(channel, level);
            board.TouchUp(channel);
        }
        await Press(1);
        await Press(4);
        window.GoTo(0);
        await Shot("midi-controls-live", 1500);
        window.GoTo(At<MidiPage>(window));
        await Shot("midi-controls-page");
        (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
        await Shot("midi-smallest-controls", 700);
        (window.Width, window.Height) = (1200, 800);
        modes.Press(Word(0));
        await Expect(0);
    }

    /// <summary>
    /// The App page through a firmware load, on the made-up board. The offer itself is in
    /// the page's own picture above; here are a load part way, a load done, a load cut by
    /// the cable, the board then found in its loader, and a board that speaks another
    /// protocol.
    /// </summary>
    private static async Task Firmware(ControlWindow window, MockDevice board, SimulatedBoard pretend, string folder)
    {
        int page = At<AppPage>(window);
        var app = (AppPage)window.PageAt(page);
        string name = Path.Combine(folder, $"dark-{page + 1}-app-");
        window.GoTo(page);
        await Task.Delay(700);

        int sent = pretend.Loader.LinesSent;
        app.PressUpdate();
        await Until(() => pretend.Loader.LinesSent - sent > 110);
        await Task.Delay(100);
        Save(window, name + "loading.png", 1);
        await Until(() => pretend.Running == AppParts.DemoCarriedFirmware && board.Linked);
        await Task.Delay(1200);
        Save(window, name + "updated.png", 1);

        // The older firmware again, and this time the cable comes out part way.
        await Put(pretend, board, AppParts.DemoImage(carried: false));
        await Task.Delay(1500);
        sent = pretend.Loader.LinesSent;
        app.PressUpdate();
        await Until(() => pretend.Loader.LinesSent - sent > 90);
        pretend.Unplug();
        await Task.Delay(1000);
        Save(window, name + "cut.png", 1);
        window.GoTo(At<MidiPage>(window));
        await Task.Delay(500);
        Save(window, Path.Combine(folder, "midi-no-board-page.png"), 1);
        window.GoTo(page);
        await Task.Delay(300);
        pretend.PlugIn();
        await Until(() => pretend.LoaderThere);
        await Task.Delay(3800);
        Save(window, name + "in-loader.png", 1);

        // The older firmware once more, speaking the protocol before this app's.
        pretend.Speaks = version => version == AppParts.DemoBoardFirmware ? ProtocolConstants.Version - 1 : ProtocolConstants.Version;
        await Put(pretend, board, AppParts.DemoImage(carried: false), linked: false);
        window.GoTo(0);
        await Task.Delay(300);
        window.GoTo(At<MidiPage>(window));
        await Task.Delay(1500);
        Save(window, Path.Combine(folder, "midi-no-port-page.png"), 1);
        SaveSwitch(window, Path.Combine(folder, "switch-not-available.png"));
        window.GoTo(page);
        await Task.Delay(2500);
        Save(window, name + "protocol.png", 1);
    }

    /// <summary>Unplugs the made-up board, puts an image in its flash and plugs it in.</summary>
    private static async Task Put(SimulatedBoard pretend, MockDevice board, byte[] image, bool linked = true)
    {
        pretend.Unplug();
        Array.Fill(pretend.Loader.Flash, (byte)0xFF);
        image.CopyTo(pretend.Loader.Flash, 0);
        pretend.PlugIn();
        await Until(() => pretend.FirmwareThere && (!linked || board.Linked));
    }

    private static async Task Until(Func<bool> there)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!there())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(30))
            {
                throw new TimeoutException("The made-up board did not get where the pictures needed it.");
            }
            await Task.Delay(50);
        }
    }

    /// <summary>The mode switch and the metal round it, large.</summary>
    private static void SaveSwitch(ControlWindow window, string path)
    {
        const double Scale = 4;
        FrameworkElement all = window.Everything;
        var picture = new RenderTargetBitmap((int)(all.ActualWidth * Scale), (int)(all.ActualHeight * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        picture.Render(all);
        Rect at = window.Switch.TransformToAncestor(all).TransformBounds(new Rect(window.Switch.RenderSize));
        at.Inflate(10, 14);
        at.Intersect(new Rect(1, 1, all.ActualWidth - 2, all.ActualHeight - 2));
        var cut = new Int32Rect((int)(at.X * Scale), (int)(at.Y * Scale), (int)(at.Width * Scale), (int)(at.Height * Scale));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new CroppedBitmap(picture, cut)));
        using FileStream file = File.Create(path);
        encoder.Save(file);
    }

    private static void Save(ControlWindow window, string path, double scale) => Save(window.Everything, path, scale);

    private static void Save(FrameworkElement all, string path, double scale)
    {
        // At least as fine as the screen the window was laid out for, or its lines fall between pixels.
        scale = Math.Max(scale, VisualTreeHelper.GetDpi(all).DpiScaleX);
        var picture = new RenderTargetBitmap(
            (int)(all.ActualWidth * scale), (int)(all.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(all);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using FileStream file = File.Create(path);
        encoder.Save(file);
    }
}
