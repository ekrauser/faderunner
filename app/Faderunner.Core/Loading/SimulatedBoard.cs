using System.Collections.Concurrent;
using Faderunner.Core.Bench;
using Faderunner.Core.Link;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Loading;

/// <summary>
/// Stands in for the board on USB through a firmware load, for the tests and for running
/// the app with no board. It is the firmware, with its console port that takes "loader"
/// and an app port that answers HELLO; or the loader, with its own port and pretend flash
/// behind it (<see cref="SimulatedLoader"/>); or neither, while it changes from one to the
/// other or is unplugged. What it comes up as after a reset is the loader's own rule
/// (docs/loader.md, "What it does at a start"): the firmware if what is in flash checks
/// out, the loader if not, or if that firmware's watchdog ends its starts.
/// </summary>
public sealed class SimulatedBoard : IBoardUsb
{
    private enum Is
    {
        Unplugged,
        Away,
        Firmware,
        Loader,
        ChipLoader,
    }

    private readonly object sync = new();
    private Is now = Is.Unplugged;
    private int turn; // goes up whenever the board changes what it is: a port opened before then is dead

    /// <param name="firmware">What is in flash to begin with; null for a board with nothing after its loader.</param>
    /// <param name="away">How long the board is off USB while it changes from one thing to the other.</param>
    public SimulatedBoard(byte[]? firmware = null, TimeSpan? away = null)
    {
        Away = away ?? TimeSpan.Zero;
        firmware?.CopyTo(Loader.Flash, 0);
        Loader.Leaving += chips => Leave(chips ? Is.ChipLoader : null, asked: false, "the loader (normal after loading firmware)");
        Arrive(turn, Decide(asked: false), "power-up");
    }

    /// <summary>The loader and the flash behind it.</summary>
    public SimulatedLoader Loader { get; } = new();

    /// <summary>What the firmware's console prints and keeps.</summary>
    public SimulatedConsole.Board Console { get; } = SimulatedConsole.NewBoard();

    public TimeSpan Away { get; }

    /// <summary>Which version of the app's protocol a firmware speaks, by what it calls itself.</summary>
    public Func<string, int> Speaks { get; set; } = _ => ProtocolConstants.Version;

    /// <summary>Firmware whose watchdog ends every start, by what it calls itself.</summary>
    public Func<string, bool> Hangs { get; set; } = _ => false;

    /// <summary>Firmware that has no "loader" command at all.</summary>
    public bool FirmwareIgnoresLoader { get; set; }

    /// <summary>Another program has the firmware's console port.</summary>
    public bool ConsoleHeld { get; set; }

    /// <summary>Another program has the firmware's app port.</summary>
    public bool AppHeld { get; set; }

    /// <summary>Another program has the loader's port.</summary>
    public bool LoaderHeld { get; set; }

    /// <summary>The firmware has left USB. Raised on whichever thread caused it.</summary>
    public event Action? FirmwareLeft;

    /// <summary>The firmware is on USB. Raised on whichever thread caused it.</summary>
    public event Action? FirmwareStarted;

    public bool FirmwareThere
    {
        get
        {
            lock (sync)
            {
                return now == Is.Firmware;
            }
        }
    }

    public bool LoaderThere
    {
        get
        {
            lock (sync)
            {
                return now == Is.Loader;
            }
        }
    }

    /// <summary>What the firmware that is running calls itself, or null while none is.</summary>
    public string? Running => FirmwareThere ? Loader.Version : null;

    public IDevicePort? OpenConsole()
    {
        if (!FirmwareThere)
        {
            return null;
        }
        return ConsoleHeld
            ? throw new UnauthorizedAccessException("Access to the path 'COM12' is denied.")
            : new SimulatedConsole(Console);
    }

    public IDevicePort? OpenLoader()
    {
        int opened;
        lock (sync)
        {
            if (now != Is.Loader)
            {
                return null;
            }
            opened = turn;
        }
        return LoaderHeld
            ? throw new UnauthorizedAccessException("Access to the path 'COM13' is denied.")
            : new LoaderPort(this, opened);
    }

    /// <summary>The firmware's app port, as far as a link needs it: HELLO and PING are answered.</summary>
    public IDevicePort? OpenApp()
    {
        int opened;
        lock (sync)
        {
            if (now != Is.Firmware)
            {
                return null;
            }
            opened = turn;
        }
        return AppHeld
            ? throw new UnauthorizedAccessException("Access to the path 'COM11' is denied.")
            : new AppPort(this, opened, Loader.Version);
    }

    /// <summary>The cable is pulled. Flash stays as it is at this moment.</summary>
    public void Unplug()
    {
        bool wasFirmware;
        lock (sync)
        {
            wasFirmware = now == Is.Firmware;
            now = Is.Unplugged;
            turn++;
        }
        Console.OffUsb = true;
        if (wasFirmware)
        {
            FirmwareLeft?.Invoke();
        }
    }

    /// <summary>The cable goes back in, or RESET is tapped: an ordinary start.</summary>
    public void PlugIn()
    {
        Unplug();
        int at;
        lock (sync)
        {
            now = Is.Away;
            at = turn;
        }
        After(at, Decide(asked: false), "power-up");
    }

    /// <summary>The chip resets itself: off USB now, and back as something after a moment.</summary>
    private void Leave(Is? into, bool asked, string reset)
    {
        bool wasFirmware;
        int at;
        lock (sync)
        {
            wasFirmware = now == Is.Firmware;
            now = Is.Away;
            at = ++turn;
        }
        Console.OffUsb = true;
        if (wasFirmware)
        {
            FirmwareLeft?.Invoke();
        }
        After(at, into is Is fixedAs ? (fixedAs, string.Empty) : Decide(asked), reset);
    }

    private void After(int at, (Is What, string Why) next, string reset)
    {
        if (Away == TimeSpan.Zero)
        {
            Arrive(at, next, reset);
        }
        else
        {
            _ = Task.Delay(Away).ContinueWith(_ => Arrive(at, next, reset), TaskScheduler.Default);
        }
    }

    /// <summary>The loader's decision at a start.</summary>
    private (Is What, string Why) Decide(bool asked) =>
        asked ? (Is.Loader, "ASKED")
        : !Loader.ImageChecksOut ? (Is.Loader, "NOFW")
        : Hangs(Loader.Version) ? (Is.Loader, "HUNG")
        : (Is.Firmware, string.Empty);

    private void Arrive(int at, (Is What, string Why) next, string reset)
    {
        if (!Still(at))
        {
            return; // unplugged, or reset again, in the meantime
        }
        // Nothing has a port to the board while it is away, so these are set with no
        // lock held: the loader raises its own events under a lock of its own.
        if (next.What == Is.Loader)
        {
            Loader.Restart();
            Loader.Why = next.Why;
        }
        if (next.What == Is.Firmware)
        {
            string version = Loader.Version;
            Console.Firmware = version;
            Console.LastReset = reset;
            Console.BeforeTheLoader = FirmwareVersion.IsBeforeTheLoader(version);
            Console.Restart = FirmwareIgnoresLoader ? null : chips => Leave(chips ? Is.ChipLoader : null, asked: true, "power-up");
            Console.OffUsb = false;
        }
        lock (sync)
        {
            if (turn != at)
            {
                return;
            }
            now = next.What;
            turn++;
        }
        if (next.What == Is.Firmware)
        {
            FirmwareStarted?.Invoke();
        }
    }

    private bool Still(int opened)
    {
        lock (sync)
        {
            return turn == opened;
        }
    }

    /// <summary>
    /// The loader's port for as long as the board stays in its loader. What the loader said
    /// before it left can still be read; after that the port is gone.
    /// </summary>
    private sealed class LoaderPort(SimulatedBoard board, int opened) : IDevicePort
    {
        public string Name => "COM13";

        public int Read(byte[] buffer)
        {
            int count = board.Loader.Read(buffer);
            return count > 0 || board.Still(opened) ? count : throw new IOException("The serial port went away.");
        }

        public void Write(byte[] data)
        {
            if (!board.Still(opened))
            {
                throw new IOException("The serial port went away.");
            }
            board.Loader.Write(data);
        }

        public void Dispose()
        {
        }
    }

    private sealed class AppPort(SimulatedBoard board, int opened, string firmware) : IDevicePort
    {
        private readonly BlockingCollection<byte[]> answers = new();
        private readonly LineFramer framer = new();

        public string Name => "COM11";

        public int Read(byte[] buffer)
        {
            if (!answers.TryTake(out byte[]? answer, 20))
            {
                return board.Still(opened) ? 0 : throw new IOException("The serial port went away.");
            }
            answer.CopyTo(buffer, 0);
            return answer.Length;
        }

        public void Write(byte[] data)
        {
            if (!board.Still(opened))
            {
                throw new IOException("The serial port went away.");
            }
            framer.Feed(data, line =>
            {
                if (!Codec.TryDecode(line, out Message? message))
                {
                    return;
                }
                switch (message)
                {
                    case Hello:
                        // Answered whatever version the PC speaks, as the firmware does.
                        answers.Add(Codec.Encode(new DeviceHello(board.Speaks(firmware), firmware, ProtocolConstants.Channels)));
                        break;
                    case Ping:
                        answers.Add(Codec.Encode(new Pong()));
                        break;
                }
            });
        }

        public void Dispose()
        {
        }
    }
}
