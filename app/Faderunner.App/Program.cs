using System.Globalization;
using Faderunner.Core.Link;
using Faderunner.Core.Loading;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;
using Faderunner.Core.Settings;

namespace Faderunner.App;

internal static class Program
{
    /// <summary>
    /// Every argument Main and AppParts.Demo read. Anything else on the command line is
    /// refused before anything starts: add an argument here when one is added there.
    /// </summary>
    private static readonly Argument[] Arguments =
    [
        new("--probe", ArgumentValue.Number),
        new("--selfcheck"),
        new("--console", ArgumentValue.Number),
        new("--flash", ArgumentValue.Text),
        new("--stdio", With: "--flash"),
        new("--image", ArgumentValue.Text),
        new("--carried"),
        new("--chip-loader"),
        new("--device", ArgumentValue.Number),
        new("--demo"),
        new("--shots", ArgumentValue.Text, With: "--demo"),
        new("--light", With: "--demo"),
        new("--dark", With: "--demo"),
        new("--silent", With: "--demo"),
        new("--hidden", With: "--demo"),
        new("--test-window"),
        new("--demo-lights"),
        new(FinishUpdate.Argument, ArgumentValue.Text),
    ];

    /// <summary>The mutex the app holds while it runs, --demo aside.</summary>
    internal const string SingleInstance = "Faderunner.SingleInstance";

    [STAThread]
    private static int Main(string[] args)
    {
        // First, and before the tray app: with no arguments this is the real app on the real board.
        if (CommandLine.Fault(args, Arguments) is string fault)
        {
            return Usage(fault + ". Nothing was started. It takes "
                + string.Join(", ", Arguments.Where(a => a.With is null).Select(a => a.Name))
                + ", or no argument for the tray app.");
        }
        int finish = Array.IndexOf(args, FinishUpdate.Argument);
        if (finish >= 0)
        {
            return finish + 1 < args.Length ? FinishUpdate.Finish(args[finish + 1]) : Usage(FinishUpdate.Argument + " is the app's own, for an update");
        }
        int probe = Array.IndexOf(args, "--probe");
        if (probe >= 0)
        {
            int seconds = probe + 1 < args.Length && int.TryParse(args[probe + 1], out int s) ? s : 10;
            return Probe(seconds);
        }
        if (args.Contains("--selfcheck"))
        {
            return SelfCheck();
        }
        int bench = Array.IndexOf(args, "--console");
        if (bench >= 0)
        {
            int? seconds = bench + 1 < args.Length && int.TryParse(args[bench + 1], out int s) ? s : null;
            return BenchConsole(seconds);
        }
        int flash = Array.IndexOf(args, "--flash");
        if (flash >= 0)
        {
            if (flash + 1 >= args.Length)
            {
                return Usage("--flash needs the firmware file: build/faderunner.bin");
            }
            return args.Contains("--stdio") ? FlashOverStdio(args[flash + 1]) : Flash(args[flash + 1]);
        }
        int image = Array.IndexOf(args, "--image");
        if (image >= 0)
        {
            return image + 1 < args.Length ? Image(args[image + 1]) : Usage("--image needs a firmware file");
        }
        if (args.Contains("--carried"))
        {
            return Carried();
        }
        if (args.Contains("--chip-loader"))
        {
            return ChipLoader();
        }
        int device = Array.IndexOf(args, "--device");
        if (device >= 0)
        {
            int seconds = device + 1 < args.Length && int.TryParse(args[device + 1], out int s) ? s : 10;
            return Device(seconds);
        }

        bool demo = args.Contains("--demo");
        // A run on fake parts touches nothing the real app uses, so the two can run side by side.
        using var single = new Mutex(initiallyOwned: true, demo ? "Faderunner.Demo" : SingleInstance, out bool first);
        if (!first)
        {
            if (args.Length > 0)
            {
                Print("Faderunner is running already, and two cannot share a board. Leave it from its tray menu first.");
            }
            return 0;
        }
        ApplicationConfiguration.Initialize();
        using var tray = new TrayContext(
            demo ? AppParts.Demo(args)
            : args.Contains("--test-window") ? AppParts.TestWindow()
            : args.Contains("--demo-lights") ? AppParts.DemoLights()
            : AppParts.Real());
        Application.Run(tray);
        return 0;
    }

    private static void Print(string line) =>
        Console.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + line);

    /// <summary>
    /// Read-only check of the audio layer: prints what Windows reports for the given
    /// number of seconds, once a second the peak meters as Windows gives them, and the
    /// media sessions with the program each was matched to and the line a display would
    /// show for it. Changes nothing.
    /// </summary>
    private static int Probe(int seconds)
    {
        // A track's name is often not ASCII, and the console's own code page would print it as something else.
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        using var worker = new Worker(Print);
        var backend = new CoreAudioBackend(worker, Print);
        // Which programs have an audio session, to say beside a media session whether a fader could show it.
        var programs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        backend.Changed += audioEvent =>
        {
            switch (audioEvent)
            {
                case AppChanged a:
                    programs.Add(a.Key);
                    break;
                case AppRemoved r:
                    programs.Remove(r.Key);
                    break;
                case AudioReset:
                    programs.Clear();
                    break;
            }
            Print(Describe(audioEvent));
        };
        worker.Invoke(backend.Start);
        using var media = new WindowsMedia(worker, Print);
        media.Read += readings =>
        {
            Print($"media    Windows lists {readings.Count} media session(s).");
            foreach (WindowsMedia.Reading reading in readings)
            {
                foreach (string line in Describe(reading, programs))
                {
                    Print(line);
                }
            }
        };
        media.Start();
        Print($"Listening for {seconds} s. Change a volume in Windows, or start or pause something, to see an event.");
        for (int second = 0; second < seconds; second++)
        {
            Thread.Sleep(TimeSpan.FromSeconds(1));
            IReadOnlyList<string> meters = [];
            double readMs = 0;
            worker.Invoke(() =>
            {
                meters = backend.DescribeMeters();
                // What the tray app does 30 times a second: how long one reading takes.
                var watch = System.Diagnostics.Stopwatch.StartNew();
                const int Readings = 30;
                for (int i = 0; i < Readings; i++)
                {
                    backend.ReadMeters();
                }
                readMs = watch.Elapsed.TotalMilliseconds / Readings;
            });
            foreach (string line in meters)
            {
                Print(line);
            }
            Print(FormattableString.Invariant($"meter    one reading of every meter took {readMs:0.000} ms"));
        }
        media.Dispose();
        worker.Invoke(backend.Dispose);
        Print("Done.");
        return 0;
    }

    /// <summary>
    /// Read-only check of the link to the board: finds its serial port, says HELLO, then
    /// PING once a second for the given number of seconds, and prints what comes back.
    /// It uses the tray app's own link and touches nothing in Windows audio. Returns 0
    /// when the handshake and every PING but the last were answered.
    /// </summary>
    private static int Device(int seconds)
    {
        string id = $"{SerialDevice.VendorId:X4}:{SerialDevice.ProductId:X4}";
        Print($"Looking for the board, USB ID {id}.");
        Print("Console port (for a terminal): " + (SerialDevice.FindPort(SerialDevice.ConsoleInterface) ?? "not found"));

        var gate = new object();
        DeviceHello? hello = null;
        int pings = 0;
        int pongs = 0;
        int opens = 0;

        using var link = new DeviceLink(SerialDevice.Open, Print);
        link.Opened += () =>
        {
            lock (gate)
            {
                opens++;
                hello = null;
            }
            link.Send(new Hello(ProtocolConstants.Version));
        };
        link.Received += message =>
        {
            Print("Board says: " + Codec.Body(message));
            lock (gate)
            {
                switch (message)
                {
                    case DeviceHello h:
                        hello = h;
                        break;
                    case Pong:
                        pongs++;
                        break;
                }
            }
        };
        link.Start();

        for (int second = 0; second < seconds; second++)
        {
            Thread.Sleep(TimeSpan.FromSeconds(1));
            bool linked;
            lock (gate)
            {
                linked = hello is not null;
                if (linked)
                {
                    pings++;
                }
            }
            if (linked)
            {
                link.Send(new Ping());
            }
            else if (link.PortName is not null)
            {
                // No answer yet: say it again, as the tray app does.
                link.Send(new Hello(ProtocolConstants.Version));
            }
        }
        Thread.Sleep(300);

        lock (gate)
        {
            if (opens == 0)
            {
                Print($"FAIL: no board found. Windows has no serial port for USB ID {id} right now.");
                return 1;
            }
            if (hello is null)
            {
                Print("FAIL: the port opened but nothing answered HELLO.");
                return 1;
            }
            bool ok = hello.ProtocolVersion == ProtocolConstants.Version
                && hello.Channels == ProtocolConstants.Channels
                && pongs >= pings - 1
                && pongs > 0
                && opens == 1;
            Print($"Handshake: protocol {hello.ProtocolVersion}, firmware \"{hello.Firmware}\", {hello.Channels} channels.");
            Print($"{pongs} PONG for {pings} PING. The port was opened {opens} time(s).");
            Print(ok ? "PASS" : "FAIL");
            return ok ? 0 : 1;
        }
    }

    private static int Usage(string text)
    {
        Print("FAIL: " + text);
        return 2;
    }

    private static readonly Type[] PortGone =
        [typeof(IOException), typeof(UnauthorizedAccessException), typeof(InvalidOperationException), typeof(TimeoutException)];

    private static bool IsPortGone(Exception ex) => PortGone.Any(type => type.IsInstanceOfType(ex));

    /// <summary>Reads a firmware file, or says why it is not one. Touches no board.</summary>
    private static FirmwareImage? ReadImage(string path)
    {
        try
        {
            FirmwareImage image = FirmwareImage.Parse(File.ReadAllBytes(path));
            Print(FormattableString.Invariant(
                $"{Path.GetFileName(path)}: firmware {image.Version}, {image.Bytes.Length} bytes, built to start at 0x{image.BaseAddress:X8}, CRC-32 {image.Checksum:X8}."));
            return image;
        }
        catch (FirmwareImageException ex)
        {
            Print($"FAIL: {path} is not firmware for this board: {ex.Message}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Print($"FAIL: {path} could not be read: {ex.Message}");
        }
        return null;
    }

    /// <summary>Says what a firmware file is. Touches no board.</summary>
    private static int Image(string path) => ReadImage(path) is null ? 2 : 0;

    /// <summary>
    /// Says what firmware this build carries for the control window's "Update the board",
    /// which is how a build or a published folder is checked. Touches no board. Returns 0
    /// when it carries firmware that speaks this app's protocol.
    /// </summary>
    private static int Carried()
    {
        CarriedFirmware carried = CarriedImage.Read();
        Print(carried.Describe());
        if (carried.Image is null)
        {
            Print("The control window says so on its App page and takes a firmware file instead.");
            Print("To have a build carry one: make -C firmware/stm32, then build the app again.");
            return 1;
        }
        if (carried.Protocol != ProtocolConstants.Version)
        {
            Print($"FAIL: this app speaks protocol {ProtocolConstants.Version}, so the control window does not offer that firmware.");
            return 1;
        }
        return 0;
    }

    /// <summary>Tries for a while: a port Windows has just made can refuse its first open.</summary>
    private static IDevicePort? OpenSoon(Func<IDevicePort?> open, TimeSpan patience, out string? why)
    {
        why = null;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            try
            {
                IDevicePort? port = open();
                if (port is not null)
                {
                    return port;
                }
                why = "it is not on USB";
            }
            catch (Exception ex) when (IsPortGone(ex))
            {
                why = ex.Message;
            }
            Thread.Sleep(250);
        }
        while (watch.Elapsed < patience);
        return null;
    }

    /// <summary>
    /// Types a command on the board's console and returns what the board said in the next
    /// few seconds, up to the port going away, which is what the board restarting looks
    /// like. Null when the console could not be opened.
    /// </summary>
    private static string? TypeOnConsole(string command, TimeSpan listen)
    {
        IDevicePort? port = OpenSoon(() => SerialDevice.Open(SerialDevice.ConsoleInterface), TimeSpan.FromSeconds(3), out string? why);
        if (port is null)
        {
            Print($"FAIL: the board's console port could not be opened ({why}). A --console window has it, perhaps.");
            return null;
        }
        var said = new System.Text.StringBuilder();
        using (port)
        {
            byte[] buffer = new byte[256];
            try
            {
                port.Write(System.Text.Encoding.ASCII.GetBytes(command + "\r"));
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (watch.Elapsed < listen && !Answered(said.ToString()))
                {
                    int count = port.Read(buffer);
                    said.Append(System.Text.Encoding.ASCII.GetString(buffer, 0, count));
                }
            }
            catch (Exception ex) when (IsPortGone(ex))
            {
                // The port dying under the read is what the board leaving looks like.
            }
        }
        return said.ToString();
    }

    /// <summary>True once the board's answer to a loader command is there to its line's end.</summary>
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

    private static bool WaitFor(Func<bool> there, TimeSpan patience)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!there())
        {
            if (watch.Elapsed > patience)
            {
                return false;
            }
            Thread.Sleep(100);
        }
        return true;
    }

    /// <summary>
    /// Loads firmware into the board through its loader (docs/loader.md): asks the running
    /// firmware to restart into the loader, sends the file block by block with each one
    /// acknowledged, has the loader check the whole image, tells it to run, and waits for
    /// the new firmware to be on USB. `make flash` in firmware/stm32 runs this. A file that
    /// is not firmware for this board is refused before the board is touched. Returns 0
    /// when the new firmware is on USB.
    /// </summary>
    private static int Flash(string path)
    {
        var total = System.Diagnostics.Stopwatch.StartNew();
        FirmwareImage? image = ReadImage(path);
        if (image is null)
        {
            Print("Nothing was sent.");
            return 2;
        }

        // 1. Into the loader.
        if (SerialDevice.FindLoaderPort() is not null)
        {
            Print("The board is in its loader already.");
        }
        else if (SerialDevice.FindPort(SerialDevice.ConsoleInterface) is null)
        {
            Print("FAIL: no board on USB. A board with no loader in it yet is loaded with make recover (docs/firmware.md).");
            return 3;
        }
        else
        {
            Print("Asking the firmware to restart into the loader.");
            string? said = TypeOnConsole("loader", TimeSpan.FromSeconds(5));
            if (said is null)
            {
                return 3;
            }
            if (said.Contains("Restarting into the chip's loader", StringComparison.Ordinal))
            {
                Print("FAIL: this board's firmware is from before the loader, and has gone into the chip's own loader instead.");
                Print("      Nothing was changed. Behind a USB hub, make recover puts the loader and the firmware in from there;");
                Print("      or unplug the board and plug it in again to have its old firmware back.");
                return 4;
            }
            if (said.Contains("not a command", StringComparison.Ordinal))
            {
                Print("FAIL: the firmware does not know the loader command. Load it with make recover (docs/firmware.md).");
                return 4;
            }
        }
        if (!WaitFor(() => SerialDevice.FindLoaderPort() is not null, TimeSpan.FromSeconds(30)))
        {
            Print("FAIL: the board left USB and its loader did not appear within 30 s. Unplug it and plug it in again.");
            return 4;
        }

        // 2. The load.
        IDevicePort? port = OpenSoon(SerialDevice.OpenLoader, TimeSpan.FromSeconds(15), out string? why);
        if (port is null)
        {
            Print($"FAIL: the loader's port could not be opened ({why}). The board is still in its loader: run this again.");
            return 5;
        }
        var loading = System.Diagnostics.Stopwatch.StartNew();
        using (port)
        {
            var client = new LoaderClient(port, Print);
            try
            {
                LoaderInfo info = client.Info();
                string there = info.Image == "OK" ? $"firmware {info.Version}" : $"no firmware that checks out ({info.Image})";
                Print($"Loader {info.Loader} on {port.Name}; in flash: {there}.");
                if (info.Why == "HUNG")
                {
                    Print("The loader kept the board: the watchdog ended three starts of that firmware in a row.");
                }
                int tenth = 0;
                client.Load(image, (done, of) =>
                {
                    int now = (int)(10L * done / of);
                    if (now != tenth)
                    {
                        tenth = now;
                        Print($"  {done} of {of} bytes");
                    }
                });
                Print(FormattableString.Invariant(
                    $"Loaded and checked by the loader in {loading.Elapsed.TotalSeconds:0.0} s. Starting the firmware."));
                client.Run();
            }
            catch (LoaderException ex)
            {
                Print($"FAIL: {ex.Message}.");
                // A load that was refused before anything was erased leaves the firmware
                // that was there, and there is no reason to keep the board from running it.
                bool started = false;
                try
                {
                    started = client.Info().Image == "OK" && client.Run();
                }
                catch (Exception again) when (again is LoaderException || IsPortGone(again))
                {
                }
                Print(started
                    ? "      The firmware that was in flash checks out and was started again."
                    : "      The board is in its loader and starts no firmware that is not whole: run this again.");
                return 5;
            }
            catch (Exception ex) when (IsPortGone(ex))
            {
                Print($"FAIL: the board went away in the middle of the load ({ex.Message.TrimEnd('.')}).");
                Print("      It starts no firmware that is not whole. Plug it in and run this again.");
                return 5;
            }
        }

        // 3. The firmware has to come back.
        var back = System.Diagnostics.Stopwatch.StartNew();
        if (!WaitFor(() => SerialDevice.FindPort(SerialDevice.ConsoleInterface) is not null, TimeSpan.FromSeconds(30)))
        {
            Print("FAIL: the image is loaded and the firmware is not on USB after 30 s.");
            return 6;
        }
        Print(FormattableString.Invariant(
            $"Firmware {image.Version} on USB {back.Elapsed.TotalSeconds:0.0} s after the load, {total.Elapsed.TotalSeconds:0.0} s in all."));
        return 0;
    }

    /// <summary>
    /// The load by itself, with a loader on this program's standard input and output in
    /// place of a board's serial port. firmware/stm32's `make test-flash` puts the loader's
    /// own logic there, running on the PC. What a person would read goes to standard error.
    /// </summary>
    private static int FlashOverStdio(string path)
    {
        Console.SetOut(Console.Error);
        FirmwareImage? image = ReadImage(path);
        if (image is null)
        {
            return 2;
        }
        using var port = new StdioPort();
        var client = new LoaderClient(port, Print);
        try
        {
            client.Load(image);
            client.Run();
        }
        catch (LoaderException ex)
        {
            Print($"FAIL: {ex.Message}.");
            return 5;
        }
        catch (IOException ex)
        {
            Print($"FAIL: {ex.Message}");
            return 5;
        }
        Print("Loaded, and told to run.");
        return 0;
    }

    /// <summary>
    /// Sends the board into the chip's own built-in loader, whatever it is running: the
    /// first step of firmware/stm32/recover.py, which then loads the loader and the firmware
    /// together through usbipd and dfu-util. Returns 0 when the board has been told and
    /// has gone; it then comes back as USB ID 0483:df11.
    /// </summary>
    private static int ChipLoader()
    {
        const string Gone = "It comes back as the chip's loader, USB ID 0483:df11.";

        // In our loader: ask it.
        if (SerialDevice.FindLoaderPort() is not null)
        {
            IDevicePort? port = OpenSoon(SerialDevice.OpenLoader, TimeSpan.FromSeconds(5), out string? why);
            if (port is null)
            {
                Print($"FAIL: the loader's port could not be opened ({why}).");
                return 1;
            }
            using (port)
            {
                try
                {
                    new LoaderClient(port, Print).EnterChipLoader();
                }
                catch (LoaderException ex)
                {
                    Print($"FAIL: {ex.Message}.");
                    return 1;
                }
            }
            Print("The loader is restarting the board into the chip's own loader. " + Gone);
            return 0;
        }

        if (SerialDevice.FindPort(SerialDevice.ConsoleInterface) is null)
        {
            Print("FAIL: no board found. If it is already in the chip's loader, there is nothing to do.");
            return 1;
        }

        // Firmware with the loader under it takes "loader chip". Firmware from before
        // the loader says that is no command, and to it the chip's loader is "loader".
        Print("Asking the firmware to restart into the chip's own loader.");
        string? said = TypeOnConsole("loader chip", TimeSpan.FromSeconds(5));
        if (said is null)
        {
            return 1;
        }
        if (said.Contains("not a command", StringComparison.Ordinal))
        {
            Print("This firmware is from before the loader: asking it the way it knows.");
            said = TypeOnConsole("loader", TimeSpan.FromSeconds(5));
            if (said is null)
            {
                return 1;
            }
        }
        if (said.Contains("Restarting into the chip's loader", StringComparison.Ordinal))
        {
            Print("Board says: restarting into the chip's loader. " + Gone);
            return 0;
        }
        // No answer was read. The board has still gone if Windows stops listing its console.
        if (WaitFor(() => SerialDevice.FindPort(SerialDevice.ConsoleInterface) is null, TimeSpan.FromSeconds(5)))
        {
            Print("The board has left USB. " + Gone);
            return 0;
        }
        Print("FAIL: the board did not restart. Firmware before \"bring-up 3\" has no such command: hold BOOT and tap RESET.");
        return 1;
    }

    /// <summary>
    /// The board's bench console in this terminal: prints what the firmware prints on its
    /// second serial port and passes on what is typed here. The firmware takes commands,
    /// each ended with Enter, and sends back what it is given, so typing shows. With a
    /// number of seconds it stops after that long; without, it runs until Ctrl+C and finds
    /// the board again after a reset or a replug. Input that is piped in is passed on as it
    /// comes, a line feed as Enter, which is how a script gives the board commands. It does
    /// not use the app's port, so the tray app can be running at the same time.
    /// </summary>
    private static int BenchConsole(int? seconds)
    {
        DateTime end = seconds is int limit ? DateTime.UtcNow.AddSeconds(limit) : DateTime.MaxValue;
        using Stream output = Console.OpenStandardOutput();
        byte[] buffer = new byte[256];
        bool everOpened = false;
        bool waitingSaid = false;

        // Piped input is read on a thread of its own: reading it must not hold up the printing.
        var piped = new System.Collections.Concurrent.ConcurrentQueue<byte>();
        if (Console.IsInputRedirected)
        {
            var reader = new Thread(() =>
            {
                using Stream input = Console.OpenStandardInput();
                for (int b = input.ReadByte(); b >= 0; b = input.ReadByte())
                {
                    piped.Enqueue((byte)(b == '\n' ? '\r' : b));
                }
            })
            { IsBackground = true };
            reader.Start();
        }

        while (DateTime.UtcNow < end)
        {
            IDevicePort? port = null;
            try
            {
                port = SerialDevice.Open(SerialDevice.ConsoleInterface);
                if (port is null)
                {
                    if (!waitingSaid)
                    {
                        waitingSaid = true;
                        Console.Error.WriteLine("[no board on USB; waiting for one]");
                    }
                    Thread.Sleep(250);
                    continue;
                }
                everOpened = true;
                waitingSaid = false;
                Console.Error.WriteLine($"[console on {port.Name}; type a command and Enter, ? lists them; Ctrl+C leaves]");
                while (DateTime.UtcNow < end)
                {
                    int count = port.Read(buffer);
                    if (count > 0)
                    {
                        output.Write(buffer, 0, count);
                        output.Flush();
                    }
                    if (!Console.IsInputRedirected && Console.KeyAvailable)
                    {
                        char key = Console.ReadKey(intercept: true).KeyChar;
                        if (key is > (char)0 and < (char)128)
                        {
                            port.Write([(byte)key]);
                        }
                    }
                    // One piped byte a turn. A line ending from Windows comes as two
                    // Enters, and the second is nothing to the board.
                    if (piped.TryDequeue(out byte next))
                    {
                        port.Write([next]);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
            {
                Console.Error.WriteLine($"[{ex.Message.TrimEnd('.')}; looking for the board again]");
                Thread.Sleep(500);
            }
            finally
            {
                try
                {
                    port?.Dispose();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A port whose board has gone can refuse to close.
                }
            }
        }
        return everOpened ? 0 : 1;
    }

    /// <summary>
    /// Proves the change callbacks arrive: writes the master volume and each program's
    /// volume back at the value it already has, which is inaudible, and checks that
    /// Windows reports each write. Returns 0 when every write was reported.
    /// </summary>
    private static int SelfCheck()
    {
        using var worker = new Worker(Print);
        var backend = new CoreAudioBackend(worker, Print);
        var gate = new object();
        double? master = null;
        var apps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool writing = false;

        backend.Changed += audioEvent =>
        {
            lock (gate)
            {
                switch (audioEvent)
                {
                    case MasterChanged m:
                        master = m.Volume;
                        if (writing)
                        {
                            reported.Add("(master)");
                        }
                        break;
                    case AppChanged a:
                        apps[a.Key] = a.Volume;
                        if (writing)
                        {
                            reported.Add(a.Key);
                        }
                        break;
                }
            }
            Print(Describe(audioEvent));
        };

        worker.Invoke(backend.Start);
        Thread.Sleep(500);

        List<string> expected;
        lock (gate)
        {
            writing = true;
            expected = apps.Keys.ToList();
            if (master is not null)
            {
                expected.Add("(master)");
            }
        }
        Print("Writing every volume back at its current value...");
        worker.Invoke(() =>
        {
            double? m;
            List<KeyValuePair<string, double>> snapshot;
            lock (gate)
            {
                m = master;
                snapshot = apps.ToList();
            }
            if (m is double value)
            {
                backend.SetMasterVolume(value);
            }
            foreach (var (key, volume) in snapshot)
            {
                backend.SetAppVolume(key, volume);
            }
        });
        Thread.Sleep(1000);

        // Windows reports a master volume write only when the value changes, so the
        // master is nudged by one percent and put straight back.
        double? original;
        lock (gate)
        {
            original = master;
            reported.Remove("(master)");
        }
        if (original is double before)
        {
            double nudged = before > 0.5 ? before - 0.01 : before + 0.01;
            Print("Nudging the master volume by 1 % and restoring it...");
            try
            {
                worker.Invoke(() => backend.SetMasterVolume(nudged));
                Thread.Sleep(300);
            }
            finally
            {
                worker.Invoke(() => backend.SetMasterVolume(before));
            }
            Thread.Sleep(500);
        }
        worker.Invoke(backend.Dispose);

        List<string> missing;
        lock (gate)
        {
            missing = expected.Where(name => !reported.Contains(name)).ToList();
        }
        if (missing.Count == 0)
        {
            Print($"PASS: Windows reported all {expected.Count} write(s).");
            return 0;
        }
        Print("FAIL: no callback for " + string.Join(", ", missing));
        return 1;
    }

    private static string Describe(AudioEvent audioEvent) => audioEvent switch
    {
        MasterChanged m => $"master   {Percent(m.Volume),4}  {(m.Muted ? "muted" : "     ")}  {m.Name}",
        MicChanged m => $"mic      {Percent(m.Volume),4}  {(m.Muted ? "muted" : "     ")}  {m.Name}",
        MicGone => "mic      (no recording device)",
        AppChanged a => $"program  {Percent(a.Volume),4}  {(a.Muted ? "muted" : "     ")}  {(a.Active ? "playing" : "silent ")}  {a.Key}  \"{a.Name}\"",
        AppRemoved r => $"gone     {r.Key}",
        AudioReset => "reset    (output device attached or changed)",
        _ => audioEvent.ToString() ?? string.Empty,
    };

    /// <summary>One media session for --probe: what Windows says, which program it was matched to and how, and the display's line.</summary>
    private static IEnumerable<string> Describe(WindowsMedia.Reading reading, IReadOnlySet<string> programs)
    {
        MediaSession session = reading.Session;
        yield return $"media    {reading.Status,-8} {reading.Kind,-7} artist \"{session.Artist}\"  title \"{session.Title}\"{(session.Current ? "  (the current session)" : string.Empty)}";
        string program = session.Programs.Count == 0
            ? "no program found"
            : string.Join(", ", session.Programs.Select(
                key => key + (programs.Contains(key) ? " (has an audio session)" : " (no audio session)")));
        yield return $"media      ID \"{session.AppId}\", {reading.How}: {program}";
        string line = NowPlaying.Line(session.Artist, session.Title);
        yield return session.Playing && line.Length > 0
            ? $"media      a display would show \"{line}\""
            : $"media      a display would show nothing: {(session.Playing ? "no words it can draw" : "not playing")}";
    }

    private static string Percent(double volume) =>
        Math.Round(volume * 100).ToString(CultureInfo.InvariantCulture) + "%";
}
