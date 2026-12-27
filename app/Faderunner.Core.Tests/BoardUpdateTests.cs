using System.Diagnostics;
using Faderunner.Core.Link;
using Faderunner.Core.Loading;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Tests;

/// <summary>
/// A firmware load from inside the running app, against the pretend board
/// (SimulatedBoard): the firmware with its console and its app port, the loader with
/// pretend flash, and the board leaving USB as one and coming back as the other. The app's
/// side is the real link behind the real gate. The load is cut at every stage in turn, and
/// each time the result has to say what the board is left as, and the board has to take
/// the next load.
/// </summary>
public class BoardUpdateTests
{
    private static readonly UpdatePatience Quick = new()
    {
        Poll = TimeSpan.FromMilliseconds(2),
        ConsoleOpen = TimeSpan.FromMilliseconds(60),
        ConsoleAnswer = TimeSpan.FromMilliseconds(500),
        Loader = TimeSpan.FromMilliseconds(150),
        LoaderOpen = TimeSpan.FromMilliseconds(60),
        Firmware = TimeSpan.FromMilliseconds(150),
        Untold = TimeSpan.FromMilliseconds(60),
        Answer = TimeSpan.FromSeconds(5),
    };

    private static readonly byte[] Old = LoaderClientTests.MakeImage(0x2C00, 21, "0.3.1");
    private static readonly byte[] NewBytes = LoaderClientTests.MakeImage(0x1E10, 22, "0.3.2");

    private static FirmwareImage New => FirmwareImage.Parse(NewBytes);

    private static void WaitFor(Func<bool> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "Timed out waiting for: " + what);
            Thread.Sleep(2);
        }
    }

    /// <summary>
    /// The app's side: the real link through the real gate, saying HELLO when its port
    /// opens, as the engine does.
    /// </summary>
    private sealed class App : IDisposable
    {
        public App(SimulatedBoard board)
        {
            Link = new DeviceLink(() => Gate.Open(board.OpenApp), retry: TimeSpan.FromMilliseconds(10));
            Hold = new BoardHold(Gate, Link.Reset, TimeSpan.FromSeconds(5));
            Link.Opened += () => Link.Send(new Hello(ProtocolConstants.Version));
            Link.Received += message =>
            {
                if (message is DeviceHello hello)
                {
                    Hold.Heard(new BoardAnswer(hello.ProtocolVersion, hello.Firmware, hello.Channels));
                }
            };
            Link.Closed += Hold.Lost;
            Link.Start();
        }

        public PortGate Gate { get; } = new();

        public DeviceLink Link { get; }

        public BoardHold Hold { get; }

        public void Linked(string firmware) =>
            WaitFor(() => Hold.Answer?.Firmware == firmware, "the board answering as " + firmware);

        public void Dispose() => Link.Dispose();
    }

    /// <summary>An app that has no port open and is never answered: for loads that end before the link matters.</summary>
    private sealed class NoApp : IBoardHost
    {
        public string? Refuses { get; init; }

        public int LetGoCalls { get; private set; }

        public int TakeBackCalls { get; private set; }

        public BoardAnswer? Answer => null;

        public string? LetGo()
        {
            LetGoCalls++;
            return Refuses;
        }

        public void TakeBack() => TakeBackCalls++;
    }

    private static BoardUpdate Update(SimulatedBoard board, IBoardHost host) => new(board, host) { Patience = Quick };

    // ---- A load that goes through -----------------------------------------------------

    [Fact]
    public void An_update_loads_the_image_and_the_link_comes_back_by_itself()
    {
        var board = new SimulatedBoard(Old);
        using var app = new App(board);
        app.Linked("0.3.1");
        var steps = new List<UpdateProgress>();

        UpdateResult result = Update(board, app.Hold).Run(New, "0.3.1", steps.Add);

        Assert.True(result.Ok, result.What + " " + result.Board);
        Assert.Equal("The board runs firmware 0.3.2.", result.What);
        Assert.True(board.Loader.Flash.AsSpan(0, NewBytes.Length).SequenceEqual(NewBytes));
        Assert.Equal("0.3.2", board.Running);
        Assert.Equal(new BoardAnswer(ProtocolConstants.Version, "0.3.2", ProtocolConstants.Channels), app.Hold.Answer);
        Assert.False(app.Gate.IsShut);
        Assert.Equal("the loader (normal after loading firmware)", board.Console.LastReset);

        // Every step, in order, and the bytes counted up to the image's length.
        Assert.Equal(
            [UpdateStep.LettingGo, UpdateStep.AskingFirmware, UpdateStep.WaitingForLoader, UpdateStep.Loading, UpdateStep.Starting, UpdateStep.Connecting],
            steps.Select(s => s.Step).Distinct());
        UpdateProgress[] sent = steps.Where(s => s.Step == UpdateStep.Loading).ToArray();
        Assert.Equal(0, sent[0].Done);
        Assert.Equal(NewBytes.Length, sent[^1].Done);
        Assert.All(sent, s => Assert.Equal(NewBytes.Length, s.Of));
        Assert.Equal(sent.OrderBy(s => s.Done), sent);
        Assert.Equal("Loading firmware 0.3.2: 7,696 of 7,696 bytes.", sent[^1].Text);
    }

    [Fact]
    public void The_apps_own_port_is_closed_before_the_firmware_is_asked_to_leave()
    {
        var board = new SimulatedBoard(Old);
        using var app = new App(board);
        app.Linked("0.3.1");
        bool? shut = null;
        string? port = "not asked";
        board.FirmwareLeft += () =>
        {
            shut ??= app.Gate.IsShut;
            port = app.Link.PortName;
        };

        Assert.True(Update(board, app.Hold).Run(New).Ok);

        Assert.True(shut);
        Assert.Null(port);
    }

    [Fact]
    public void The_same_firmware_can_be_loaded_again()
    {
        var board = new SimulatedBoard(NewBytes);
        using var app = new App(board);
        app.Linked("0.3.2");

        Assert.True(Update(board, app.Hold).Run(New, "0.3.2").Ok);
        Assert.Equal("0.3.2", app.Hold.Answer?.Firmware);
    }

    // ---- The board found in its loader --------------------------------------------------

    [Fact]
    public void A_board_left_in_its_loader_by_a_cut_load_is_asked_and_loaded()
    {
        // The start of the new image over the old one: what a load cut off part way leaves.
        byte[] cut = (byte[])Old.Clone();
        NewBytes.AsSpan(0, 0x800).CopyTo(cut);
        var board = new SimulatedBoard(cut);
        using var app = new App(board);
        BoardUpdate update = Update(board, app.Hold);

        Assert.True(board.LoaderThere);
        Assert.False(board.FirmwareThere);
        LoaderInfo? info = update.AskLoader(out string? problem);
        Assert.Null(problem);
        Assert.Equal("NOFW", info!.Why);
        Assert.NotEqual("OK", info.Image);
        Assert.Equal("0.3.2", info.Version);

        var steps = new List<UpdateProgress>();
        UpdateResult result = update.Run(New, null, steps.Add);

        Assert.True(result.Ok, result.What + " " + result.Board);
        Assert.DoesNotContain(steps, s => s.Step == UpdateStep.AskingFirmware);
        Assert.Equal("0.3.2", board.Running);
        Assert.Equal("0.3.2", app.Hold.Answer?.Firmware);
    }

    [Fact]
    public void A_board_whose_watchdog_ended_three_starts_is_asked_and_loaded()
    {
        var board = new SimulatedBoard(Old) { Hangs = version => version == "0.3.1" };
        board.PlugIn();
        using var app = new App(board);
        BoardUpdate update = Update(board, app.Hold);

        Assert.True(board.LoaderThere);
        LoaderInfo? info = update.AskLoader(out _);
        Assert.Equal(("HUNG", "OK", "0.3.1"), (info!.Why, info.Image, info.Version));

        Assert.True(update.Run(New).Ok);
        Assert.Equal("0.3.2", app.Hold.Answer?.Firmware);
    }

    [Fact]
    public void A_board_with_nothing_after_its_loader_is_loaded()
    {
        var board = new SimulatedBoard();
        using var app = new App(board);
        BoardUpdate update = Update(board, app.Hold);

        LoaderInfo? info = update.AskLoader(out _);
        Assert.Equal(("NOFW", "NONE", string.Empty), (info!.Why, info.Image, info.Version));
        Assert.True(update.Run(New).Ok);
        Assert.Equal("0.3.2", board.Running);
    }

    /// <summary>Something else that carries the loader's USB ID, and never stops sending.</summary>
    private sealed class Chatty : IBoardUsb, IDevicePort
    {
        public bool Closed { get; private set; }

        public bool FirmwareThere => false;

        public bool LoaderThere => true;

        public string Name => "COM40";

        public IDevicePort? OpenConsole() => null;

        public IDevicePort? OpenLoader() => this;

        public int Read(byte[] buffer)
        {
            Thread.Sleep(1);
            "GPS,51.5,-0.1\n"u8.CopyTo(buffer);
            return 14;
        }

        public void Write(byte[] data)
        {
        }

        public void Dispose() => Closed = true;
    }

    [Fact]
    public void Something_else_with_the_loaders_usb_id_that_never_stops_sending_is_given_up_on()
    {
        var device = new Chatty();
        var update = new BoardUpdate(device, new NoApp()) { Patience = Quick with { Ask = TimeSpan.FromMilliseconds(100) } };
        var watch = Stopwatch.StartNew();

        LoaderInfo? info = update.AskLoader(out string? problem);

        Assert.Null(info);
        Assert.Equal("it did not answer (no answer that fits came on COM40 in 0.1 s)", problem);
        Assert.True(device.Closed);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void A_load_onto_something_that_never_stops_sending_ends_and_says_so()
    {
        var device = new Chatty();
        var update = new BoardUpdate(device, new NoApp()) { Patience = Quick with { Load = TimeSpan.FromMilliseconds(100) } };

        UpdateResult result = update.Run(New);

        Assert.False(result.Ok);
        Assert.Equal(
            "The load did not go through: the board went away in the middle of it (the load was not over on COM40 in 0.1 s).",
            result.What);
        Assert.True(device.Closed);
    }

    [Fact]
    public void A_loader_another_program_holds_cannot_be_asked_and_says_so()
    {
        var board = new SimulatedBoard { LoaderHeld = true };

        LoaderInfo? info = Update(board, new NoApp()).AskLoader(out string? problem);

        Assert.Null(info);
        Assert.Contains("could not be opened", problem);
    }

    // ---- Cut before anything is sent ----------------------------------------------------

    [Fact]
    public void An_app_that_cannot_let_go_of_its_ports_sends_nothing()
    {
        var board = new SimulatedBoard(Old);
        var host = new NoApp { Refuses = "a calibration is running" };

        UpdateResult result = Update(board, host).Run(New);

        Assert.False(result.Ok);
        Assert.Equal("Nothing was sent: a calibration is running.", result.What);
        Assert.Equal("The board is as it was.", result.Board);
        Assert.True(board.FirmwareThere);
        Assert.Equal(0, board.Loader.LinesSent);
        Assert.Equal(0, host.TakeBackCalls);
    }

    [Fact]
    public void With_no_board_on_usb_nothing_is_sent_and_the_ports_are_taken_back()
    {
        var board = new SimulatedBoard(Old);
        board.Unplug();
        var host = new NoApp();

        UpdateResult result = Update(board, host).Run(New);

        Assert.False(result.Ok);
        Assert.Contains("no board on USB", result.What);
        Assert.Equal(1, host.TakeBackCalls);
    }

    [Fact]
    public void A_console_another_program_holds_ends_the_load_with_the_firmware_running()
    {
        var board = new SimulatedBoard(Old) { ConsoleHeld = true };
        using var app = new App(board);
        app.Linked("0.3.1");

        UpdateResult result = Update(board, app.Hold).Run(New);

        Assert.False(result.Ok);
        Assert.StartsWith("Nothing was sent: the board's console port could not be opened", result.What);
        Assert.StartsWith("The board runs as before.", result.Board);
        Assert.True(board.FirmwareThere);
        Assert.Equal(0, board.Loader.LinesSent);
        // The app has the board again without being told to.
        Assert.False(app.Gate.IsShut);
        app.Linked("0.3.1");
    }

    [Fact]
    public void Firmware_that_does_not_know_the_loader_command_is_left_running()
    {
        var board = new SimulatedBoard(Old) { FirmwareIgnoresLoader = true };
        board.PlugIn();

        UpdateResult result = Update(board, new NoApp()).Run(New);

        Assert.False(result.Ok);
        Assert.Contains("does not know the loader command", result.What);
        Assert.True(board.FirmwareThere);
        Assert.Equal(0, board.Loader.LinesSent);
    }

    [Fact]
    public void Firmware_from_before_the_loader_is_refused_by_its_version_and_not_asked()
    {
        var board = new SimulatedBoard(LoaderClientTests.MakeImage(0x2000, 3, "0.1.0"));
        var host = new NoApp();

        UpdateResult result = Update(board, host).Run(New, "0.1.0");

        Assert.False(result.Ok);
        Assert.Contains("from before the loader", result.What);
        Assert.Contains("make -C firmware/stm32 recover HUB=1", result.Board);
        // Asked, it would have gone into the chip's own loader.
        Assert.True(board.FirmwareThere);
        Assert.Equal(0, host.LetGoCalls);
    }

    [Fact]
    public void Firmware_from_before_the_loader_that_was_asked_anyway_is_reported_as_it_is()
    {
        var board = new SimulatedBoard(LoaderClientTests.MakeImage(0x2000, 3, "0.1.0"));

        UpdateResult result = Update(board, new NoApp()).Run(New);

        Assert.False(result.Ok);
        Assert.Contains("has gone into the chip's own loader", result.What);
        Assert.Contains("Unplug it and plug it in again", result.Board);
        Assert.False(board.FirmwareThere);
        Assert.False(board.LoaderThere);
        Assert.Equal(0, board.Loader.LinesSent);
        board.PlugIn();
        Assert.Equal("0.1.0", board.Running);
    }

    [Fact]
    public void A_board_unplugged_as_it_leaves_for_its_loader_has_had_nothing_sent()
    {
        var board = new SimulatedBoard(Old, TimeSpan.FromMilliseconds(20));
        WaitFor(() => board.FirmwareThere, "the firmware");
        board.FirmwareLeft += board.Unplug;

        UpdateResult result = Update(board, new NoApp()).Run(New);

        Assert.False(result.Ok);
        Assert.Contains("its loader did not appear", result.What);
        Assert.Contains("Its firmware was not touched", result.Board);
        Assert.Equal(0, board.Loader.LinesSent);
        board.PlugIn();
        WaitFor(() => board.Running == "0.3.1", "the old firmware after the replug");
    }

    [Fact]
    public void A_loader_port_another_program_holds_ends_the_load_with_nothing_changed()
    {
        var board = new SimulatedBoard(Old) { LoaderHeld = true };

        UpdateResult result = Update(board, new NoApp()).Run(New);

        Assert.False(result.Ok);
        Assert.StartsWith("Nothing was sent: the loader's port could not be opened", result.What);
        Assert.StartsWith("The board is in its loader, with its motors and button lights off. This load changed nothing on it.", result.Board);
        Assert.True(board.LoaderThere);
        Assert.True(board.Loader.Flash.AsSpan(0, Old.Length).SequenceEqual(Old));
    }

    // ---- Cut while it loads -------------------------------------------------------------

    /// <summary>
    /// The cable pulled at each line the PC sends in turn, from the first question to the
    /// order to run. Each time the result says so, the board plugged in again is the old
    /// firmware, the new firmware or the loader and never anything else, and the next load
    /// goes through.
    /// </summary>
    [Fact]
    public void The_cable_pulled_at_any_line_leaves_a_board_that_takes_the_next_load()
    {
        // Small, so that every line can have its turn: two pages and a little, in ten blocks.
        byte[] small = LoaderClientTests.MakeImage(0x904, 23, "0.3.2");
        var clean = new SimulatedBoard(Old);
        var unanswered = new BoardUpdate(clean, new NoApp()) { Patience = Quick with { Answer = TimeSpan.FromMilliseconds(20) } };
        Assert.Contains("has not answered the app", unanswered.Run(FirmwareImage.Parse(small)).What);
        // Two questions, the start, the blocks, the end, the order to run.
        int lines = clean.Loader.LinesSent;
        Assert.Equal(2 + 1 + 10 + 1 + 1, lines);
        var leftAs = new HashSet<string>();

        for (int cut = 0; cut < lines; cut++)
        {
            var board = new SimulatedBoard(Old);
            using var app = new App(board);
            app.Linked("0.3.1");
            int at = cut;
            board.Loader.Request = line =>
            {
                if (line != at)
                {
                    return LineFate.Arrives;
                }
                board.Unplug();
                return LineFate.Lost;
            };
            BoardUpdate update = Update(board, app.Hold);

            UpdateResult result = update.Run(FirmwareImage.Parse(small), "0.3.1");

            Assert.False(result.Ok, $"cut at line {cut}");
            Assert.False(board.FirmwareThere || board.LoaderThere);
            if (cut < lines - 2)
            {
                Assert.StartsWith("The load did not go through: the board went away in the middle of it", result.What);
                Assert.StartsWith("Plug it in again. It starts no firmware that is not whole", result.Board);
            }
            else if (cut == lines - 2)
            {
                // Every block was in; the board went before the loader had checked the whole.
                Assert.StartsWith("Every block of firmware 0.3.2 is in the board's flash, and the board went away before it was told to start it", result.What);
                Assert.StartsWith("Plug it in again: it starts the new firmware if that is whole", result.Board);
            }
            else
            {
                // Every block was in and checked; only the order to run did not arrive.
                Assert.StartsWith("Firmware 0.3.2 is loaded and checked, and is not on USB", result.What);
            }
            Assert.False(app.Gate.IsShut);

            board.PlugIn();
            if (board.FirmwareThere)
            {
                Assert.Contains(board.Running, new[] { "0.3.1", "0.3.2" });
                Assert.True(board.Loader.ImageChecksOut);
                leftAs.Add(board.Running!);
                app.Linked(board.Running!);
            }
            else
            {
                Assert.True(board.LoaderThere, $"cut at line {cut}");
                Assert.False(board.Loader.ImageChecksOut);
                leftAs.Add("loader");
                LoaderInfo? info = update.AskLoader(out _);
                Assert.Equal("NOFW", info!.Why);
            }

            UpdateResult again = update.Run(FirmwareImage.Parse(small), board.Running);
            Assert.True(again.Ok, $"after a cut at line {cut}: {again.What} {again.Board}");
            Assert.True(board.Loader.Flash.AsSpan(0, small.Length).SequenceEqual(small));
            Assert.Equal("0.3.2", app.Hold.Answer?.Firmware);
        }
        // All three were seen: cut early, cut part way, cut after the last block.
        Assert.Equal(["0.3.1", "0.3.2", "loader"], leftAs.Order());
    }

    [Fact]
    public void An_image_the_loader_refuses_leaves_the_old_firmware_running_and_linked()
    {
        var board = new SimulatedBoard(Old);
        using var app = new App(board);
        app.Linked("0.3.1");
        // The stack's start is outside RAM, which the app's own check of a file does not look at.
        byte[] file = LoaderClientTests.MakeImage(0x2000, 7, "0.3.2");
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(file, 0x08001000);
        LoaderClientTests.Seal(file);

        UpdateResult result = Update(board, app.Hold).Run(FirmwareImage.Parse(file), "0.3.1");

        Assert.False(result.Ok);
        Assert.StartsWith("The load did not go through: the loader refused the file", result.What);
        Assert.Equal("The firmware that was on the board is whole and was started again: the board runs as before.", result.Board);
        Assert.Equal(0, board.Loader.Erases);
        Assert.Equal("0.3.1", board.Running);
        app.Linked("0.3.1");
    }

    [Fact]
    public void Flash_that_will_not_take_the_image_leaves_the_board_in_its_loader_and_the_result_says_so()
    {
        // Every page is erased and then reads back wrong, so the old firmware is gone too.
        var board = new SimulatedBoard(Old);
        board.Loader.BadWrites = int.MaxValue;

        UpdateResult result = Update(board, new NoApp()).Run(New);

        Assert.False(result.Ok);
        Assert.StartsWith("The load did not go through:", result.What);
        Assert.StartsWith("The board is in its loader, with its motors and button lights off, and starts no firmware that is not whole.", result.Board);
        Assert.True(board.LoaderThere);
    }

    // ---- Cut after the load -------------------------------------------------------------

    [Fact]
    public void A_load_whose_end_is_never_answered_is_not_called_a_failure_when_the_image_is_whole()
    {
        // Every answer to END is lost: 2 questions, the start and 31 blocks were answered before it.
        var board = new SimulatedBoard(Old);
        using var app = new App(board);
        app.Linked("0.3.1");
        board.Loader.Reply = answer => answer is >= 34 and < 42 ? LineFate.Lost : LineFate.Arrives;

        UpdateResult result = Update(board, app.Hold).Run(New, "0.3.1");

        // The loader, asked again, says the image is whole, and runs it.
        Assert.True(result.Ok, result.What + " " + result.Board);
        Assert.Equal("0.3.2", board.Running);
        Assert.Equal("0.3.2", app.Hold.Answer?.Firmware);
    }

    [Fact]
    public void A_loader_that_takes_every_block_and_then_says_nothing_leaves_the_image_in_and_the_result_says_so()
    {
        var board = new SimulatedBoard(Old);
        int blocks = (NewBytes.Length + 255) / 256;
        board.Loader.Request = line =>
        {
            // Two questions, the start, the blocks: from the end of the load on it is deaf.
            board.Loader.Silent = line >= 3 + blocks;
            return LineFate.Arrives;
        };
        UpdateResult result = Update(board, new NoApp()).Run(New);

        Assert.False(result.Ok);
        Assert.True(board.Loader.Flash.AsSpan(0, NewBytes.Length).SequenceEqual(NewBytes));
        Assert.StartsWith("The load did not go through: the loader did not answer END", result.What);
        // Nothing checked the image, so nothing is said of it but that the loader starts none that is not whole.
        Assert.StartsWith("The board is in its loader, with its motors and button lights off, and starts no firmware that is not whole.", result.Board);
        board.PlugIn();
        Assert.Equal("0.3.2", board.Running);
    }

    [Fact]
    public void A_board_that_cannot_be_told_to_run_a_whole_image_is_reported_as_holding_it()
    {
        // END is answered; from RUN on the loader is deaf, and stays where it is.
        var board = new SimulatedBoard(Old);
        int blocks = (NewBytes.Length + 255) / 256;
        board.Loader.Request = line =>
        {
            board.Loader.Silent = line >= 3 + blocks + 1;
            return LineFate.Arrives;
        };
        UpdateResult result = Update(board, new NoApp()).Run(New);

        Assert.False(result.Ok);
        Assert.Equal(
            "Every block of firmware 0.3.2 is in the board's flash, and the board could not be told to start it (the loader did not answer RUN, sent 8 times).",
            result.What);
        Assert.StartsWith("The board is in its loader, with its motors and button lights off. Unplug it and plug it in again: it starts the new firmware", result.Board);
        Assert.True(board.LoaderThere);
        board.PlugIn();
        Assert.Equal("0.3.2", board.Running);
    }

    /// <summary>An app whose taking the board back does something to the board first.</summary>
    private sealed class Meddling(Action onTakeBack) : IBoardHost
    {
        public BoardAnswer? Answer => null;

        public string? LetGo() => null;

        public void TakeBack() => onTakeBack();
    }

    [Fact]
    public void New_firmware_that_leaves_usb_again_before_it_answers_is_not_said_to_be_running()
    {
        var board = new SimulatedBoard(Old);
        var update = new BoardUpdate(board, new Meddling(board.Unplug)) { Patience = Quick with { Answer = TimeSpan.FromMilliseconds(50) } };

        UpdateResult result = update.Run(New);

        Assert.False(result.Ok);
        Assert.Equal("Firmware 0.3.2 is loaded and was on USB, and has left it again without answering the app.", result.What);
        Assert.Equal("Unplug the board and plug it in again.", result.Board);
    }

    [Fact]
    public void New_firmware_that_falls_back_into_the_loader_before_it_answers_is_said_to_be_there()
    {
        var board = new SimulatedBoard(Old);
        var host = new Meddling(() =>
        {
            board.Hangs = _ => true;
            board.PlugIn();
        });
        var update = new BoardUpdate(board, host) { Patience = Quick with { Answer = TimeSpan.FromMilliseconds(50) } };

        UpdateResult result = update.Run(New);

        Assert.False(result.Ok);
        Assert.Equal("Firmware 0.3.2 is loaded and checked, and did not stay up: the board is back in its loader.", result.What);
    }

    [Fact]
    public void New_firmware_that_does_not_stay_up_ends_with_the_board_in_its_loader()
    {
        var board = new SimulatedBoard(Old) { Hangs = version => version == "0.3.2" };

        UpdateResult result = Update(board, new NoApp()).Run(New);

        Assert.False(result.Ok);
        Assert.Equal("Firmware 0.3.2 is loaded and checked, and did not stay up: the board is back in its loader.", result.What);
        Assert.Contains("Load other firmware", result.Board);
        Assert.True(board.LoaderThere);
        Assert.Equal("HUNG", Update(board, new NoApp()).AskLoader(out _)!.Why);
    }

    [Fact]
    public void New_firmware_that_does_not_stay_up_is_seen_as_soon_as_the_loader_is_back()
    {
        var board = new SimulatedBoard(Old, TimeSpan.FromMilliseconds(30)) { Hangs = version => version == "0.3.2" };
        WaitFor(() => board.FirmwareThere, "the firmware");
        var update = new BoardUpdate(board, new NoApp())
        {
            Patience = Quick with { Loader = TimeSpan.FromSeconds(5), Firmware = TimeSpan.FromSeconds(30) },
        };
        var watch = Stopwatch.StartNew();

        UpdateResult result = update.Run(New);

        Assert.Contains("did not stay up", result.What);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "it waited out the whole patience");
    }

    [Fact]
    public void A_board_on_0_4_3_that_the_app_cannot_use_is_updated_to_0_5_0_and_the_link_comes_back_usable()
    {
        // The case there is: the board answers HELLO as firmware 0.4.3 speaking protocol 3,
        // to an app that speaks 4 and carries 0.5.0. The page offers the update, the load
        // goes through with the app's real link, and the board then speaks the app's protocol.
        Assert.Equal(4, ProtocolConstants.Version);
        byte[] onBoard = LoaderClientTests.MakeImage(0x2C00, 21, "0.4.3");
        byte[] inApp = LoaderClientTests.MakeImage(0x1E10, 22, "0.5.0");
        var board = new SimulatedBoard(onBoard) { Speaks = version => version == "0.4.3" ? 3 : ProtocolConstants.Version };
        using var app = new App(board);
        app.Linked("0.4.3");
        Assert.Equal(new BoardAnswer(3, "0.4.3", ProtocolConstants.Channels), app.Hold.Answer);

        var carried = CarriedFirmware.Of(FirmwareImage.Parse(inApp), ProtocolConstants.Version);
        UpdateOffer offer = UpdateOffer.For(new BoardSeen(app.Hold.Answer), carried);
        Assert.Equal("Update the board", offer.Button);
        Assert.True(offer.Recommended);
        Assert.StartsWith("The board speaks protocol 3 and this app speaks 4, so the app cannot use it.", offer.Note);

        UpdateResult result = Update(board, app.Hold).Run(carried.Image!, "0.4.3");

        Assert.True(result.Ok, result.What + " " + result.Board);
        Assert.Equal("The board runs firmware 0.5.0.", result.What);
        Assert.Equal("0.5.0", board.Running);
        Assert.Equal(new BoardAnswer(ProtocolConstants.Version, "0.5.0", ProtocolConstants.Channels), app.Hold.Answer);
        Assert.False(app.Gate.IsShut);

        // And with the same firmware on both there is nothing left to offer.
        UpdateOffer after = UpdateOffer.For(new BoardSeen(app.Hold.Answer), carried);
        Assert.Null(after.Button);
        Assert.False(after.Alert);
    }

    [Fact]
    public void New_firmware_that_speaks_another_protocol_is_named_after_the_load()
    {
        var board = new SimulatedBoard(Old) { Speaks = version => version == "0.3.2" ? 3 : 2 };
        using var app = new App(board);
        app.Linked("0.3.1");

        UpdateResult result = new BoardUpdate(board, app.Hold) { Patience = Quick, AppProtocol = 2 }.Run(New, "0.3.1");

        Assert.False(result.Ok);
        Assert.Equal("Firmware 0.3.2 is loaded and running, and it speaks protocol 3 where this app speaks 2.", result.What);
        Assert.Equal("0.3.2", board.Running);
    }

    [Fact]
    public void New_firmware_whose_port_another_program_takes_is_reported_as_running_and_not_answering()
    {
        var board = new SimulatedBoard(Old);
        using var app = new App(board);
        app.Linked("0.3.1");
        board.FirmwareLeft += () => board.AppHeld = true;
        var update = new BoardUpdate(board, app.Hold) { Patience = Quick with { Answer = TimeSpan.FromMilliseconds(200) } };

        UpdateResult result = update.Run(New, "0.3.1");

        Assert.False(result.Ok);
        Assert.StartsWith("Firmware 0.3.2 is loaded and on USB, and has not answered the app", result.What);
        Assert.StartsWith("The board runs the new firmware.", result.Board);
        // The app keeps trying, and gets in when the other program lets go.
        board.AppHeld = false;
        app.Linked("0.3.2");
    }

    // ---- The wrong file -----------------------------------------------------------------

    [Fact]
    public void A_file_that_is_not_firmware_is_refused_before_anything_is_sent()
    {
        string folder = Path.Combine(Path.GetTempPath(), "faderunner-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string good = Path.Combine(folder, "faderunner.bin");
            File.WriteAllBytes(good, NewBytes);
            Assert.Equal("0.3.2", BoardUpdate.ReadFile(good, out string? none)!.Version);
            Assert.Null(none);

            string notes = Path.Combine(folder, "notes.bin");
            File.WriteAllBytes(notes, new byte[4096]);
            Assert.Null(BoardUpdate.ReadFile(notes, out string? why));
            Assert.Equal(
                "notes.bin is not firmware for this board: it has no faderunner header. Firmware built before the loader has none: build it again. Nothing was sent.",
                why);

            // The file for make recover: the loader, then the firmware 16 KB in.
            byte[] full = new byte[0x4000 + NewBytes.Length];
            NewBytes.CopyTo(full, 0x4000);
            string joined = Path.Combine(folder, "faderunner-full.bin");
            File.WriteAllBytes(joined, full);
            Assert.Null(BoardUpdate.ReadFile(joined, out why));
            Assert.Contains("the loader and the firmware together", why);
            Assert.EndsWith("Nothing was sent.", why);

            byte[] damaged = (byte[])NewBytes.Clone();
            damaged[0x400] ^= 0x01;
            string bad = Path.Combine(folder, "damaged.bin");
            File.WriteAllBytes(bad, damaged);
            Assert.Null(BoardUpdate.ReadFile(bad, out why));
            Assert.Contains("the file is damaged", why);

            Assert.Null(BoardUpdate.ReadFile(Path.Combine(folder, "missing.bin"), out why));
            Assert.StartsWith("missing.bin could not be read:", why);
            Assert.EndsWith("Nothing was sent.", why);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
