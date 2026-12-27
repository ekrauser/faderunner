using System.Diagnostics;
using Faderunner.Core.Bench;
using Faderunner.Core.Lights;
using Faderunner.Core.Loading;
using Faderunner.Core.Midi;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;
using Faderunner.Core.Settings;

namespace Faderunner.App;

/// <summary>The settings as they are in force, and how their file is doing.</summary>
internal sealed record SettingsState(AppSettings Settings, string? Problem, string? CommentsKeptIn);

/// <summary>The mode that is on, and all there are.</summary>
internal sealed record ModesState(string Mode, IReadOnlyList<ModeView> Modes);

/// <summary>
/// Between the window and everything else. The window reads the latest snapshot of each part
/// and asks for changes here; the changes are made on the thread each part belongs to, and
/// no call here waits for one.
/// </summary>
internal sealed class ControlHub : IDisposable
{
    private readonly Worker worker;
    private readonly Worker files;
    private readonly MixerEngine engine;
    private readonly MidiModes midi;
    private readonly HomeAssistantLights home;
    private readonly SettingsFile file;
    private readonly AppLog log;
    private readonly IStartupEntry startup;
    private readonly Func<string?> port;
    private readonly Func<string?> openError;
    private volatile MixerSnapshot mixer;
    private volatile ModesState modes;
    private volatile MidiSnapshot midiNow = MidiSnapshot.None;
    private volatile LightsSnapshot lights = LightsSnapshot.None;
    private volatile SettingsState settings;
    private volatile StartupState start = new(false, false, null);
    private volatile ConsoleSnapshot console;
    private volatile bool watching;
    private volatile bool stale = true;
    private volatile bool lightsStale = true;

    /// <param name="hold">The app's hold on the board's ports, which a firmware load has let go.</param>
    /// <param name="port">What the board is connected through, or null.</param>
    /// <param name="openError">Why the board's port could not be opened, or null.</param>
    public ControlHub(
        AppParts parts, Worker worker, MixerEngine engine, MidiModes midi, HomeAssistantLights home, IHomeLink way, BoardHold hold,
        Func<string?> port, Func<string?> openError)
    {
        this.worker = worker;
        this.engine = engine;
        this.midi = midi;
        this.home = home;
        Home = way;
        this.port = port;
        this.openError = openError;
        log = parts.Log;
        startup = parts.Startup;
        file = new SettingsFile(parts.ConfigPath, log.Write);
        // Nothing else runs yet, so this once the file and the engine are used from here.
        engine.Configure(file.Load().ToMixer(), DateTimeOffset.UtcNow);
        midi.Configure(file.Current.Midi);
        way.Configure(file.Current.Home);
        settings = State();
        mixer = engine.Snapshot();
        modes = new ModesState(engine.Mode, engine.Modes);
        engine.Changed += () =>
        {
            stale = true;
            modes = new ModesState(engine.Mode, engine.Modes); // the tray menu shows it, window or no window
        };
        home.Changed += () => lightsStale = true;

        files = new Worker(log.Write);
        Console = new BoardConsole(parts.ConsolePort, log.Write);
        console = Console.Snapshot();
        Console.Changed += () => console = Console.Snapshot();
        Updates = new BoardUpdater(parts.Usb, parts.Carried, hold, () => watching, log.Write);
        App = parts.Updates?.Invoke();
        if (App is not null)
        {
            App.Blocked = () => Updates.State.Busy;
        }
        engine.FaderGiven += (fader, source) => Change(s => s.WithFader(fader, source));
        files.Post(ReadStartup);
    }

    // ---- What there is to show. Safe to read on any thread. -------------------------

    public MixerSnapshot Mixer => mixer;

    /// <summary>The modes. Kept up whether anyone is looking or not.</summary>
    public ModesState Modes => modes;

    /// <summary>What a music program has said, and what the controls have sent.</summary>
    public MidiSnapshot Midi => midiNow;

    /// <summary>Home Assistant's lights, as they were when someone last looked.</summary>
    public LightsSnapshot Lights => lights;

    /// <summary>The way to Home Assistant: how it is doing, and its password.</summary>
    public IHomeLink Home { get; }

    public SettingsState Settings => settings;

    public ConsoleSnapshot ConsoleState => console;

    public StartupState Startup => start;

    public string? Port => port();

    public string? PortProblem => openError();

    public AppLog Log => log;

    public string ConfigPath => file.FilePath;

    public string ConfigFolder => Path.GetDirectoryName(file.FilePath)!;

    public BoardConsole Console { get; }

    /// <summary>The board's firmware beside the firmware this app carries, and loading one onto the other.</summary>
    public BoardUpdater Updates { get; }

    /// <summary>The app's own version and updates, or null where it has none.</summary>
    public AppUpdater? App { get; }

    /// <summary>True while a window is showing. With nobody looking no snapshots are taken.</summary>
    public bool Watching
    {
        get => watching;
        set
        {
            stale = true;
            lightsStale = true;
            watching = value;
        }
    }

    /// <summary>On the worker, once a tick: takes a new snapshot if someone is looking and something is different.</summary>
    public void Publish()
    {
        if (!watching)
        {
            return;
        }
        bool sounding = mixer.Faders.Any(f => f.MeterLeft > 0 || f.MeterRight > 0);
        if (stale || sounding || engine.IsSounding)
        {
            stale = false;
            mixer = engine.Snapshot();
        }
        midiNow = midi.Snapshot();
        if (lightsStale)
        {
            lightsStale = false;
            lights = home.Snapshot();
        }
    }

    // ---- What the window asks for ---------------------------------------------------

    /// <summary>Changes the settings: in force at once, and written to the file.</summary>
    public void Change(Func<AppSettings, AppSettings> change) => files.Post(() =>
    {
        file.Update(change);
        TakeUp();
    });

    public void Reload() => files.Post(() =>
    {
        file.Load();
        TakeUp();
    });

    public void PutOnFader(string key, int fader) =>
        worker.Post(() => engine.PutOnFader(key, fader, DateTimeOffset.UtcNow));

    /// <summary>A fader dragged in the window, 0 to 1000.</summary>
    public void Move(int fader, int level) =>
        worker.Post(() => engine.Move(fader, level, DateTimeOffset.UtcNow));

    /// <summary>A fader's button pressed in the window.</summary>
    public void ToggleMute(int fader) =>
        worker.Post(() => engine.ToggleMute(fader, DateTimeOffset.UtcNow));

    /// <summary>A light set in the window, 0 to 1000, on a fader or not.</summary>
    public void MoveLight(string id, int level) =>
        worker.Post(() => engine.MoveSource(id, level, DateTimeOffset.UtcNow));

    public void ToggleLight(string id) =>
        worker.Post(() => engine.ToggleSource(id, DateTimeOffset.UtcNow));

    /// <summary>Keeps a program on a fader for good, and puts it there now if it is running.</summary>
    public void Pin(string key, int fader)
    {
        Change(s => s.WithPin(key, fader));
        files.Post(() => PutOnFader(key, fader)); // after the change above has reached the engine
    }

    public void SetMasterToMic(bool toMic) => worker.Post(() =>
    {
        if (engine.MasterIsMic != toMic)
        {
            engine.ToggleMasterLayer(DateTimeOffset.UtcNow);
        }
    });

    public void SetMode(string id) => worker.Post(() => engine.SetMode(id, DateTimeOffset.UtcNow));

    /// <summary>In the DAW mode: the four tracks after these, or the four before, as the master's button does.</summary>
    public void StepTracks(bool forward) => worker.Post(() =>
    {
        if (engine.Mode != midi.Daw.Mode.Id)
        {
            return;
        }
        if (forward)
        {
            engine.ToggleMute(ProtocolConstants.MasterChannel, DateTimeOffset.UtcNow);
        }
        else
        {
            engine.HoldButton(ProtocolConstants.MasterChannel, DateTimeOffset.UtcNow);
        }
    });

    public void SetStartup(bool on) => files.Post(() =>
    {
        startup.Write(on);
        ReadStartup();
    });

    public void OpenWithShell(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            log.Write("Could not open " + path + ": " + ex.Message);
        }
    }

    public void Dispose()
    {
        App?.Dispose();
        Updates.Dispose();
        Console.Dispose();
        files.Dispose();
    }

    private void TakeUp()
    {
        settings = State();
        MixerSettings rules = settings.Settings.ToMixer();
        MidiSettings controls = settings.Settings.Midi;
        worker.Post(() =>
        {
            engine.Configure(rules, DateTimeOffset.UtcNow);
            midi.Configure(controls);
        });
        Home.Configure(settings.Settings.Home);
    }

    private void ReadStartup() => start = startup.Read();

    private SettingsState State() => new(file.Current, file.Problem, file.CommentsKeptIn);
}

/// <summary>The tray menu's list of modes.</summary>
internal static class TrayModeMenu
{
    public static ToolStripMenuItem Build(ControlHub hub)
    {
        var menu = new ToolStripMenuItem("Mode");
        // Filled as it opens, from the modes the engine has then. An empty one would not open.
        menu.DropDownItems.Add(string.Empty);
        menu.DropDownOpening += (_, _) =>
        {
            ModesState now = hub.Modes;
            menu.DropDownItems.Clear();
            foreach (ModeView mode in now.Modes)
            {
                menu.DropDownItems.Add(new ToolStripMenuItem(mode.Name, null, (_, _) => hub.SetMode(mode.Id))
                {
                    Text = mode.Problem is null ? mode.Name : $"{mode.Name}: {mode.Problem}",
                    Enabled = mode.Problem is null,
                    Checked = mode.Id == now.Mode,
                });
            }
        };
        return menu;
    }
}
