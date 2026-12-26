using System.Text;
using Faderunner.Core.Link;

namespace Faderunner.Core.Bench;

public enum ConsoleStatus
{
    /// <summary>Not wanted: the port is not held, and another program can have it.</summary>
    Closed,

    /// <summary>No board on USB.</summary>
    NoBoard,

    /// <summary>The board is there and its console port cannot be opened.</summary>
    InUse,

    /// <summary>Open, and waiting for the board to introduce itself and list its settings.</summary>
    Reading,

    Ready,
}

/// <summary>One of the board's settings.</summary>
/// <param name="InUse">What the board runs with now.</param>
/// <param name="Saved">
/// What is in its flash, as far as this session has seen. Null until something has been
/// saved: the console has no way to ask for it.
/// </param>
public sealed record BoardSetting(string Name, int InUse, int? Saved, bool ChangedHere);

/// <summary>One fader's calibration as the board has it.</summary>
/// <param name="State">The state word of the board's report: "rest", "hand", "move", "CUT", "cal", "----"; empty before the first.</param>
/// <param name="Result">How a calibration asked for here ended, for a person; null if none has.</param>
public sealed record BoardFader(bool Calibrated, int Low, int High, bool Flipped, string State, int Level, bool Calibrating, string? Result, bool ResultIsGood);

/// <summary>What the console has told, at one moment. Safe to read on any thread.</summary>
public sealed record ConsoleSnapshot(
    ConsoleStatus Status,
    string? Port,
    string? Problem,
    string? Firmware,
    string? LastReset,
    string? Supply,
    bool? MotorSupplyOn,
    string? Fault,
    IReadOnlyList<bool>? Displays,
    IReadOnlyList<BoardSetting> Settings,
    IReadOnlyList<BoardFader> Faders,
    bool Calibrating,
    bool Busy,
    bool Unsaved,
    DateTime? SavedAt,
    string? Notice,
    bool NoticeIsError);

/// <summary>
/// Works the board's text console, its second serial port, for the calibration page. It
/// holds the port only between <see cref="Open"/> and <see cref="Close"/>, so that a
/// terminal or a firmware load can have it the rest of the time.
///
/// One command is under way at a time, and the next is sent when it has been answered or
/// has run out of time. Nothing is believed before the board's heading: text left over from
/// the last program that had the port can come first (docs/firmware.md, "On the board").
/// </summary>
public sealed class BoardConsole : IDisposable
{
    private const int Faders = 5;

    private sealed record Command(string Text, TimeSpan Limit, Kind Kind, string? Name = null, int Fader = -1);

    private enum Kind
    {
        Heading,
        Show,
        Set,
        Save,
        Defaults,
        Calibrate,
    }

    private static readonly BoardFader NoFader = new(false, 0, 0, false, string.Empty, 0, false, null, false);

    private readonly Func<IDevicePort?> open;
    private readonly Action<string> log;
    private readonly TimeSpan retry;
    private readonly TimeSpan answerIn;
    private readonly object gate = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly List<Command> waiting = [];
    private readonly List<BoardSetting> settings = [];
    private readonly BoardFader[] faders = new BoardFader[Faders];
    private readonly HashSet<string> heard = [];
    private Thread? thread;
    private bool wanted;
    private bool stopping;

    private ConsoleStatus status = ConsoleStatus.Closed;
    private string? port;
    private string? problem;
    private string? firmware;
    private string? lastReset;
    private string? supply;
    private string? fault;
    private string? faultHeard;
    private bool? boost;
    private IReadOnlyList<bool>? displays;
    private DateTime? savedAt;
    private string? notice;
    private bool noticeIsError;
    private bool defaultsUnsaved;
    private Command? current;
    private DateTime deadline;
    private int calibrationsLeft;

    /// <param name="open">Opens the console's port. Null when no board is there; throws when its port cannot be opened.</param>
    /// <param name="answerIn">How long an ordinary command may take to be answered.</param>
    public BoardConsole(Func<IDevicePort?> open, Action<string>? log = null, TimeSpan? retry = null, TimeSpan? answerIn = null)
    {
        this.open = open;
        this.log = log ?? (_ => { });
        this.retry = retry ?? TimeSpan.FromSeconds(1);
        this.answerIn = answerIn ?? TimeSpan.FromSeconds(4);
        Array.Fill(faders, NoFader);
    }

    /// <summary>Something in <see cref="Snapshot"/> is different. Raised on the console's own thread, or the caller's.</summary>
    public event Action? Changed;

    public ConsoleSnapshot Snapshot()
    {
        lock (gate)
        {
            return new ConsoleSnapshot(
                status, port, problem, firmware, lastReset, supply, boost, fault, displays,
                settings.ToArray(), (BoardFader[])faders.Clone(),
                current?.Kind == Kind.Calibrate || waiting.Any(c => c.Kind == Kind.Calibrate),
                current is not null || waiting.Count > 0,
                defaultsUnsaved || settings.Any(s => s.ChangedHere),
                savedAt, notice, noticeIsError);
        }
    }

    /// <summary>Takes the port, now and again after a replug, until <see cref="Close"/>.</summary>
    public void Open()
    {
        lock (gate)
        {
            wanted = true;
            if (thread is null)
            {
                thread = new Thread(Run) { IsBackground = true, Name = "board console" };
                thread.Start();
            }
        }
        wake.Set();
    }

    /// <summary>
    /// Lets the port go, within a quarter of a second. A calibration that is under way is
    /// seen out first: the board finishes it whether or not anyone is listening.
    /// </summary>
    public void Close()
    {
        lock (gate)
        {
            wanted = false;
        }
        wake.Set();
    }

    /// <summary>Changes a setting. The board uses it at once and forgets it at the next reset unless it is saved.</summary>
    public void Set(string name, int value) =>
        Ask(new Command(FormattableString.Invariant($"set {name} {value}"), answerIn, Kind.Set, name));

    /// <summary>Writes every setting and calibration in use to the board's flash.</summary>
    public void Save() => Ask(new Command("save", answerIn, Kind.Save));

    /// <summary>Puts back the settings the firmware was built with. Calibrations stay.</summary>
    public void Defaults()
    {
        Ask(new Command("defaults", answerIn, Kind.Defaults));
        Ask(new Command("show", answerIn, Kind.Show));
    }

    /// <summary>Asks for every setting and calibration again.</summary>
    public void Read() => Ask(new Command("show", answerIn, Kind.Show));

    /// <summary>
    /// Drives a fader (0 is the master), or all five for -1, to both ends of its travel. The
    /// board saves the result itself, and with it every setting then in use.
    /// </summary>
    public void Calibrate(int fader)
    {
        int count = fader < 0 ? Faders : 1;
        int search;
        lock (gate)
        {
            search = settings.Find(s => s.Name == "calmax")?.InUse ?? 4000;
        }
        Ask(new Command(
            "cal " + (fader < 0 ? "all" : ConsoleLine.FaderWord(fader)),
            TimeSpan.FromMilliseconds((2 * search + 2000) * count) + answerIn, Kind.Calibrate, null, fader));
    }

    public void Dispose()
    {
        Thread? running;
        lock (gate)
        {
            wanted = false;
            stopping = true;
            running = thread;
        }
        wake.Set();
        if (running is not null && running != Thread.CurrentThread)
        {
            running.Join(TimeSpan.FromSeconds(3));
        }
    }

    private void Ask(Command command)
    {
        lock (gate)
        {
            if (status != ConsoleStatus.Ready || (command.Kind == Kind.Calibrate && (current?.Kind == Kind.Calibrate || waiting.Any(c => c.Kind == Kind.Calibrate))))
            {
                return;
            }
            waiting.Add(command);
        }
        Changed?.Invoke();
    }

    // ---- The console's thread -------------------------------------------------------

    private void Run()
    {
        string? lastProblem = null;
        while (true)
        {
            lock (gate)
            {
                if (stopping)
                {
                    return;
                }
            }
            if (!Wanted())
            {
                Become(ConsoleStatus.Closed, null);
                wake.WaitOne();
                continue;
            }
            IDevicePort? opened = null;
            try
            {
                opened = open();
                if (opened is null)
                {
                    Become(ConsoleStatus.NoBoard, null);
                }
                else
                {
                    lastProblem = null;
                    Serve(opened);
                }
            }
            catch (Exception ex)
            {
                Become(opened is null ? ConsoleStatus.InUse : ConsoleStatus.NoBoard, ex.Message);
                if (ex.Message != lastProblem)
                {
                    lastProblem = ex.Message;
                    log("Board console: " + ex.Message);
                }
            }
            finally
            {
                try
                {
                    opened?.Dispose();
                }
                catch (Exception)
                {
                    // A port whose board has gone can refuse even to close.
                }
            }
            wake.WaitOne(Wanted() ? retry : TimeSpan.Zero);
        }
    }

    private bool Wanted()
    {
        lock (gate)
        {
            return wanted && !stopping;
        }
    }

    private bool KeepGoing()
    {
        lock (gate)
        {
            return !stopping && (wanted || current?.Kind is Kind.Calibrate or Kind.Save);
        }
    }

    private void Serve(IDevicePort from)
    {
        lock (gate)
        {
            port = from.Name;
            settings.Clear();
            Array.Fill(faders, NoFader);
            waiting.Clear();
            current = null;
            firmware = lastReset = supply = fault = faultHeard = notice = null;
            boost = null;
            displays = null;
            savedAt = null;
            defaultsUnsaved = false;
        }
        Become(ConsoleStatus.Reading, null);

        byte[] buffer = new byte[256];
        var line = new StringBuilder();
        bool introduced = false;
        DateTime askAgain = DateTime.UtcNow + answerIn / 4;
        while (KeepGoing())
        {
            int count = from.Read(buffer);
            for (int i = 0; i < count; i++)
            {
                if (buffer[i] == (byte)'\n')
                {
                    ConsoleLine? told = ConsoleLine.Parse(line.ToString());
                    line.Clear();
                    if (told is ConsoleLine.Heading)
                    {
                        introduced = true;
                    }
                    if (told is not null && introduced)
                    {
                        Take(told);
                        Changed?.Invoke();
                    }
                }
                else if (line.Length < 400)
                {
                    line.Append((char)buffer[i]);
                }
            }
            if (!introduced)
            {
                // The heading comes by itself when the port opens. If it was lost, ask.
                if (DateTime.UtcNow >= askAgain)
                {
                    askAgain = DateTime.UtcNow + answerIn;
                    from.Write("i\r"u8.ToArray());
                }
                continue;
            }
            Step(from);
        }
    }

    /// <summary>Gives up on a command that has had its time, and sends the next.</summary>
    private void Step(IDevicePort to)
    {
        Command? send = null;
        bool changed = false;
        lock (gate)
        {
            if (current is not null && DateTime.UtcNow > deadline)
            {
                if (current.Kind == Kind.Show && status == ConsoleStatus.Reading)
                {
                    waiting.Insert(0, current); // nothing can be shown without it
                    Say("The board has not listed its settings yet. Asking again.", true);
                }
                else
                {
                    Say(current.Kind == Kind.Calibrate
                        ? "The board did not report how the calibration ended."
                        : $"The board did not answer \"{current.Text}\".", true);
                }
                Finish();
                changed = true;
            }
            if (current is null && waiting.Count > 0)
            {
                current = send = waiting[0];
                waiting.RemoveAt(0);
                deadline = DateTime.UtcNow + send.Limit;
                if (send.Kind == Kind.Show)
                {
                    heard.Clear();
                }
                if (send.Kind == Kind.Calibrate)
                {
                    calibrationsLeft = send.Fader < 0 ? Faders : 1;
                    notice = null;
                    for (int f = 0; f < Faders; f++)
                    {
                        if (send.Fader < 0 || send.Fader == f)
                        {
                            faders[f] = faders[f] with { Calibrating = true, Result = null };
                        }
                    }
                }
                changed = true;
            }
        }
        if (send is not null)
        {
            to.Write(Encoding.ASCII.GetBytes(send.Text + "\r"));
        }
        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private void Take(ConsoleLine told)
    {
        lock (gate)
        {
            switch (told)
            {
                case ConsoleLine.Heading h:
                    firmware = h.Firmware;
                    lastReset = h.LastReset;
                    if (status == ConsoleStatus.Reading && current?.Kind != Kind.Show && !waiting.Any(c => c.Kind == Kind.Show))
                    {
                        waiting.Add(new Command("show", answerIn, Kind.Show));
                    }
                    break;

                case ConsoleLine.Setting s when current?.Kind == Kind.Show:
                    heard.Add(s.Name);
                    Put(s.Name, s.Value, changedHere: false);
                    break;

                case ConsoleLine.Stops c when current?.Kind == Kind.Show:
                    faders[c.Fader] = faders[c.Fader] with { Calibrated = c.Calibrated, Low = c.Low, High = c.High, Flipped = c.Flipped };
                    if (c.Fader == 0)
                    {
                        // The list's last line. A list with no settings in it was not heard whole.
                        if (heard.Count > 0)
                        {
                            settings.RemoveAll(s => !heard.Contains(s.Name));
                            if (status == ConsoleStatus.Reading)
                            {
                                status = ConsoleStatus.Ready;
                                problem = null;
                                notice = null;
                            }
                            Finish();
                        }
                    }
                    break;

                case ConsoleLine.SettingIs s:
                    Put(s.Name, s.Value, changedHere: true);
                    if (current is { Kind: Kind.Set } set && set.Name == s.Name)
                    {
                        Say($"{Tuning.Find(s.Name)?.Label ?? s.Name} is {s.Value} now. It is lost at the next reset unless you save it.", false);
                        Finish();
                    }
                    break;

                case ConsoleLine.NoSuchSetting n when current?.Kind == Kind.Set:
                    Say($"The board has no setting called {n.Name}.", true);
                    Finish();
                    break;

                case ConsoleLine.DefaultsBack:
                    defaultsUnsaved = true;
                    if (current?.Kind == Kind.Defaults)
                    {
                        Say("The firmware's own settings are in use. They are lost at the next reset unless you save them.", false);
                        Finish();
                    }
                    break;

                case ConsoleLine.Saved s:
                    if (s.Ok)
                    {
                        // Whoever asked for it, the board writes everything that is in use.
                        savedAt = DateTime.Now;
                        defaultsUnsaved = false;
                        for (int i = 0; i < settings.Count; i++)
                        {
                            settings[i] = settings[i] with { Saved = settings[i].InUse, ChangedHere = false };
                        }
                    }
                    if (current?.Kind == Kind.Save || !s.Ok)
                    {
                        Say(s.Ok ? "Saved to the board." : "The board could not save: its flash did not read back as written.", !s.Ok);
                    }
                    if (current?.Kind == Kind.Save)
                    {
                        Finish();
                    }
                    break;

                case ConsoleLine.CalibrationRefused r when current?.Kind == Kind.Calibrate:
                    Say(r.Why, true);
                    Finish();
                    break;

                case ConsoleLine.CalibrationEnded e:
                    BoardFader had = faders[e.Fader];
                    faders[e.Fader] = e.Why is null
                        ? had with { Calibrated = true, Low = e.Low, High = e.High, Calibrating = false, Result = "Calibrated", ResultIsGood = true }
                        : had with { Calibrating = false, Result = Capital(e.Why), ResultIsGood = false };
                    if (current is { Kind: Kind.Calibrate } cal && (cal.Fader < 0 || cal.Fader == e.Fader) && --calibrationsLeft <= 0)
                    {
                        Finish();
                    }
                    break;

                case ConsoleLine.NotACommand n when current is not null:
                    Say($"The board did not know \"{n.Text}\". Its firmware may be older than this app.", true);
                    Finish();
                    break;

                case ConsoleLine.FaderStates f:
                    for (int i = 0; i < Faders; i++)
                    {
                        faders[i] = faders[i] with { State = f.Faders[i].State, Level = f.Faders[i].Level };
                    }
                    break;

                case ConsoleLine.Displays d:
                    displays = d.Present;
                    // The fault line is printed only while there is one, before this line.
                    fault = faultHeard;
                    break;

                case ConsoleLine.ReportStart r:
                    supply = r.Supply;
                    faultHeard = null;
                    break;

                case ConsoleLine.Boost b:
                    boost = b.On;
                    break;

                case ConsoleLine.Fault f:
                    faultHeard = fault = f.Text;
                    break;
            }
        }
    }

    private void Put(string name, int value, bool changedHere)
    {
        int at = settings.FindIndex(s => s.Name == name);
        if (at < 0)
        {
            settings.Add(new BoardSetting(name, value, null, changedHere));
            return;
        }
        BoardSetting had = settings[at];
        bool differs = had.Saved is int saved ? saved != value : had.ChangedHere || had.InUse != value;
        settings[at] = had with { InUse = value, ChangedHere = differs };
    }

    private void Say(string text, bool isError)
    {
        notice = text;
        noticeIsError = isError;
    }

    private void Finish()
    {
        if (current?.Kind == Kind.Calibrate)
        {
            for (int f = 0; f < Faders; f++)
            {
                faders[f] = faders[f] with { Calibrating = false };
            }
        }
        current = null;
    }

    private void Become(ConsoleStatus now, string? why)
    {
        lock (gate)
        {
            if (status == now && problem == why)
            {
                return;
            }
            status = now;
            problem = why;
            if (now is not ConsoleStatus.Reading and not ConsoleStatus.Ready)
            {
                port = null;
                current = null;
                waiting.Clear();
            }
        }
        Changed?.Invoke();
    }

    private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}
