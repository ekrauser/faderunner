using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Faderunner.Core.Link;

namespace Faderunner.Core.Bench;

/// <summary>
/// Stands in for the board's console port, for the tests and for running the app with no
/// board. It prints what firmware/stm32/src/main.c prints, letter for letter, and answers
/// the commands the app uses, "loader" among them. "Flash" lasts as long as the object
/// handed out by <see cref="NewBoard"/>.
/// </summary>
public sealed class SimulatedConsole : IDevicePort
{
    /// <summary>What the board keeps while no port is open.</summary>
    public sealed class Board
    {
        internal readonly Dictionary<string, int> InUse = Tuning.Known.ToDictionary(t => t.Name, t => t.Default);
        internal readonly bool[] Calibrated = [true, false, false, false, false]; // in the board's order: 1 to 4, then the master
        internal readonly string?[] State = new string?[5];

        /// <summary>How long a calibration of one fader takes.</summary>
        public TimeSpan CalibrationTime { get; init; } = TimeSpan.FromSeconds(3);

        /// <summary>How often the report is printed.</summary>
        public TimeSpan ReportEvery { get; init; } = TimeSpan.FromSeconds(1);

        /// <summary>A fader, in the board's order, that fails to calibrate; -1 for none.</summary>
        public int Jammed { get; set; } = -1;

        public bool MotorPower { get; set; } = true;

        /// <summary>What "save" wrote last.</summary>
        public IReadOnlyDictionary<string, int> Flash { get; internal set; } = Tuning.Known.ToDictionary(t => t.Name, t => t.Default);

        /// <summary>What the heading calls the firmware.</summary>
        public string Firmware { get; set; } = "0.1.0";

        /// <summary>What the heading gives as the reason for the last reset.</summary>
        public string LastReset { get; set; } = "power-up";

        /// <summary>
        /// What typing "loader" does. Called with false for the faderunner loader and true
        /// for the chip's own, after the console has said which. Null for firmware that has
        /// no such command.
        /// </summary>
        public Action<bool>? Restart { get; set; }

        /// <summary>
        /// Firmware from before the faderunner loader: "loader" is the chip's own, and
        /// "loader chip" is no command.
        /// </summary>
        public bool BeforeTheLoader { get; set; }

        /// <summary>The firmware has left USB. What it had said can still be read; after that every port of it fails.</summary>
        public bool OffUsb { get; set; }
    }

    private static readonly string[] Names = ["1", "2", "3", "4", "M"];

    private readonly Board board;
    private readonly BlockingCollection<byte[]> outgoing = new();
    private readonly StringBuilder typed = new();
    private readonly CancellationTokenSource closed = new();
    private readonly object gate = new();
    private readonly DateTime started = DateTime.UtcNow;
    private byte[]? rest;

    /// <param name="leftover">Text from the last program that had the port, which comes out first.</param>
    public SimulatedConsole(Board board, string? leftover = null)
    {
        this.board = board;
        if (leftover is not null)
        {
            Say(leftover);
        }
        Heading();
        Report();
        _ = ReportLoop();
    }

    public string Name => "COM12";

    public static Board NewBoard() => new();

    public int Read(byte[] buffer)
    {
        byte[]? chunk = rest;
        rest = null;
        if (chunk is null && !outgoing.TryTake(out chunk, board.OffUsb ? 0 : 50))
        {
            return board.OffUsb ? throw new IOException("The serial port went away.") : 0;
        }
        int count = Math.Min(chunk.Length, buffer.Length);
        Array.Copy(chunk, buffer, count);
        if (count < chunk.Length)
        {
            rest = chunk[count..];
        }
        return count;
    }

    public void Write(byte[] data)
    {
        if (board.OffUsb)
        {
            throw new IOException("The serial port went away.");
        }
        lock (gate)
        {
            foreach (byte b in data)
            {
                if (b == '\r')
                {
                    Say("\r\n");
                    string command = typed.ToString();
                    typed.Clear();
                    Obey(command.Split(' ', StringSplitOptions.RemoveEmptyEntries));
                }
                else
                {
                    typed.Append((char)b);
                    Say(((char)b).ToString());
                }
            }
        }
    }

    public void Dispose() => closed.Cancel();

    private void Say(string text) => outgoing.Add(Encoding.ASCII.GetBytes(text));

    private void Obey(string[] word)
    {
        string verb = word.Length > 0 ? word[0] : string.Empty;
        switch (verb)
        {
            case "i":
                Heading();
                break;
            case "show":
                foreach (TuningInfo t in Tuning.Known)
                {
                    Say(string.Create(CultureInfo.InvariantCulture, $"  {t.Name,-12} {board.InUse[t.Name]}\r\n"));
                }
                for (int b = 0; b < 5; b++)
                {
                    Say($"  fader {Names[b]}      {(board.Calibrated[b] ? "stops 12 and 2763, motor reversed" : "not calibrated")}\r\n");
                }
                break;
            case "set" when word.Length == 3 && int.TryParse(word[2], CultureInfo.InvariantCulture, out int value):
                if (Tuning.Find(word[1]) is not TuningInfo info)
                {
                    Say($"no setting called {word[1]}: show lists them\r\n");
                    break;
                }
                board.InUse[info.Name] = Math.Clamp(value, info.Min, info.Max);
                Say(string.Create(CultureInfo.InvariantCulture, $"{info.Name} is {board.InUse[info.Name]}; save keeps it\r\n"));
                break;
            case "save":
                Save();
                break;
            case "defaults":
                foreach (TuningInfo t in Tuning.Known)
                {
                    board.InUse[t.Name] = t.Default;
                }
                Say("settings back to the built-in ones; save keeps that\r\n");
                break;
            case "cal" when word.Length == 2:
                if (!board.MotorPower)
                {
                    Say("no motor power: nothing can be calibrated (see the boost line)\r\n");
                    break;
                }
                int one = Array.IndexOf(Names, word[1].ToUpperInvariant());
                int[] which = word[1] == "all" ? [0, 1, 2, 3, 4] : [one];
                foreach (int b in which)
                {
                    board.State[b] = "cal ";
                }
                Say("calibrating: keep hands off until it reports\r\n");
                _ = Calibrate(which);
                break;
            case "loader" when board.Restart is not null && (word.Length == 1 || (word is [_, "chip"] && !board.BeforeTheLoader)):
                bool chips = word.Length == 2 || board.BeforeTheLoader;
                Say(chips
                    ? "Restarting into the chip's loader: the board leaves USB and comes back as the chip's loader.\r\n"
                        + "With nothing loaded it stays there. Unplug USB or tap RESET to come back.\r\n"
                    : "Restarting into the loader: the board leaves USB and comes back as the faderunner loader.\r\n"
                        + "It stays there until firmware is loaded. Unplug USB or tap RESET to come back.\r\n");
                board.Restart(chips);
                break;
            default:
                Say($"not a command: {verb}. ? lists them\r\n");
                break;
        }
    }

    private async Task Calibrate(int[] which)
    {
        foreach (int b in which)
        {
            await Task.Delay(board.CalibrationTime).ConfigureAwait(false);
            lock (gate)
            {
                board.State[b] = null;
                if (b == board.Jammed)
                {
                    Say($"fader {Names[b]} NOT calibrated: the reading hardly moved. Is the motor cable on, and the fader free?\r\n");
                    continue;
                }
                board.Calibrated[b] = true;
                Say($"fader {Names[b]} calibrated: stops at 12 and 2763, motor forward lowers the reading. Saving.\r\n");
            }
        }
        lock (gate)
        {
            Save();
        }
    }

    private void Save()
    {
        board.Flash = new Dictionary<string, int>(board.InUse);
        Say("saved\r\n");
    }

    private async Task ReportLoop()
    {
        try
        {
            while (true)
            {
                await Task.Delay(board.ReportEvery, closed.Token).ConfigureAwait(false);
                lock (gate)
                {
                    if (typed.Length == 0 && !board.OffUsb)
                    {
                        Report();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The port was closed.
        }
    }

    private void Heading()
    {
        Say($"\r\nfaderunner board, firmware {board.Firmware}. Last reset by {board.LastReset}.\r\n");
        Say("Chip 000000000000000000000000. Type a command and press Enter; ? lists them.\r\n");
        Say("This is the console. The Windows app uses the board's other serial port.\r\n");
    }

    private void Report()
    {
        double t = (DateTime.UtcNow - started).TotalSeconds;
        Say(string.Create(CultureInfo.InvariantCulture,
            $" {(int)t,5}.{(int)(t * 1000) % 1000:000} s  port offers 3 A (PC5 0.842 V)  barrel 0.00 V, nothing plugged in\r\n"));
        Say(board.MotorPower
            ? "             boost ON, 12 V pad should read 12.2 to 12.8 V\r\n"
            : "             boost off, this port offers under 1.5 A\r\n             FAULT: no power for the motors;\r\n");
        Say("             3.3 V analog 3.313 V   VREF pad should read 0.300 V (limit 0.30 A)\r\n");
        Say("             wiper V  1 1.311   2 1.563   3 1.668   4 1.685   M 1.656\r\n");
        string[] words = Enumerable.Range(0, 5).Select(b => board.State[b] ?? (board.Calibrated[b] ? "rest" : "----")).ToArray();
        Say($"             fader    1 {words[0]}  640   2 {words[1]}    0   3 {words[2]}    0   4 {words[3]}    0   M {words[4]}    0\r\n");
        Say("             touch    1  1345   2  1392   3  1061   4  1541   M  1474   (0 = no reading)\r\n");
        Say("             buttons  1 up  2 up  3 up  4 up  M up   displays 1234M\r\n");
        Say("             app      connected   lines taken 2242, refused 0, answers not sent 0\r\n");
        Say("             control  321 of each 1000 us at most; interrupts held off 1 us at most\r\n");
    }
}
