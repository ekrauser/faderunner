using System.Diagnostics;
using System.Text;
using Faderunner.Core.Bench;
using Faderunner.Core.Link;

namespace Faderunner.Core.Tests;

public class BoardConsoleTests
{
    // ---- Lines, as firmware/stm32/src/main.c prints them ----------------------------

    public static TheoryData<string, ConsoleLine> Lines => new()
    {
        { "faderunner board, firmware 0.1.0. Last reset by power-up.", new ConsoleLine.Heading("0.1.0", "power-up") },
        { "  kp           4000", new ConsoleLine.Setting("kp", 4000) },
        { "  stallcounts  12", new ConsoleLine.Setting("stallcounts", 12) },
        { "  fader 1      not calibrated", new ConsoleLine.Stops(1, false, 0, 0, false, false) },
        { "  fader M      stops 12 and 4031, motor reversed, flipped", new ConsoleLine.Stops(0, true, 12, 4031, true, true) },
        { "  fader 4      stops 12 and 4031, motor forward", new ConsoleLine.Stops(4, true, 12, 4031, false, false) },
        { "kp is 4100; save keeps it", new ConsoleLine.SettingIs("kp", 4100) },
        { "no setting called zz: show lists them", new ConsoleLine.NoSuchSetting("zz") },
        { "saved", new ConsoleLine.Saved(true) },
        { "NOT SAVED: the flash page did not read back as written", new ConsoleLine.Saved(false) },
        { "settings back to the built-in ones; save keeps that", new ConsoleLine.DefaultsBack() },
        { "calibrating: keep hands off until it reports", new ConsoleLine.CalibrationStarted() },
        { "fader M calibrated: stops at 9 and 4000, motor forward raises the reading. Saving.", new ConsoleLine.CalibrationEnded(0, 9, 4000, null) },
        { "fader 2 NOT calibrated: it never came to rest", new ConsoleLine.CalibrationEnded(2, 0, 0, "it never came to rest") },
        { "not a command: zz. ? lists them", new ConsoleLine.NotACommand("zz. ? lists them") },
    };

    [Theory]
    [MemberData(nameof(Lines))]
    public void A_line_the_firmware_prints_is_understood(string line, ConsoleLine expected)
    {
        Assert.Equal(expected, ConsoleLine.Parse(line));
        Assert.Equal(expected, ConsoleLine.Parse(line + "\r"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("save")]                                  // the echo of a command is not its answer
    [InlineData("set kp 4100")]
    [InlineData("saved?")]
    [InlineData("  kp           40x")]
    [InlineData("  kp           99999999999999")]
    [InlineData("  fader 7      not calibrated")]
    [InlineData("  fader 1      stops 12 and")]
    [InlineData("  signals of 1 and M swapped")]
    [InlineData("er 1 calibrated: stops at 9 and 4000, motor forward raises the reading. Saving.")]
    [InlineData("             fader    1 rest  640   2 rest")]
    [InlineData("\u0000\u00ff\u001b[2J")]
    public void Anything_else_is_passed_over(string line) => Assert.Null(ConsoleLine.Parse(line));

    [Fact]
    public void The_reports_line_on_the_faders_puts_the_master_first()
    {
        var states = Assert.IsType<ConsoleLine.FaderStates>(ConsoleLine.Parse(
            "             fader    1 rest  640   2 hand    0   3 move 1000   4 CUT     7   M ----    0"));
        Assert.Equal([("----", 0), ("rest", 640), ("hand", 0), ("move", 1000), ("CUT", 7)], states.Faders);
        var displays = Assert.IsType<ConsoleLine.Displays>(ConsoleLine.Parse(
            "             buttons  1 up  2 up  3 DOWN  4 up  M up   displays 12-4M"));
        Assert.Equal([true, true, true, false, true], displays.Present);
    }

    // ---- The session ----------------------------------------------------------------

    private static SimulatedConsole.Board Quick() => new()
    {
        CalibrationTime = TimeSpan.FromMilliseconds(30),
        ReportEvery = TimeSpan.FromMilliseconds(40),
    };

    private static BoardConsole Over(Func<IDevicePort?> open) =>
        new(open, retry: TimeSpan.FromMilliseconds(20), answerIn: TimeSpan.FromMilliseconds(400));

    private static ConsoleSnapshot Until(BoardConsole console, Func<ConsoleSnapshot, bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            ConsoleSnapshot now = console.Snapshot();
            if (condition(now))
            {
                return now;
            }
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), "Still: " + now);
            Thread.Sleep(5);
        }
    }

    private static BoardConsole Ready(SimulatedConsole.Board board, string? leftover = null)
    {
        BoardConsole console = Over(() => new SimulatedConsole(board, leftover));
        console.Open();
        Until(console, s => s.Status == ConsoleStatus.Ready);
        return console;
    }

    private static BoardSetting Of(ConsoleSnapshot s, string name) => s.Settings.Single(x => x.Name == name);

    [Fact]
    public void It_reads_the_board_when_opened_and_believes_nothing_from_before_the_heading()
    {
        using BoardConsole console = Ready(Quick(), "  kp           1\r\nfader 3 calibrated: stops at 1 and 2, motor forward raises the reading. Saving.\r\nsaved\r\n");
        ConsoleSnapshot s = console.Snapshot();
        Assert.Equal("0.1.0", s.Firmware);
        Assert.Equal(Tuning.Known.Count, s.Settings.Count);
        Assert.Equal(4000, Of(s, "kp").InUse);
        Assert.Null(Of(s, "kp").Saved);           // the board does not say
        Assert.Null(s.SavedAt);
        Assert.True(s.Faders[1].Calibrated);
        Assert.False(s.Faders[3].Calibrated);
        Assert.False(s.Unsaved);
        Until(console, x => x.MotorSupplyOn == true && x.Fault is null && x.Displays is not null);
    }

    [Fact]
    public void A_setting_is_in_use_before_it_is_saved()
    {
        SimulatedConsole.Board board = Quick();
        using BoardConsole console = Ready(board);
        console.Set("kp", 4100);
        ConsoleSnapshot s = Until(console, x => !x.Busy);
        Assert.Equal((4100, true), (Of(s, "kp").InUse, Of(s, "kp").ChangedHere));
        Assert.True(s.Unsaved);
        Assert.Equal(4000, board.Flash["kp"]);
        console.Save();
        s = Until(console, x => !x.Busy);
        Assert.False(s.Unsaved);
        Assert.Equal(4100, Of(s, "kp").Saved);
        Assert.NotNull(s.SavedAt);
        Assert.Equal(4100, board.Flash["kp"]);
        console.Defaults();
        s = Until(console, x => !x.Busy);
        Assert.True(s.Unsaved);
        Assert.Equal((4000, 4100), (Of(s, "kp").InUse, Of(s, "kp").Saved));
    }

    [Fact]
    public void A_setting_the_board_does_not_have_is_said()
    {
        using BoardConsole console = Ready(Quick());
        console.Set("nonesuch", 1);
        ConsoleSnapshot s = Until(console, x => !x.Busy);
        Assert.True(s.NoticeIsError);
        Assert.False(s.Unsaved);
    }

    [Fact]
    public void A_calibration_reports_each_fader_and_saves_what_is_in_use()
    {
        SimulatedConsole.Board board = Quick();
        board.Jammed = 2;                          // fader 3, as the board counts
        using BoardConsole console = Ready(board);
        console.Set("kp", 4200);
        Until(console, x => !x.Busy);
        console.Calibrate(-1);
        Assert.True(console.Snapshot().Calibrating);
        ConsoleSnapshot s = Until(console, x => !x.Calibrating && !x.Unsaved);
        Assert.Equal([true, true, true, false, true], s.Faders.Select(f => f.Calibrated));
        Assert.False(s.Faders[3].ResultIsGood);
        Assert.NotNull(s.Faders[3].Result);
        Assert.Equal(4200, board.Flash["kp"]);
    }

    [Fact]
    public void Without_motor_power_a_calibration_is_refused()
    {
        SimulatedConsole.Board board = Quick();
        board.MotorPower = false;
        using BoardConsole console = Ready(board);
        console.Calibrate(0);
        ConsoleSnapshot s = Until(console, x => !x.Busy);
        Assert.True(s.NoticeIsError);
        Assert.False(s.Faders[0].Calibrated);
        Until(console, x => x.Fault is not null);
    }

    [Fact]
    public void A_port_another_program_holds_is_told_apart_from_no_board_and_taken_when_free()
    {
        int state = 0;
        SimulatedConsole.Board board = Quick();
        using BoardConsole console = Over(() => Volatile.Read(ref state) switch
        {
            0 => null,
            1 => throw new UnauthorizedAccessException("Access to the port is denied."),
            _ => new SimulatedConsole(board),
        });
        Assert.Equal(ConsoleStatus.Closed, console.Snapshot().Status);
        console.Open();
        Until(console, x => x.Status == ConsoleStatus.NoBoard);
        Volatile.Write(ref state, 1);
        Assert.Contains("denied", Until(console, x => x.Status == ConsoleStatus.InUse).Problem);
        console.Calibrate(1);                      // nothing to calibrate, and nothing kept for later
        Volatile.Write(ref state, 2);
        Assert.False(Until(console, x => x.Status == ConsoleStatus.Ready).Calibrating);
    }

    private sealed class Watched(IDevicePort inner, Action closed) : IDevicePort
    {
        public volatile bool Broken;

        public string Name => inner.Name;

        public int Read(byte[] buffer) => Broken ? throw new IOException("The board has gone.") : inner.Read(buffer);

        public void Write(byte[] data) => inner.Write(data);

        public void Dispose()
        {
            inner.Dispose();
            closed();
        }
    }

    [Fact]
    public void Closing_lets_the_port_go_and_a_replug_starts_afresh()
    {
        int opened = 0;
        int closed = 0;
        Watched? port = null;
        SimulatedConsole.Board board = Quick();
        using BoardConsole console = Over(() =>
        {
            Interlocked.Increment(ref opened);
            return port = new Watched(new SimulatedConsole(board), () => Interlocked.Increment(ref closed));
        });
        console.Open();
        Until(console, x => x.Status == ConsoleStatus.Ready);
        port!.Broken = true;
        Until(console, x => Volatile.Read(ref opened) == 2 && x.Status == ConsoleStatus.Ready);
        Assert.Equal(1, Volatile.Read(ref closed));
        console.Close();
        Until(console, x => x.Status == ConsoleStatus.Closed);
        Assert.Equal(2, Volatile.Read(ref closed));
        Thread.Sleep(80);
        Assert.Equal(2, Volatile.Read(ref opened));
    }

    /// <summary>A board that prints its heading and then never answers.</summary>
    private sealed class Mute : IDevicePort
    {
        private byte[]? heading = Encoding.ASCII.GetBytes("faderunner board, firmware 0.1.0. Last reset by power-up.\r\n");

        public string Name => "COM9";

        public int Read(byte[] buffer)
        {
            byte[]? now = heading;
            heading = null;
            if (now is null)
            {
                Thread.Sleep(5);
                return 0;
            }
            now.CopyTo(buffer, 0);
            return now.Length;
        }

        public void Write(byte[] data)
        {
        }

        public void Dispose()
        {
        }
    }

    [Fact]
    public void A_board_that_does_not_answer_is_said_and_never_ready()
    {
        using BoardConsole console = Over(() => new Mute());
        console.Open();
        ConsoleSnapshot s = Until(console, x => x.Notice is not null);
        Assert.True(s.NoticeIsError);
        Assert.Equal(ConsoleStatus.Reading, s.Status);
    }

    [Fact]
    public void Every_known_setting_has_a_default_in_its_range() =>
        Assert.All(Tuning.Known, t => Assert.InRange(t.Default, t.Min, t.Max));
}
