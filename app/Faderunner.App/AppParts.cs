using Faderunner.App.Ui;
using Faderunner.Core.Bench;
using Faderunner.Core.Lights;
using Faderunner.Core.Link;
using Faderunner.Core.Loading;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;
using Faderunner.Core.Updates;

namespace Faderunner.App;

/// <summary>What the app is put together from: the real parts, or stand-ins that touch nothing on this PC.</summary>
internal sealed class AppParts
{
    public required AppLog Log { get; init; }

    public required string Starting { get; init; }

    public required string ConfigPath { get; init; }

    public required Func<Worker, IAudioBackend> Audio { get; init; }

    /// <summary>What is playing, for the displays' second lines.</summary>
    public required Func<Worker, IMediaSessions> Media { get; init; }

    public required bool MockBoard { get; init; }

    public bool ShowTestWindow { get; init; }

    /// <summary>Opens the board's console port, or a pretend one.</summary>
    public required Func<IDevicePort?> ConsolePort { get; init; }

    public required IStartupEntry Startup { get; init; }

    /// <summary>
    /// What the app's own ports to the real board are opened through, so that a firmware
    /// load can have them let go. Null where the app holds no real port.
    /// </summary>
    public PortGate? Gate { get; init; }

    /// <summary>The board on USB, for a firmware load; null where there is none to load.</summary>
    public IBoardUsb? Usb { get; init; }

    /// <summary>The firmware this app carries.</summary>
    public CarriedFirmware Carried { get; init; } = CarriedFirmware.None;

    /// <summary>The made-up board behind the mock one, if there is one: it can be loaded, unplugged and plugged in.</summary>
    public SimulatedBoard? Pretend { get; init; }

    /// <summary>The way to Home Assistant's lights.</summary>
    public required Func<Worker, HomeAssistantLights, IHomeLink> Home { get; init; }

    /// <summary>The app's own updates; null where there are none, as in a run beside the real app.</summary>
    public Func<AppUpdater>? Updates { get; init; }

    /// <summary>Runs once everything is up.</summary>
    public Action<ControlWindow, MockDevice?, Action> Started { get; init; } = (_, _, _) => { };

    /// <summary>
    /// The real board, the real Windows audio and what is really playing, with the made-up
    /// house of --demo in place of Home Assistant: --demo-lights. It is the way to see a light
    /// on the board's displays, lever and button before the house has anything to do with it.
    /// Settings and log are in a folder of its own under %TEMP%, so the owner's are not
    /// touched, and fader 1 starts with a light on it. Like a plain start it connects to the
    /// board and changes real volumes.
    /// </summary>
    public static AppParts DemoLights()
    {
        string folder = Path.Combine(Path.GetTempPath(), "Faderunner-demo-lights");
        string config = WithLightOn(folder, fader: 1);
        var log = new AppLog(folder);
        var gate = new PortGate();
        return new AppParts
        {
            Log = log,
            Starting = "Starting on the board, with made-up lights.",
            ConfigPath = config,
            Audio = worker => new CoreAudioBackend(worker, log.Write),
            Media = worker => new WindowsMedia(worker, log.Write),
            MockBoard = false,
            ConsolePort = () => gate.Open(() => SerialDevice.Open(SerialDevice.ConsoleInterface)),
            Startup = new FakeStartup(),
            // The board is the real one, so its firmware can be updated from here as in a plain start.
            Gate = gate,
            Usb = new UsbBoard(),
            Carried = CarriedImage.Read(),
            Home = (worker, lights) => new DemoHome(worker, lights),
            Started = (window, _, _) => window.Reveal(),
        };
    }

    /// <summary>A settings file for a run on made-up lights: if there is none yet, one with a light on a fader.</summary>
    private static string WithLightOn(string folder, int fader)
    {
        string config = Path.Combine(folder, "config.json");
        if (!File.Exists(config))
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(config,
                $"{{\n  \"faders\": {{ \"{fader}\": \"light.loft_couch\" }},\n"
                + "  \"homeAssistant\": { \"broker\": \"broker.example\", \"port\": 8883, \"login\": \"faderunner\" }\n}\n");
        }
        return config;
    }

    private static string RealConfig => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Faderunner", "config.json");

    public static AppParts Real()
    {
        var log = new AppLog();
        var gate = new PortGate();
        return new AppParts
        {
            Log = log,
            Starting = "Starting.",
            ConfigPath = RealConfig,
            Audio = worker => new CoreAudioBackend(worker, log.Write),
            Media = worker => new WindowsMedia(worker, log.Write),
            MockBoard = false,
            ConsolePort = () => gate.Open(() => SerialDevice.Open(SerialDevice.ConsoleInterface)),
            Startup = new RunKey(),
            Gate = gate,
            Usb = new UsbBoard(),
            Carried = CarriedImage.Read(),
            Updates = () => RealUpdates(log),
            Home = (worker, lights) => RealHome(worker, lights, log),
        };
    }

    /// <summary>The broker the settings name, with the password kept beside the log.</summary>
    private static MqttHome RealHome(Worker worker, HomeAssistantLights lights, AppLog log) => new(
        worker, lights, log.Write, new PasswordStore(Path.Combine(Path.GetDirectoryName(log.FilePath)!, "broker-password.bin")));

    /// <summary>GitHub's releases, with the token and the download beside the log.</summary>
    private static AppUpdater RealUpdates(AppLog log)
    {
        string folder = Path.GetDirectoryName(log.FilePath)!;
        return new AppUpdater(
            new GitHubReleases(), new PasswordStore(Path.Combine(folder, "github-token.bin"), "token", "Faderunner: the GitHub token for updates"),
            Installation.OfThisCopy(Path.Combine(folder, "updates")), AppUpdater.StartCopy, log.Write);
    }

    /// <summary>A made-up release to be offered, and none to download.</summary>
    private static AppUpdater DemoUpdates(string folder, AppLog log)
    {
        var token = new PasswordStore(Path.Combine(folder, "github-token.bin"), "token", "Faderunner: the GitHub token for updates");
        token.Write("made up");
        return new AppUpdater(new DemoReleases(), token, new Installation(new Version(1, 0, 41), folder, Path.Combine(folder, "updates"), null), _ => { }, log.Write);
    }

    private sealed class DemoReleases : IReleases
    {
        public Task<AppRelease> Latest(string token, CancellationToken stop) => Task.FromResult(new AppRelease(
            new Version(1, 0, 42), "- A light's fader shows its brightness\n- Firmware 0.4.0: a bulb on the displays",
            new Uri("https://api.github.com/"), 1, string.Empty));

        public Task Download(AppRelease release, string token, string file, Action<long> got, CancellationToken stop) =>
            throw new ReleaseException("This is the demo, and its new version is made up.");
    }

    /// <summary>Real Windows audio and settings, a mock board: --test-window.</summary>
    public static AppParts TestWindow()
    {
        var log = new AppLog();
        SimulatedConsole.Board board = SimulatedConsole.NewBoard();
        return new AppParts
        {
            Log = log,
            Starting = "Starting with the test device.",
            ConfigPath = RealConfig,
            Audio = worker => new CoreAudioBackend(worker, log.Write),
            Media = worker => new WindowsMedia(worker, log.Write),
            MockBoard = true,
            ShowTestWindow = true,
            ConsolePort = () => new SimulatedConsole(board),
            Startup = new RunKey(),
            Carried = CarriedImage.Read(),
            Home = (worker, lights) => RealHome(worker, lights, log),
        };
    }

    /// <summary>What the made-up board runs to begin with, and what the made-up app carries for it.</summary>
    public const string DemoBoardFirmware = "0.3.2";
    public const string DemoCarriedFirmware = "0.4.0";

    /// <summary>
    /// A made-up firmware image of the size of the firmware of that name, so that the
    /// pretend load takes as many blocks as a real one: the one the made-up app carries, or
    /// the one the made-up board runs to begin with.
    /// </summary>
    public static byte[] DemoImage(bool carried) => carried
        ? SimulatedLoader.MakeImage(63752, 32, DemoCarriedFirmware)
        : SimulatedLoader.MakeImage(63680, 31, DemoBoardFirmware);

    /// <summary>
    /// Nothing real: made-up programs, tracks and lights, a mock board, a pretend console,
    /// settings and log in a folder of its own under %TEMP%, and a start-up switch wired to
    /// nothing. The board runs made-up firmware one version behind the made-up firmware the
    /// app carries, and takes a load into pretend flash through a pretend loader. Options:
    /// --light or --dark, --silent for no sound, --hidden to stay in the tray, and
    /// --shots FOLDER to save a picture of every page and stop.
    /// </summary>
    public static AppParts Demo(string[] args)
    {
        string folder = Path.Combine(Path.GetTempPath(), "Faderunner-demo");
        int shots = Array.IndexOf(args, "--shots");
        if (shots >= 0 && Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true); // pictures start from the same settings every time
        }
        string config = WithLightOn(folder, fader: 4);
        var log = new AppLog(folder);
        var board = new SimulatedBoard(DemoImage(carried: false), TimeSpan.FromMilliseconds(600));
        board.Loader.BlockTime = TimeSpan.FromMilliseconds(14);
        if (args.Contains("--light"))
        {
            Theme.Forced = false;
        }
        else if (args.Contains("--dark"))
        {
            Theme.Forced = true;
        }
        return new AppParts
        {
            Log = log,
            Starting = "Starting on made-up audio and a made-up board.",
            ConfigPath = config,
            Audio = worker => new DemoAudio(worker, args.Contains("--silent")),
            Media = worker => new DemoMedia(worker, args.Contains("--silent")),
            MockBoard = true,
            ConsolePort = board.OpenConsole,
            Startup = new FakeStartup(),
            Usb = board,
            Updates = () => DemoUpdates(folder, log),
            Pretend = board,
            Carried = CarriedFirmware.Of(FirmwareImage.Parse(DemoImage(carried: true)), ProtocolConstants.Version),
            Home = (worker, lights) => new DemoHome(worker, lights),
            Started = (window, mock, exit) =>
            {
                if (shots >= 0 && shots + 1 < args.Length)
                {
                    _ = Screenshots.Take(window, mock!, board, args[shots + 1], exit);
                }
                else if (!args.Contains("--hidden"))
                {
                    window.Reveal();
                }
            },
        };
    }
}
