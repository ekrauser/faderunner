using System.Diagnostics;
using System.Globalization;
using System.Text;
using Faderunner.Core.Link;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Loading;

/// <summary>The board as this PC's USB shows it: as its firmware, as its loader, or not at all.</summary>
public interface IBoardUsb
{
    /// <summary>True while the firmware's console port is on USB.</summary>
    bool FirmwareThere { get; }

    /// <summary>True while the loader's port is on USB.</summary>
    bool LoaderThere { get; }

    /// <summary>Opens the firmware's console port. Null when it is not there; throws when it is and cannot be opened.</summary>
    IDevicePort? OpenConsole();

    /// <summary>The same for the loader's port.</summary>
    IDevicePort? OpenLoader();
}

/// <summary>What the board answered the app's HELLO with.</summary>
public sealed record BoardAnswer(int Protocol, string Firmware, int Channels);

/// <summary>
/// The rest of the app, as a load sees it. The app holds the board's app port all the time
/// and its console port while the calibration page shows, and a load needs both let go.
/// Afterwards the app is what the new firmware has to answer.
/// </summary>
public interface IBoardHost
{
    /// <summary>
    /// Closes the app's own ports to the board and keeps off them. Null once they are
    /// closed; otherwise why they are not, as the end of a sentence.
    /// </summary>
    string? LetGo();

    /// <summary>Lets the app look for the board again.</summary>
    void TakeBack();

    /// <summary>What the board last answered the app with; null while the app has no link to it.</summary>
    BoardAnswer? Answer { get; }
}

/// <summary>
/// The app's hold on the board's ports, through a <see cref="PortGate"/>, and the answer
/// the board last gave over them.
/// </summary>
/// <param name="gate">What the app's ports to the board are opened through; null when the app holds none, as with a made-up board.</param>
/// <param name="close">Tells whatever holds a port through the gate to close it. It need not wait.</param>
/// <param name="patience">How long the ports may take to close.</param>
public sealed class BoardHold(PortGate? gate, Action? close, TimeSpan patience) : IBoardHost
{
    private volatile BoardAnswer? answer;

    /// <summary>The answer is another one, or gone. Raised on whichever thread caused it.</summary>
    public event Action? Changed;

    public BoardAnswer? Answer => answer;

    /// <summary>The board has answered the app's HELLO.</summary>
    public void Heard(BoardAnswer said)
    {
        if (said != answer)
        {
            answer = said;
            Changed?.Invoke();
        }
    }

    /// <summary>The app's port to the board is closed.</summary>
    public void Lost()
    {
        if (answer is not null)
        {
            answer = null;
            Changed?.Invoke();
        }
    }

    public string? LetGo()
    {
        if (gate is null)
        {
            return null;
        }
        if (!gate.Shut(patience, close))
        {
            return "this app could not let go of the board's ports in time. If a calibration is running it is seen out first: wait for it and try again";
        }
        // The port is closed, so what was heard over it is history. Whoever closed it says
        // so too (Lost), but on a thread of its own and perhaps not yet.
        Lost();
        return null;
    }

    public void TakeBack() => gate?.Reopen();
}

public enum UpdateStep
{
    LettingGo,
    AskingFirmware,
    WaitingForLoader,
    Loading,
    Starting,
    Connecting,
}

/// <summary>Where a load stands. <paramref name="Of"/> is 0 except while blocks are going in.</summary>
public sealed record UpdateProgress(UpdateStep Step, string Text, int Done = 0, int Of = 0);

/// <summary>How a load ended.</summary>
/// <param name="Ok">The board runs the image and has answered the app with it.</param>
/// <param name="What">What happened, as a sentence.</param>
/// <param name="Board">What state the board is in now and what to do, as sentences.</param>
public sealed record UpdateResult(bool Ok, string What, string Board);

/// <summary>How long a load waits for each thing.</summary>
public sealed record UpdatePatience
{
    /// <summary>Between two looks at USB.</summary>
    public TimeSpan Poll { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>For the console port to open. A port Windows has just made can refuse its first open.</summary>
    public TimeSpan ConsoleOpen { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>For the firmware to say what it makes of "loader".</summary>
    public TimeSpan ConsoleAnswer { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>For the loader to be on USB after the firmware left.</summary>
    public TimeSpan Loader { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan LoaderOpen { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// For the one question a board found in its loader is asked. The loader's USB ID is a
    /// test ID that another device may carry, and one that keeps sending is not waited on.
    /// </summary>
    public TimeSpan Ask { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>For everything said to the loader in one load. A load takes about five seconds.</summary>
    public TimeSpan Load { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>For the firmware to be on USB when nothing is known to have told the loader to run it.</summary>
    public TimeSpan Untold { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>For the firmware to be on USB after the loader was told to run it.</summary>
    public TimeSpan Firmware { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>For the firmware to answer the app.</summary>
    public TimeSpan Answer { get; init; } = TimeSpan.FromSeconds(15);
}

/// <summary>
/// A firmware load from inside the running app (docs/loader.md, "The PC's side"): the app
/// lets go of the board's ports, the firmware is asked to restart into the loader, the
/// image goes in through <see cref="LoaderClient"/>, the loader is told to run it, and the
/// app takes the board up again. Every way it can end says what state the board is in.
/// It runs on the caller's thread and takes as long as the load does.
/// </summary>
public sealed class BoardUpdate(IBoardUsb usb, IBoardHost host, Action<string>? log = null)
{
    private const string LoaderState = "The board is in its loader, with its motors and button lights off";

    private static readonly Type[] PortGone =
        [typeof(IOException), typeof(UnauthorizedAccessException), typeof(InvalidOperationException), typeof(TimeoutException)];

    public UpdatePatience Patience { get; init; } = new();

    /// <summary>The version of the app's protocol the firmware has to answer with.</summary>
    public int AppProtocol { get; init; } = ProtocolConstants.Version;

    /// <summary>
    /// Reads a firmware file. Null, and why as a sentence, for one that is not firmware for
    /// this board or cannot be read: such a file never gets as far as a board.
    /// </summary>
    public static FirmwareImage? ReadFile(string path, out string? problem)
    {
        problem = null;
        string name = Path.GetFileName(path);
        try
        {
            return FirmwareImage.Parse(File.ReadAllBytes(path));
        }
        catch (FirmwareImageException ex)
        {
            problem = $"{name} is not firmware for this board: {ex.Message}. Nothing was sent.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            problem = $"{name} could not be read: {ex.Message.TrimEnd('.')}. Nothing was sent.";
        }
        return null;
    }

    /// <summary>
    /// Asks a board that is in its loader what it holds: one line out, one back, and the
    /// port is let go again. Null, and why as the end of a sentence, when it could not be
    /// asked.
    /// </summary>
    public LoaderInfo? AskLoader(out string? problem)
    {
        problem = null;
        IDevicePort? port = null;
        try
        {
            port = usb.OpenLoader();
        }
        catch (Exception ex) when (IsPortGone(ex))
        {
            problem = "its port could not be opened (" + ex.Message.TrimEnd('.') + ")";
            return null;
        }
        if (port is null)
        {
            problem = "it has left USB";
            return null;
        }
        try
        {
            return new LoaderClient(new Bounded(port, Patience.Ask, "no answer that fits came"), log) { Attempts = 2 }.Info();
        }
        catch (LoaderException ex)
        {
            problem = ex.Message;
        }
        catch (Exception ex) when (IsPortGone(ex))
        {
            problem = "it did not answer (" + ex.Message.TrimEnd('.') + ")";
        }
        finally
        {
            Close(port);
        }
        return null;
    }

    /// <summary>Loads an image onto the board and waits for the board to answer the app with it.</summary>
    /// <param name="running">What the firmware on the board calls itself, if the app knows.</param>
    public UpdateResult Run(FirmwareImage image, string? running = null, Action<UpdateProgress>? progress = null)
    {
        var total = Stopwatch.StartNew();
        void Tell(UpdateStep step, string text, int done = 0, int of = 0) =>
            progress?.Invoke(new UpdateProgress(step, text, done, of));

        if (running is not null && FirmwareVersion.IsBeforeTheLoader(running))
        {
            // To such firmware "loader" is the chip's own loader, where this cannot follow.
            return Failed(
                $"Nothing was sent: firmware {running} is from before the loader.",
                "The board runs as before. Behind a USB hub, make -C firmware/stm32 recover HUB=1 puts the loader and the firmware on it (docs/firmware.md).");
        }

        Tell(UpdateStep.LettingGo, "Letting go of the board's ports.");
        if (host.LetGo() is string held)
        {
            return Failed($"Nothing was sent: {held}.", "The board is as it was.");
        }
        bool takenBack = false;
        try
        {
            // 1. Into the loader.
            if (usb.LoaderThere)
            {
                Say("The board is in its loader already.");
            }
            else if (!usb.FirmwareThere)
            {
                return Failed(
                    "Nothing was sent: there is no board on USB.",
                    "Plug it in and try again. A board that has never had the loader is loaded with make -C firmware/stm32 recover HUB=1, behind a USB hub (docs/firmware.md).");
            }
            else
            {
                Tell(UpdateStep.AskingFirmware, "Asking the firmware to restart into its loader.");
                Say("Asking the firmware to restart into the loader.");
                string? said = TypeOnConsole("loader", out string? why);
                if (said is null)
                {
                    return Failed(
                        $"Nothing was sent: the board's console port could not be opened ({why}).",
                        "The board runs as before. If a terminal or another program has that port, close it and try again.");
                }
                if (said.Contains("Restarting into the chip's loader", StringComparison.Ordinal))
                {
                    return Failed(
                        "Nothing was loaded: this board's firmware is from before the loader, and has gone into the chip's own loader instead.",
                        "Nothing on the board was changed. Unplug it and plug it in again to have its firmware back. Behind a USB hub, make -C firmware/stm32 recover HUB=1 puts the loader on it (docs/firmware.md).");
                }
                if (said.Contains("not a command", StringComparison.Ordinal))
                {
                    return Failed(
                        "Nothing was sent: the board's firmware does not know the loader command.",
                        "The board runs as before. It is loaded with make -C firmware/stm32 recover HUB=1, behind a USB hub (docs/firmware.md).");
                }
            }
            Tell(UpdateStep.WaitingForLoader, "Waiting for the board to come back as its loader.");
            if (!WaitFor(() => usb.LoaderThere, Patience.Loader))
            {
                return usb.FirmwareThere
                    ? Failed(
                        "Nothing was sent: the firmware was asked for its loader and stayed as it was.",
                        "The board runs as before. Try again.")
                    : Failed(
                        $"Nothing was sent: the board left USB and its loader did not appear within {Seconds(Patience.Loader)}.",
                        "Unplug the board and plug it in again. Its firmware was not touched and starts as before.");
            }

            // 2. The load.
            IDevicePort? port = OpenSoon(usb.OpenLoader, Patience.LoaderOpen, out string? busy);
            if (port is null)
            {
                return Failed(
                    $"Nothing was sent: the loader's port could not be opened ({busy}).",
                    LoaderState + ". This load changed nothing on it. Try again; if another program is loading it, wait for that.");
            }
            var loading = Stopwatch.StartNew();
            // Every block is in flash and was read back there; the loader has checked the
            // whole image; and the loader was told to run it. What a load that ends badly
            // has left depends on these three.
            bool allIn = false;
            bool checkedOut = false;
            bool told = false;
            string? untold = null;
            try
            {
                var client = new LoaderClient(new Bounded(port, Patience.Load, "the load was not over"), log);
                try
                {
                    LoaderInfo info = client.Info();
                    Say($"Loader {info.Loader} on {port.Name}; in flash: "
                        + (info.Image == "OK" ? $"firmware {info.Version}" : $"no firmware that checks out ({info.Image})") + ".");
                    int length = image.Bytes.Length;
                    Tell(UpdateStep.Loading, Sending(image, 0), 0, length);
                    client.Load(image, (done, of) =>
                    {
                        allIn = done == of;
                        Tell(UpdateStep.Loading, Sending(image, done), done, of);
                    });
                    checkedOut = true;
                    Say(string.Create(CultureInfo.InvariantCulture,
                        $"Firmware {image.Version} loaded and checked by the loader in {loading.Elapsed.TotalSeconds:0.0} s. Starting it."));
                    Tell(UpdateStep.Starting, "Loaded and checked. Starting the firmware.");
                    client.Run();
                    told = true;
                }
                catch (LoaderException ex)
                {
                    // Whatever in flash checks out is started: the firmware that was there,
                    // if the load was refused before anything was erased, and the new one
                    // if every block was in and only the end of the load went unanswered.
                    bool whole = checkedOut;
                    try
                    {
                        whole = client.Info().Image == "OK";
                        if (whole)
                        {
                            client.Run();
                            told = true;
                        }
                    }
                    catch (Exception again) when (again is LoaderException || IsPortGone(again))
                    {
                    }
                    if (!whole)
                    {
                        return Failed(
                            $"The load did not go through: {ex.Message}.",
                            LoaderState + ", and starts no firmware that is not whole. Load again: a load starts over from its first block.");
                    }
                    if (!allIn)
                    {
                        return Failed(
                            $"The load did not go through: {ex.Message}.",
                            told ? "The firmware that was on the board is whole and was started again: the board runs as before."
                            : "The firmware that was on the board is whole, and the board went away before it could be told to start it. Unplug the board and plug it in again.");
                    }
                    untold = ex.Message;
                    Say($"Every block is in and the image checks out, though not all went as it should: {ex.Message}.");
                }
                catch (Exception ex) when (IsPortGone(ex) && !allIn)
                {
                    return Failed(
                        $"The load did not go through: the board went away in the middle of it ({ex.Message.TrimEnd('.')}).",
                        "Plug it in again. It starts no firmware that is not whole: if the load had begun, it stays in its loader, with its motors and button lights off, and this page offers the load again.");
                }
                catch (Exception ex) when (IsPortGone(ex))
                {
                    // Every block was in. Whether the board has started it is for USB to say.
                    untold = ex.Message.TrimEnd('.');
                    Say($"Every block is in, and the board went away before the load was over: {untold}.");
                }
            }
            finally
            {
                Close(port);
            }

            // 3. The firmware has to come back. A loader that left and is there again has
            // had the firmware's watchdog end three starts in a row.
            Tell(UpdateStep.Starting, "Waiting for the firmware to be back on USB.");
            bool left = false;
            bool hung = false;
            bool back = WaitFor(
                () =>
                {
                    if (usb.FirmwareThere)
                    {
                        return true;
                    }
                    bool loader = usb.LoaderThere;
                    left |= !loader;
                    hung = left && loader;
                    return hung;
                },
                told ? Patience.Firmware : Patience.Untold);
            if (hung || !back)
            {
                bool inLoader = hung || usb.LoaderThere;
                if (!told && !hung)
                {
                    // Nothing is known to have told the loader to run it.
                    return inLoader
                        ? Failed(
                            $"Every block of firmware {image.Version} is in the board's flash, and the board could not be told to start it ({untold}).",
                            LoaderState + ". Unplug it and plug it in again: it starts the new firmware if that is whole, and stays in its loader if not.")
                        : Failed(
                            $"Every block of firmware {image.Version} is in the board's flash, and the board went away before it was told to start it ({untold}).",
                            "Plug it in again: it starts the new firmware if that is whole, and stays in its loader if not.");
                }
                return inLoader
                    ? Failed(
                        $"Firmware {image.Version} is loaded and checked, and did not stay up: the board is back in its loader.",
                        "Its watchdog ended three starts in a row, most likely. Its motors and button lights are off. Load other firmware.")
                    : Failed(
                        $"Firmware {image.Version} is loaded and checked, and is not on USB after {Seconds(Patience.Firmware)}.",
                        "Unplug the board and plug it in again.");
            }

            // 4. The app takes the board up again.
            double loaded = loading.Elapsed.TotalSeconds;
            takenBack = true;
            host.TakeBack();
            Tell(UpdateStep.Connecting, $"Firmware {image.Version} is on USB. Waiting for it to answer the app.");
            BoardAnswer? answer = null;
            WaitFor(() => (answer = host.Answer) is not null, Patience.Answer);
            if (answer is null)
            {
                // It was on USB a moment ago. Whether it still is says which of three this is.
                return usb.FirmwareThere
                    ? Failed(
                        $"Firmware {image.Version} is loaded and on USB, and has not answered the app within {Seconds(Patience.Answer)}.",
                        "The board runs the new firmware. The app keeps trying; if another program has the board's port, close it.")
                    : usb.LoaderThere
                        ? Failed(
                            $"Firmware {image.Version} is loaded and checked, and did not stay up: the board is back in its loader.",
                            "Its watchdog ended three starts in a row, most likely. Its motors and button lights are off. Load other firmware.")
                        : Failed(
                            $"Firmware {image.Version} is loaded and was on USB, and has left it again without answering the app.",
                            "Unplug the board and plug it in again.");
            }
            if (answer.Firmware != image.Version)
            {
                return Failed(
                    $"The board answers as firmware {answer.Firmware}, not the {image.Version} that was loaded.",
                    "The board is running. Unplug it and plug it in again, and see what this page says of it then.");
            }
            if (answer.Protocol != AppProtocol)
            {
                return Failed(
                    $"Firmware {image.Version} is loaded and running, and it speaks protocol {answer.Protocol} where this app speaks {AppProtocol}.",
                    $"The board is running and this app cannot use it. Load firmware that speaks protocol {AppProtocol}, or use an app that speaks protocol {answer.Protocol}.");
            }
            Say($"The board runs firmware {image.Version} and has answered the app.");
            return new UpdateResult(
                true,
                $"The board runs firmware {image.Version}.",
                string.Create(CultureInfo.InvariantCulture,
                    $"Loaded and started in {loaded:0.0} s, and answering the app {total.Elapsed.TotalSeconds:0.0} s after the click."));
        }
        finally
        {
            if (!takenBack)
            {
                host.TakeBack();
            }
        }
    }

    private static string Sending(FirmwareImage image, int done) =>
        string.Create(CultureInfo.GetCultureInfo("en-US"), $"Loading firmware {image.Version}: {done:N0} of {image.Bytes.Length:N0} bytes.");

    private static string Seconds(TimeSpan time) =>
        string.Create(CultureInfo.InvariantCulture, $"{time.TotalSeconds:0.#} s");

    private static bool IsPortGone(Exception ex) => PortGone.Any(type => type.IsInstanceOfType(ex));

    private UpdateResult Failed(string what, string board)
    {
        Say(what + " " + board);
        return new UpdateResult(false, what, board);
    }

    private void Say(string line) => log?.Invoke(line);

    private bool WaitFor(Func<bool> there, TimeSpan patience)
    {
        var watch = Stopwatch.StartNew();
        while (!there())
        {
            if (watch.Elapsed > patience)
            {
                return false;
            }
            Thread.Sleep(Patience.Poll);
        }
        return true;
    }

    /// <summary>Tries for a while: a port Windows has just made can refuse its first open.</summary>
    private IDevicePort? OpenSoon(Func<IDevicePort?> open, TimeSpan patience, out string? why)
    {
        why = null;
        var watch = Stopwatch.StartNew();
        do
        {
            try
            {
                if (open() is IDevicePort port)
                {
                    return port;
                }
                why = "it is not on USB";
            }
            catch (Exception ex) when (IsPortGone(ex))
            {
                why = ex.Message.TrimEnd('.');
            }
            Thread.Sleep(Patience.Poll);
        }
        while (watch.Elapsed < patience);
        return null;
    }

    /// <summary>
    /// Types a command on the firmware's console and returns what the firmware said to it,
    /// up to the port going away, which is what the board restarting looks like. Null when
    /// the console could not be opened.
    /// </summary>
    private string? TypeOnConsole(string command, out string? why)
    {
        IDevicePort? port = OpenSoon(usb.OpenConsole, Patience.ConsoleOpen, out why);
        if (port is null)
        {
            return null;
        }
        var said = new StringBuilder();
        byte[] buffer = new byte[256];
        try
        {
            port.Write(Encoding.ASCII.GetBytes(command + "\r"));
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < Patience.ConsoleAnswer && !Answered(said.ToString()))
            {
                int count = port.Read(buffer);
                said.Append(Encoding.ASCII.GetString(buffer, 0, count));
            }
        }
        catch (Exception ex) when (IsPortGone(ex))
        {
            // The port dying under the read is what the board leaving looks like.
        }
        finally
        {
            Close(port);
        }
        return said.ToString();
    }

    /// <summary>True once the firmware's answer to a loader command is there to its line's end.</summary>
    private static bool Answered(string said)
    {
        foreach (string start in new[] { "Restarting into", "not a command" })
        {
            int at = said.IndexOf(start, StringComparison.Ordinal);
            if (at >= 0 && said.IndexOf('\n', at) >= 0)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// A port that stops being one after a while, as if its board had gone: for a
    /// conversation that must not outlast its welcome, whatever is on the other end.
    /// </summary>
    /// <param name="what">What had not happened when the time ran out, as the start of a sentence's end.</param>
    private sealed class Bounded(IDevicePort port, TimeSpan limit, string what) : IDevicePort
    {
        private readonly Stopwatch since = Stopwatch.StartNew();

        public string Name => port.Name;

        public int Read(byte[] buffer)
        {
            Check();
            return port.Read(buffer);
        }

        public void Write(byte[] data)
        {
            Check();
            port.Write(data);
        }

        public void Dispose() => port.Dispose();

        private void Check()
        {
            if (since.Elapsed > limit)
            {
                throw new TimeoutException(string.Create(
                    CultureInfo.InvariantCulture, $"{what} on {port.Name} in {limit.TotalSeconds:0.#} s"));
            }
        }
    }

    private static void Close(IDevicePort? port)
    {
        try
        {
            port?.Dispose();
        }
        catch (Exception ex) when (IsPortGone(ex))
        {
            // A port whose board has gone can refuse to close.
        }
    }
}
