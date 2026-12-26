using System.Reflection;
using Faderunner.Core.Link;
using Faderunner.Core.Loading;

namespace Faderunner.App;

/// <summary>The firmware image the build put into this program (Faderunner.App.csproj), if it put one.</summary>
internal static class CarriedImage
{
    public static CarriedFirmware Read()
    {
        Assembly assembly = typeof(CarriedImage).Assembly;
        byte[]? image = null;
        using (Stream? stream = assembly.GetManifestResourceStream("faderunner.bin"))
        {
            if (stream is not null)
            {
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                image = copy.ToArray();
            }
        }
        string? protocol = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "FirmwareProtocol")?.Value;
        return CarriedFirmware.Read(image, protocol);
    }
}

/// <summary>The real board on this PC's USB, found by its two USB IDs.</summary>
internal sealed class UsbBoard : IBoardUsb
{
    public bool FirmwareThere => SerialDevice.FindPort(SerialDevice.ConsoleInterface) is not null;

    public bool LoaderThere => SerialDevice.FindLoaderPort() is not null;

    public IDevicePort? OpenConsole() => SerialDevice.Open(SerialDevice.ConsoleInterface);

    public IDevicePort? OpenLoader() => SerialDevice.OpenLoader();
}

/// <summary>Everything the App page shows of the board's firmware and of a load. Safe to read on any thread.</summary>
/// <param name="Available">Firmware can be loaded in this run. Not so with the test window's stand-in for the board.</param>
/// <param name="FileName">A firmware file that was chosen, by its name.</param>
/// <param name="File">That file as an image, if it is one.</param>
/// <param name="FileProblem">Why it is not one.</param>
/// <param name="Busy">A load is under way.</param>
/// <param name="Last">How the last load ended, until the next begins or the page is left.</param>
internal sealed record UpdateState(
    bool Available,
    CarriedFirmware Carried,
    BoardSeen Board,
    UpdateOffer Offer,
    string? FileName,
    FirmwareImage? File,
    string? FileProblem,
    bool Busy,
    UpdateProgress? Progress,
    UpdateResult? Last);

/// <summary>
/// Firmware loads from inside the running app, for the control window's App page. It keeps
/// what the page shows, runs a load when the page asks for one, and while a window is
/// showing and the board does not answer, looks once a second for a board that is in its
/// loader. Everything here runs on a thread of its own: a load takes seconds, and a look
/// at USB reads the registry.
/// </summary>
internal sealed class BoardUpdater : IDisposable
{
    /// <summary>
    /// Looks between two questions to a board that stays in its loader. What it holds can
    /// change without its leaving USB: a load from a terminal that is cut off part way.
    /// </summary>
    private const int AskAgainAfter = 5;

    private readonly IBoardUsb? usb;
    private readonly BoardHold hold;
    private readonly Func<bool> watching;
    private readonly Action<string> log;
    private readonly BoardUpdate? update;
    private readonly Worker worker;
    private readonly System.Threading.Timer timer;
    private readonly object gate = new();
    private volatile UpdateState state;
    private int lookQueued;
    private int starting;
    private int loaderSeen;
    private LoaderInfo? loader;
    private string? loaderProblem;

    /// <param name="usb">The board on USB; null where there is none to load.</param>
    /// <param name="watching">True while a window is showing what this finds.</param>
    public BoardUpdater(IBoardUsb? usb, CarriedFirmware carried, BoardHold hold, Func<bool> watching, Action<string> log)
    {
        this.usb = usb;
        this.hold = hold;
        this.watching = watching;
        this.log = log;
        update = usb is null ? null : new BoardUpdate(usb, hold, log);
        state = new UpdateState(
            usb is not null, carried, BoardSeen.Nothing, UpdateOffer.For(BoardSeen.Nothing, carried), null, null, null, false, null, null);
        log(carried.Describe());
        worker = new Worker(log);
        hold.Changed += QueueLook;
        timer = new System.Threading.Timer(_ => QueueLook(), null, 500, 1000);
    }

    public UpdateState State => state;

    /// <summary>Loads the firmware the app carries onto the board.</summary>
    public void LoadCarried()
    {
        if (state.Carried.Image is FirmwareImage image)
        {
            Start(image);
        }
    }

    /// <summary>Loads the file that was chosen.</summary>
    public void LoadFile()
    {
        if (state.File is FirmwareImage image)
        {
            Start(image);
        }
    }

    /// <summary>Takes a file for firmware, or says why it is not. Nothing is loaded.</summary>
    public void Choose(string path) => worker.Post(() =>
    {
        FirmwareImage? image = BoardUpdate.ReadFile(path, out string? problem);
        log(image is not null
            ? $"{path} is firmware {image.Version}, {image.Bytes.Length} bytes."
            : problem ?? string.Empty);
        Change(s => s with { FileName = Path.GetFileName(path), File = image, FileProblem = problem, Last = null });
    });

    public void ForgetFile() => Change(s => s with { FileName = null, File = null, FileProblem = null });

    /// <summary>The page was left: how the last load ended and what was wrong with a file need not be said again.</summary>
    public void Dismiss() => Change(s => s.Busy ? s : s with { Last = null, FileName = s.File is null ? null : s.FileName, FileProblem = null });

    /// <summary>
    /// Ends it when the app does. A load that is under way is seen out first, for a while:
    /// leaving the app is no reason to cut one off, and one that is cut off leaves the
    /// board in its loader.
    /// </summary>
    public void Dispose()
    {
        hold.Changed -= QueueLook;
        timer.Dispose();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (state.Busy && watch.Elapsed < TimeSpan.FromSeconds(20))
        {
            Thread.Sleep(50);
        }
        if (state.Busy)
        {
            log("The app is closing with a firmware load still under way. If it is cut off, the board stays in its loader until a load goes through.");
        }
        worker.Dispose();
    }

    private void Start(FirmwareImage image)
    {
        if (update is null || Interlocked.Exchange(ref starting, 1) != 0)
        {
            return;
        }
        Change(s => s with { Busy = true, Progress = new UpdateProgress(UpdateStep.LettingGo, "Letting go of the board's ports."), Last = null, FileProblem = null });
        worker.Post(() =>
        {
            UpdateResult result;
            try
            {
                log($"Loading firmware {image.Version} onto the board.");
                result = update.Run(image, hold.Answer?.Firmware, progress => Change(s => s with { Progress = progress }));
            }
            catch (Exception ex)
            {
                log("The load ended in an error: " + ex);
                result = new UpdateResult(
                    false, $"The load ended in an error: {ex.Message.TrimEnd('.')}.",
                    "What state the board is in is not known. Unplug it and plug it in again, and see what this page says of it then.");
                hold.TakeBack();
            }
            loaderSeen = 0;
            loader = null;
            loaderProblem = null;
            Change(s => s with
            {
                Busy = false,
                Progress = null,
                Last = result,
                FileName = result.Ok ? null : s.FileName,
                File = result.Ok ? null : s.File,
            });
            Interlocked.Exchange(ref starting, 0);
            Look();
        });
    }

    /// <summary>At most one look waits in the queue: a load holds the thread for seconds.</summary>
    private void QueueLook()
    {
        if (Interlocked.Exchange(ref lookQueued, 1) == 0)
        {
            worker.Post(Look);
        }
    }

    /// <summary>Finds out what there is of the board: its answer to the app, or its loader on USB.</summary>
    private void Look()
    {
        Interlocked.Exchange(ref lookQueued, 0);
        if (state.Busy)
        {
            return;
        }
        BoardSeen seen;
        if (hold.Answer is BoardAnswer answer)
        {
            loaderSeen = 0;
            loader = null;
            loaderProblem = null;
            seen = new BoardSeen(answer);
        }
        else if (usb is null || !watching() || !usb.LoaderThere)
        {
            // With nobody looking nothing is read from USB: a loader is looked for when a window shows.
            loaderSeen = 0;
            loader = null;
            loaderProblem = null;
            seen = BoardSeen.Nothing;
        }
        else
        {
            // Asked on the second look and not the first: a load from a terminal opens the
            // loader's port within a second of its appearing, and is not to find it taken.
            loaderSeen++;
            if (loaderSeen == 2 || (loaderSeen > 2 && (loaderSeen - 2) % AskAgainAfter == 0))
            {
                LoaderInfo? before = loader;
                loader = update!.AskLoader(out loaderProblem);
                if (loader is not null && loader != before)
                {
                    log($"The board is in its loader ({loader.Why}); in flash: "
                        + (loader.Image == "OK" ? $"firmware {loader.Version}" : $"no firmware that checks out ({loader.Image})") + ".");
                }
            }
            seen = new BoardSeen(null, true, loader, loaderProblem);
        }
        Change(s => s.Board == seen ? s : s with { Board = seen, Offer = UpdateOffer.For(seen, s.Carried) });
    }

    private void Change(Func<UpdateState, UpdateState> change)
    {
        lock (gate)
        {
            state = change(state);
        }
    }
}
