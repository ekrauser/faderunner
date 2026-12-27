using Faderunner.Core.Lights;
using Faderunner.Core.Link;
using Faderunner.Core.Loading;
using Faderunner.Core.Midi;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;
using Faderunner.App.Ui;

namespace Faderunner.App;

/// <summary>
/// The whole running app: a tray icon, the audio layer, the engine and the device.
/// The device is the board, on its USB serial port. Started with --test-window it is the
/// mock instead, shown by the test window, and the board is left alone. What is real and
/// what is fake is <see cref="AppParts"/>'s to say.
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly AppLog log;
    private readonly Worker worker;
    private readonly IAudioBackend backend;
    private readonly IMediaSessions media;
    private readonly MockDevice? mock;
    private readonly DeviceLink? board;
    private readonly MixerEngine engine;
    private readonly MidiModes midi;
    private readonly IDisposable? program;
    private readonly HomeAssistantLights lights;
    private readonly IHomeLink home;
    private readonly System.Threading.Timer timer;
    private readonly ControlHub hub;
    private readonly ControlWindow window;
    private readonly NotifyIcon icon;
    private readonly TestWindow? testWindow;
    private readonly Control uiThread = new();
    private int ticks;
    private int tickQueued;

    /// <summary>How often the worker reads the meters and runs the engine's clock: about 30 times a second.</summary>
    private const int TickMs = 33;

    public TrayContext(AppParts parts)
    {
        log = parts.Log;
        log.Write(parts.Starting);
        worker = new Worker(log.Write);
        backend = parts.Audio(worker);
        media = parts.Media(worker);
        IDeviceLink link;
        // A firmware load has the app's own ports to the board let go. The link's and the
        // console's are both opened through the gate; a mock holds none.
        BoardHold hold;
        if (parts.MockBoard)
        {
            link = mock = new MockDevice();
            hold = new BoardHold(null, null, TimeSpan.Zero);
        }
        else
        {
            PortGate gate = parts.Gate ?? new PortGate();
            link = board = new DeviceLink(() => gate.Open(SerialDevice.Open), log.Write);
            hold = new BoardHold(gate, board.Reset, TimeSpan.FromSeconds(5));
        }
        engine = new MixerEngine(backend, link, new SlotAllocator(), log.Write);
        midi = new MidiModes(engine);
        // Home Assistant's lights are sources like the Windows ones, and live on the worker with the engine.
        IHomeLink? way = null;
        lights = new HomeAssistantLights((topic, payload) => way?.Publish(topic, payload), log.Write);
        lights.Added += engine.AddSource;
        home = way = parts.Home(worker, lights);
        hub = new ControlHub(
            parts, worker, engine, midi, lights, home, hold, () => mock is not null ? "Test board" : board?.PortName, () => board?.OpenError);

        // What the board answers HELLO with is kept for the App page as it comes: the
        // engine keeps no firmware name for a board whose protocol it does not speak.
        void Hear(Faderunner.Core.Protocol.Message message)
        {
            if (message is Faderunner.Core.Protocol.DeviceHello hello)
            {
                hold.Heard(new BoardAnswer(hello.ProtocolVersion, hello.Firmware, hello.Channels));
            }
            worker.Post(() => engine.OnDevice(message, DateTimeOffset.UtcNow));
        }

        // Everything below runs on the worker thread, so the engine needs no locks.
        backend.Changed += audioEvent => engine.OnAudio(audioEvent, DateTimeOffset.UtcNow);
        media.Changed += sessions => engine.OnMedia(sessions, DateTimeOffset.UtcNow);
        if (mock is not null)
        {
            mock.Received += Hear;
            mock.LinkReset += () =>
            {
                hold.Lost();
                worker.Post(() =>
                {
                    engine.OnLinkClosed();
                    engine.OnLinkOpened(DateTimeOffset.UtcNow);
                });
            };
            mock.Gone += () =>
            {
                hold.Lost();
                worker.Post(engine.OnLinkClosed);
            };
            mock.Back += () => worker.Post(() => engine.OnLinkOpened(DateTimeOffset.UtcNow));
            if (parts.Pretend is SimulatedBoard pretend)
            {
                // The mock is the firmware of the made-up board: it leaves USB and comes back with it.
                mock.Firmware = pretend.Running ?? string.Empty;
                pretend.FirmwareLeft += mock.Leave;
                pretend.FirmwareStarted += () =>
                {
                    string runs = pretend.Running ?? string.Empty;
                    mock.Return(runs, pretend.Speaks(runs));
                };
            }
        }
        if (board is not null)
        {
            board.Received += Hear;
            board.Opened += () => worker.Post(() => engine.OnLinkOpened(DateTimeOffset.UtcNow));
            board.Closed += () =>
            {
                hold.Lost();
                worker.Post(engine.OnLinkClosed);
            };
        }
        engine.Changed += OnEngineChanged;

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Faderunner", null, (_, _) => window!.Reveal());
        var newVersion = new ToolStripMenuItem("Update", null, (_, _) => window!.Reveal(typeof(AppPage))) { Visible = false };
        menu.Items.Add(newVersion);
        menu.Items.Add(TrayModeMenu.Build(hub));
        if (mock is not null)
        {
            menu.Items.Add("Test faders", null, (_, _) => ShowTestWindow());
        }
        menu.Items.Add("Master fader: output / microphone", null,
            (_, _) => worker.Post(() => engine.ToggleMasterLayer(DateTimeOffset.UtcNow)));
        menu.Items.Add("Open log", null, (_, _) => hub.OpenWithShell(log.FilePath));
        menu.Items.Add("Open config folder", null, (_, _) => OpenConfigFolder());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        icon = new NotifyIcon
        {
            Icon = AppIcons.TrayOffline,
            Text = "Faderunner",
            ContextMenuStrip = menu,
            Visible = true,
        };
        icon.DoubleClick += (_, _) => window!.Reveal();

        window = new ControlWindow(hub);

        // Creating the handle now pins these to the UI thread for BeginInvoke.
        _ = uiThread.Handle;
        if (mock is not null)
        {
            testWindow = new TestWindow(mock);
            _ = testWindow.Handle;
        }

        worker.Post(() =>
        {
            backend.Start();
            if (mock is not null)
            {
                // The mock is always there. The board says when its port opens.
                engine.OnLinkOpened(DateTimeOffset.UtcNow);
            }
        });
        program = mock is null ? null : parts.Program?.Invoke(worker, mock);
        // After the line above, so that the worker hears of the audio first and of the board second.
        board?.Start();
        media.Start();
        home.Start();
        timer = new System.Threading.Timer(_ => QueueTick(), null, 250, TickMs);

        if (parts.ShowTestWindow)
        {
            ShowTestWindow();
        }
        parts.Started(window, mock, ExitThread);

        if (hub.App is AppUpdater updates)
        {
            icon.BalloonTipClicked += (_, _) => window.Reveal(typeof(AppPage));
            updates.Found += release => OnUi(() =>
            {
                string version = release.Version.ToString(3);
                newVersion.Text = "Update to " + version + "…";
                newVersion.Visible = true;
                icon.ShowBalloonTip(10000, "Faderunner " + version + " is there", "Click to see what is new and to update.", ToolTipIcon.None);
            });
            updates.Leave += () => OnUi(ExitThread);
            updates.Start();
            // Said from the window's own thread, after a moment: a version that hangs at its start does not get here.
            var up = new System.Windows.Forms.Timer { Interval = 3000 };
            up.Tick += (_, _) =>
            {
                up.Dispose();
                updates.CameUp();
            };
            up.Start();
        }
    }

    /// <summary>At most one tick waits in the worker's queue, so a slow audio call cannot build a backlog.</summary>
    private void QueueTick()
    {
        if (Interlocked.Exchange(ref tickQueued, 1) == 0)
        {
            worker.Post(Tick);
        }
    }

    private void Tick()
    {
        Interlocked.Exchange(ref tickQueued, 0);
        engine.Tick(DateTimeOffset.UtcNow);
        midi.Tick(DateTimeOffset.UtcNow);
        lights.Tick(DateTimeOffset.UtcNow);
        if (engine.Connected || hub.Watching)
        {
            engine.OnMeters(backend.ReadMeters());
        }
        hub.Publish();
        if (++ticks % (5000 / TickMs) == 0)
        {
            backend.Prune();
        }
    }

    private void OnEngineChanged()
    {
        bool connected = engine.Connected;
        int programs = 0;
        int lit = 0;
        for (int channel = 1; channel < ProtocolConstants.Channels; channel++)
        {
            ChannelSnapshot fader = engine.GetChannel(channel);
            if (fader.Assigned && fader.Kind == SlotKind.Light)
            {
                lit++;
            }
            else if (fader.Assigned)
            {
                programs++;
            }
        }
        string device = mock is not null ? "test device" : "board on " + (board?.PortName ?? "USB");
        string text = connected
            ? $"Faderunner: {device}, {programs} program(s){(lit > 0 ? $", {lit} light(s)" : string.Empty)}{(engine.MasterIsMic ? ", master fader on the microphone" : string.Empty)}"
            : "Faderunner: no device";
        if (connected && engine.Mode != MixerEngine.MixerMode)
        {
            text = $"Faderunner: {device}, {engine.Modes.First(m => m.Id == engine.Mode).Name} mode";
        }
        try
        {
            uiThread.BeginInvoke(() =>
            {
                icon.Icon = connected ? AppIcons.Tray : AppIcons.TrayOffline;
                icon.Text = text;
            });
        }
        catch (InvalidOperationException)
        {
            // Shutting down.
        }
    }

    private void OnUi(Action action)
    {
        try
        {
            uiThread.BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
            // Shutting down.
        }
    }

    private void ShowTestWindow()
    {
        if (testWindow is null)
        {
            return;
        }
        testWindow.Show();
        if (testWindow.WindowState == FormWindowState.Minimized)
        {
            testWindow.WindowState = FormWindowState.Normal;
        }
        testWindow.Activate();
    }

    private void OpenConfigFolder()
    {
        Directory.CreateDirectory(hub.ConfigFolder);
        hub.OpenWithShell(hub.ConfigFolder);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            program?.Dispose();
            window.CloseForGood();
            hub.Dispose();
            home.Dispose();
            engine.Changed -= OnEngineChanged;
            // Before the worker goes: closing the port posts one last piece of work to it.
            board?.Dispose();
            media.Dispose();
            worker.Invoke(backend.Dispose);
            worker.Dispose();
            icon.Visible = false;
            icon.Dispose();
            testWindow?.Dispose();
            uiThread.Dispose();
            log.Write("Stopped.");
        }
        base.Dispose(disposing);
    }
}
