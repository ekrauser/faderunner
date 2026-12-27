using Faderunner.Core.Protocol;

namespace Faderunner.Core.Mixing;

/// <summary>
/// Keeps each fader showing what its source says, and passes on to the source what the
/// device reports. A source is a Windows program, the output device, the microphone, or
/// anything else that implements <see cref="IFaderSource"/>. The PC owns assignment, level,
/// mute and what each button and LED means; the device owns touch.
/// Not thread-safe: call every method from one thread.
/// </summary>
public sealed partial class MixerEngine
{
    public static readonly TimeSpan HelloInterval = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan PongTimeout = TimeSpan.FromSeconds(6);

    /// <summary>
    /// A button let go sooner than this is a short press, acted on at the release. One
    /// still down after this long is a long press, acted on then; its release does nothing.
    /// </summary>
    public static readonly TimeSpan LongPress = TimeSpan.FromMilliseconds(500);

    /// <summary>How long the master button's LED blinks after the master fader changes between output and microphone.</summary>
    public static readonly TimeSpan SwitchBlink = TimeSpan.FromMilliseconds(750);

    private readonly record struct View(bool Assigned, string Name, int Level, bool Muted, SlotKind Kind = SlotKind.Program);

    private readonly record struct LedState(LedMode Mode, int Brightness);

    private static readonly View Empty = new(false, string.Empty, 0, false);

    /// <summary>What the device does with a channel's LED after a SLOT, until it is told otherwise.</summary>
    private static readonly LedState DeviceLed = new(LedMode.FollowMute, ProtocolConstants.MaxBrightness);

    /// <summary>For how long after the last <see cref="Move"/> a fader stays where the window put it.</summary>
    public static readonly TimeSpan MoveSettle = TimeSpan.FromMilliseconds(300);

    /// <summary>The id of the ordinary mode, in which each fader has a source of its own.</summary>
    public const string MixerMode = "mixer";

    private readonly IAudioControl audio;
    private readonly IDeviceLink link;
    private readonly SlotAllocator allocator;
    private readonly Action<string> log;
    private readonly Dictionary<string, ProgramSource> programs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IFaderSource> sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DedicatedMode> modes = [];
    private readonly IFaderSource?[] bound = new IFaderSource?[ProtocolConstants.Channels];
    private readonly View[] desired = new View[ProtocolConstants.Channels];
    private readonly View?[] sent = new View?[ProtocolConstants.Channels];
    private readonly LedState[] sentLed = new LedState[ProtocolConstants.Channels];
    private readonly string[] sentText = new string[ProtocolConstants.Channels];
    private readonly bool[] touched = new bool[ProtocolConstants.Channels];
    private readonly IFaderSource?[] told = new IFaderSource?[ProtocolConstants.Channels]; // which source was told of a hand
    private readonly bool[] awaitingTouch = new bool[ProtocolConstants.Channels];
    private readonly DateTimeOffset?[] pressedAt = new DateTimeOffset?[ProtocolConstants.Channels];
    private readonly bool[] longFired = new bool[ProtocolConstants.Channels];
    private readonly LedMode?[] ledMode = new LedMode?[ProtocolConstants.Channels];
    private readonly DateTimeOffset?[] ledUntil = new DateTimeOffset?[ProtocolConstants.Channels];

    // Only for a source that settles: until when the fader keeps the hand's level.
    private readonly DateTimeOffset?[] settling = new DateTimeOffset?[ProtocolConstants.Channels];
    private readonly bool[] moved = new bool[ProtocolConstants.Channels];
    private readonly int[] bars = new int[ProtocolConstants.MeterBars];

    // The master fader has two layers: the default output device, and the microphone.
    private readonly OutputSource output;
    private readonly MicSource mic;
    private bool micLayer;

    private MixerSettings settings;
    private IReadOnlyDictionary<string, string> playing = new Dictionary<string, string>();
    private DedicatedMode? mode;
    private DateTimeOffset clock = DateTimeOffset.MinValue;

    private bool linkOpen;
    private bool connected;
    private bool metersQuiet = true;
    private DateTimeOffset lastHello = DateTimeOffset.MinValue;
    private DateTimeOffset lastPing = DateTimeOffset.MinValue;
    private DateTimeOffset lastPong = DateTimeOffset.MinValue;

    /// <param name="ledBrightness">How bright a lit button LED is, 0 to 100.</param>
    public MixerEngine(
        IAudioControl audio,
        IDeviceLink link,
        SlotAllocator allocator,
        Action<string>? log = null,
        int ledBrightness = ProtocolConstants.MaxBrightness)
    {
        if (allocator.Slots.Count != ProtocolConstants.Channels - 1)
        {
            throw new ArgumentException("The allocator must have one slot per program channel", nameof(allocator));
        }
        this.audio = audio;
        this.link = link;
        this.allocator = allocator;
        this.log = log ?? (_ => { });
        settings = new MixerSettings { Led = LedLook.Default with { Brightness = ledBrightness } };
        Array.Fill(desired, Empty);
        Array.Fill(sentText, string.Empty);
        output = new OutputSource(audio);
        mic = new MicSource(audio);
        AddSource(output);
        AddSource(mic);
        bound[ProtocolConstants.MasterChannel] = output;
    }

    /// <summary>Raised after anything a tray or test window might show has changed.</summary>
    public event Action? Changed;

    /// <summary>MIDI that a music program sent to the board's port, as it came.</summary>
    public event Action<byte[], DateTimeOffset>? MidiReceived;

    /// <summary>The board went, or starts afresh. What a program sent before is no longer known to hold.</summary>
    public event Action? DeviceForgotten;

    /// <summary>True once the device has answered the handshake.</summary>
    public bool Connected => connected;

    /// <summary>The device's firmware version, or null while none is connected.</summary>
    public string? Firmware { get; private set; }

    /// <summary>Why a device that answered is not being used, or null.</summary>
    public string? DeviceProblem { get; private set; }

    /// <summary>The protocol the board speaks, once it has answered; null while there is none.</summary>
    private int? speaks;

    /// <summary>The first protocol of a board with a MIDI port.</summary>
    private const int MidiSince = 4;

    /// <summary>A level meter is above nothing.</summary>
    public bool IsSounding => !Array.TrueForAll(bars, bar => bar == 0);

    /// <summary>The id of the mode that is on: <see cref="MixerMode"/> or a dedicated mode's.</summary>
    public string Mode => mode?.Id ?? MixerMode;

    /// <summary>True while the master fader is showing the microphone instead of the output device.</summary>
    public bool MasterIsMic => micLayer;

    public ChannelSnapshot GetChannel(int channel)
    {
        View view = desired[channel];
        string? key = channel == ProtocolConstants.MasterChannel ? null : bound[channel]?.Id;
        return new ChannelSnapshot(view.Assigned, view.Name, view.Level, view.Muted, touched[channel], key, view.Kind);
    }

    /// <summary>All of it at once, for a window. Safe to hand to another thread.</summary>
    public MixerSnapshot Snapshot()
    {
        var faders = new FaderView[ProtocolConstants.Channels];
        for (int channel = 0; channel < faders.Length; channel++)
        {
            View view = desired[channel];
            LedState led = LedOf(channel);
            faders[channel] = new FaderView(
                channel, view.Assigned, view.Name, view.Level, view.Muted, touched[channel], bound[channel]?.Id,
                led.Mode, led.Brightness, bars[channel * 2], bars[channel * 2 + 1], view.Kind)
            {
                Text = TextOf(channel),
            };
        }
        var running = programs.Values
            .OrderBy(p => p.State?.Name ?? p.Id, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new ProgramView(
                p.Id,
                p.State?.Name ?? p.Id,
                p.Active,
                allocator.SlotOf(p.Id) + 1,
                Enumerable.Range(0, ProtocolConstants.Channels - 1).Select(slot => allocator.Allowed(p.Id, slot)).ToArray()))
            .ToArray();
        return new MixerSnapshot(
            connected, Firmware, DeviceProblem, Mode, Modes, micLayer, output.State?.Name, mic.State?.Name, faders, running);
    }

    /// <summary>The mixer and the other modes there are, with why one does not work now.</summary>
    public IReadOnlyList<ModeView> Modes =>
        [new(MixerMode, "Mixer"), .. modes.Select(m => new ModeView(m.Id, m.Name, ProblemWith(m)))];

    // ---- What the faders control ----------------------------------------------------

    /// <summary>
    /// Makes a source known, so that <see cref="MixerSettings.Faders"/> can name it. It stays
    /// for good. A fader that was waiting for it has it from now.
    /// </summary>
    public void AddSource(IFaderSource source)
    {
        sources.Add(source.Id, source);
        source.Changed += () => OnSourceChanged(source);
        BindAll();
    }

    /// <summary>Makes a dedicated mode known. It is not switched to.</summary>
    public void AddMode(DedicatedMode added)
    {
        if (added.Id == MixerMode || modes.Any(m => m.Id == added.Id))
        {
            throw new ArgumentException("There is a mode called " + added.Id + " already", nameof(added));
        }
        modes.Add(added);
        foreach (IFaderSource source in added.Faders.OfType<IFaderSource>().Distinct())
        {
            source.Changed += () => OnSourceChanged(source);
        }
    }

    /// <summary>Why a mode is no use now, or null.</summary>
    private string? ProblemWith(DedicatedMode which) =>
        !which.NeedsBoard || connected ? null
        : speaks < MidiSince ? "The board's firmware has no MIDI port. Update the board on the App page."
        : speaks > ProtocolConstants.Version ? "The board's firmware is newer than this app. Update the app."
        : "No board is connected. MIDI goes through the board.";

    /// <summary>
    /// Switches mode. False, and nothing changes, for an id that is not known and for a mode
    /// that would not work now (<see cref="ModeView.Problem"/>).
    /// </summary>
    public bool SetMode(string id, DateTimeOffset now)
    {
        clock = now;
        DedicatedMode? wanted = modes.Find(m => m.Id == id);
        if (wanted is null ? id != MixerMode : wanted != mode && ProblemWith(wanted) is not null)
        {
            return false;
        }
        if (wanted != mode)
        {
            for (int channel = 0; channel < picks.Length; channel++)
            {
                EndPick(channel);
            }
            mode = wanted;
            log("Mode: " + (mode?.Name ?? "Mixer") + ".");
            BindAll();
            Changed?.Invoke();
        }
        return true;
    }

    /// <summary>New rules, taken up at once. Faders that they do not concern are left alone.</summary>
    public void Configure(MixerSettings wanted, DateTimeOffset now)
    {
        clock = now;
        settings = wanted;
        foreach (var (channel, id) in wanted.Faders)
        {
            // A light that is not there is not news: Home Assistant may offer it any moment.
            if (!sources.ContainsKey(id) && id != SourceIds.Programs && id != SourceIds.Nothing && !SourceIds.IsLight(id))
            {
                log($"Fader {channel} is set to \"{id}\", which this version does not know; it takes programs.");
            }
        }
        allocator.Configure(new AllocatorOptions
        {
            Pins = wanted.Pins.ToDictionary(pin => pin.Key, pin => pin.Value - 1, StringComparer.OrdinalIgnoreCase),
            Ignored = wanted.Ignored,
            Closed = Enumerable.Range(1, ProtocolConstants.Channels - 1).Where(ch => !TakesPrograms(ch)).Select(ch => ch - 1).ToArray(),
        });
        // One that was ignored until now has been kept up with all along, so it can be placed at once.
        foreach (ProgramSource program in programs.Values)
        {
            allocator.Upsert(program.Id, program.Active, now);
        }
        BindAll();
        for (int channel = 0; channel < ProtocolConstants.Channels; channel++)
        {
            Rebuild(channel);
            Sync(channel);
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Puts a program on a fader, 1 to 4, now. One that was there takes its old place if it
    /// had one. False if the settings keep that fader for something else.
    /// </summary>
    public bool PutOnFader(string key, int channel, DateTimeOffset now)
    {
        clock = now;
        if (!allocator.Put(key, channel - 1, out _))
        {
            return false;
        }
        BindAll();
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// A fader takes programs unless it is given something else. Something this version does
    /// not know counts as programs. A light does not, whether or not it is there: without its
    /// light the fader is empty, and no program moves in while Home Assistant is away.
    /// </summary>
    private bool TakesPrograms(int channel) =>
        !settings.Faders.TryGetValue(channel, out string? id)
        || (id != SourceIds.Nothing && !sources.ContainsKey(id) && !SourceIds.IsLight(id));

    private IFaderSource? SourceFor(int channel)
    {
        if (mode is not null)
        {
            return mode.NeedsBoard && !connected ? null : mode.Faders[channel];
        }
        if (channel == ProtocolConstants.MasterChannel)
        {
            return micLayer ? mic : output;
        }
        if (!TakesPrograms(channel))
        {
            return sources.GetValueOrDefault(settings.Faders[channel]);
        }
        return allocator.Slots[channel - 1] is string key ? programs.GetValueOrDefault(key) : null;
    }

    /// <summary>Gives every fader the source it should have now, where that is not the one it has.</summary>
    private void BindAll()
    {
        for (int channel = 0; channel < ProtocolConstants.Channels; channel++)
        {
            IFaderSource? source = SourceFor(channel);
            if (!ReferenceEquals(source, bound[channel]))
            {
                bound[channel] = source;
                ChangedHands(channel);
                Rebuild(channel);
                Sync(channel);
            }
        }
    }

    private void OnSourceChanged(IFaderSource source)
    {
        bool shown = false;
        for (int channel = 0; channel < ProtocolConstants.Channels; channel++)
        {
            if (ReferenceEquals(bound[channel], source))
            {
                shown = true;
                bool was = desired[channel].Assigned;
                Rebuild(channel);
                if (was != desired[channel].Assigned)
                {
                    // It came or went: a finger on the fader was not put there for what it shows now.
                    ChangedHands(channel);
                    Rebuild(channel);
                }
                Sync(channel);
            }
        }
        if (shown)
        {
            Changed?.Invoke();
        }
    }

    // ---- Windows side ---------------------------------------------------------------

    public void OnAudio(AudioEvent audioEvent, DateTimeOffset now)
    {
        clock = now;
        switch (audioEvent)
        {
            case MasterChanged m:
                output.Report(new SourceState(
                    string.IsNullOrWhiteSpace(m.Name) ? output.Title : m.Name, m.Volume, m.Muted));
                break;

            case MicChanged m:
                mic.Report(new SourceState(
                    string.IsNullOrWhiteSpace(m.Name) ? mic.Title : m.Name, m.Volume, m.Muted));
                break;

            case MicGone:
                if (micLayer)
                {
                    log("The recording device is gone; the master fader is back on the output.");
                    ShowLayer(toMic: false, now, blink: false);
                }
                mic.Report(null);
                break;

            case AppChanged a:
                if (!programs.TryGetValue(a.Key, out ProgramSource? program))
                {
                    program = new ProgramSource(audio, a.Key);
                    ProgramSource added = program;
                    program.Changed += () => OnSourceChanged(added);
                    programs[a.Key] = program;
                }
                program.Active = a.Active;
                allocator.Upsert(a.Key, a.Active, now);
                program.Report(new SourceState(
                    string.IsNullOrWhiteSpace(a.Name) ? a.Key : a.Name, a.Volume, a.Muted));
                BindAll();
                break;

            case AppRemoved r:
                programs.Remove(r.Key);
                allocator.Remove(r.Key);
                BindAll();
                break;

            case AudioReset:
                programs.Clear();
                allocator.Reset();
                BindAll();
                break;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// What Windows says is playing: every media session there is, whenever one comes, goes
    /// or changes. A program's fader shows its track as the display's second line.
    /// </summary>
    public void OnMedia(IReadOnlyList<MediaSession> sessions, DateTimeOffset now)
    {
        clock = now;
        playing = NowPlaying.Lines(sessions);
        for (int channel = 0; channel < ProtocolConstants.Channels; channel++)
        {
            Sync(channel);
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// A fader's second line: what its program is playing, what the source itself has to say
    /// there, or empty.
    /// </summary>
    private string TextOf(int channel) =>
        picks[channel] is Pick pick ? HintOf(pick)
        : !desired[channel].Assigned || bound[channel] is not IFaderSource source ? string.Empty
        : source is not ProgramSource ? Codec.CleanSecondLine(source.Text)
        : settings.NowPlaying ? playing.GetValueOrDefault(source.Id, string.Empty)
        : string.Empty;

    /// <summary>
    /// The level meters, read about 30 times a second. Sent on to the device while anything
    /// is sounding, and once more when everything has gone quiet.
    /// </summary>
    public void OnMeters(MeterReading reading)
    {
        output.Peak = reading.Master;
        mic.Peak = reading.Mic;
        foreach (ProgramSource program in programs.Values)
        {
            program.Peak = reading.Apps.GetValueOrDefault(program.Id);
        }
        for (int channel = 0; channel < ProtocolConstants.Channels; channel++)
        {
            StereoPeak peak = picks[channel] is null && desired[channel].Assigned && !desired[channel].Muted && bound[channel] is IFaderSource source
                ? source.Peak
                : default;
            bars[channel * 2] = ProtocolConstants.ToMeter(peak.Left);
            bars[channel * 2 + 1] = ProtocolConstants.ToMeter(peak.Right);
        }
        if (!connected)
        {
            return;
        }

        bool quiet = !settings.Meters || Array.TrueForAll(bars, bar => bar == 0);
        if (quiet && metersQuiet)
        {
            return;
        }
        metersQuiet = quiet;
        link.Send(new Meter(quiet ? new int[ProtocolConstants.MeterBars] : bars));
    }

    // ---- Device side ----------------------------------------------------------------

    public void OnLinkOpened(DateTimeOffset now)
    {
        linkOpen = true;
        connected = false;
        speaks = null;
        Firmware = null;
        DeviceProblem = null;
        ForgetDevice();
        BindAll();
        lastHello = DateTimeOffset.MinValue;
        Tick(now);
        Changed?.Invoke();
    }

    public void OnLinkClosed()
    {
        linkOpen = false;
        connected = false;
        speaks = null;
        Firmware = null;
        DeviceProblem = null;
        ForgetDevice();
        BindAll();
        Changed?.Invoke();
    }

    public void OnDevice(Message message, DateTimeOffset now)
    {
        clock = now;
        switch (message)
        {
            case DeviceHello h:
                speaks = h.ProtocolVersion;
                if (h.ProtocolVersion != ProtocolConstants.Version)
                {
                    log($"Device speaks protocol {h.ProtocolVersion}, this app speaks {ProtocolConstants.Version}; ignoring it.");
                    DeviceProblem = $"The board speaks protocol {h.ProtocolVersion} and this app speaks {ProtocolConstants.Version}.";
                    connected = false;
                    BindAll();
                    break;
                }
                if (h.Channels != ProtocolConstants.Channels)
                {
                    log($"Device reports {h.Channels} channels, expected {ProtocolConstants.Channels}; ignoring it.");
                    DeviceProblem = $"The board reports {h.Channels} channels and this app expects {ProtocolConstants.Channels}.";
                    connected = false;
                    BindAll();
                    break;
                }
                log($"Device connected, firmware {h.Firmware}.");
                connected = true;
                Firmware = h.Firmware;
                DeviceProblem = null;
                lastPong = now;
                lastPing = now;
                ForgetDevice();
                BindAll();
                for (int ch = 0; ch < ProtocolConstants.Channels; ch++)
                {
                    Sync(ch);
                }
                break;

            case Pong:
                lastPong = now;
                break;

            case Touch t when connected:
                touched[t.Channel] = t.Touched;
                if (t.Touched)
                {
                    // A fresh touch: from here the fader's position is meant for what it shows now.
                    awaitingTouch[t.Channel] = false;
                    moved[t.Channel] = false;
                    TellTouch(t.Channel, true);
                }
                else if (desired[t.Channel].Assigned)
                {
                    if (moved[t.Channel] && bound[t.Channel] is { Settle: var settle } && settle > TimeSpan.Zero)
                    {
                        settling[t.Channel] = now + settle;
                    }
                    moved[t.Channel] = false;
                    TellTouch(t.Channel, false);
                    // The fader settles on whatever its source ended up with.
                    link.Send(new Level(t.Channel, desired[t.Channel].Level));
                    if (sent[t.Channel] is View s)
                    {
                        sent[t.Channel] = s with { Level = desired[t.Channel].Level };
                    }
                }
                break;

            case Position p when connected:
                if (!desired[p.Channel].Assigned || awaitingTouch[p.Channel] || picks[p.Channel] is not null)
                {
                    // Nothing on this fader, or it changed hands under a finger: where that
                    // finger is says nothing about the new owner's volume. While its button is
                    // choosing, the lever sets nothing.
                    break;
                }
                // The device is at this level already, so it is never sent back.
                desired[p.Channel] = desired[p.Channel] with { Level = p.Value };
                if (sent[p.Channel] is View known)
                {
                    sent[p.Channel] = known with { Level = p.Value };
                }
                moved[p.Channel] = true;
                bound[p.Channel]?.SetVolume(ProtocolConstants.ToVolume(p.Value));
                break;

            case Button b when connected:
                if (b.Pressed)
                {
                    // An empty fader's button can still choose what goes on it.
                    if (desired[b.Channel].Assigned || CanPick(b.Channel) || mode?.Pressed is not null)
                    {
                        pressedAt[b.Channel] = now;
                        longFired[b.Channel] = false;
                    }
                }
                else if (pressedAt[b.Channel] is DateTimeOffset since)
                {
                    pressedAt[b.Channel] = null;
                    if (longFired[b.Channel])
                    {
                        break; // already acted on while it was held
                    }
                    if (now - since >= LongPress)
                    {
                        LongPressed(b.Channel, now);
                    }
                    else
                    {
                        ShortPressed(b.Channel, now);
                    }
                }
                break;

            case MidiBytes m when connected:
                MidiReceived?.Invoke(m.Bytes.ToArray(), now);
                break;

            case Log l:
                log("Device: " + l.Text);
                break;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Call often, 20 times a second or more: runs the handshake and the keep-alive, notices
    /// a button held long enough to be a long press, and ends a timed LED pattern.
    /// </summary>
    public void Tick(DateTimeOffset now)
    {
        clock = now;
        Settle(now); // the window can move a fader with no board there
        if (!linkOpen)
        {
            return;
        }
        if (!connected)
        {
            if (now - lastHello >= HelloInterval)
            {
                lastHello = now;
                link.Send(new Hello(ProtocolConstants.Version));
            }
            return;
        }
        if (now - lastPong > PongTimeout)
        {
            log("Device stopped answering; reconnecting.");
            connected = false;
            speaks = null;
            Firmware = null;
            ForgetDevice();
            BindAll();
            link.Reset();
            Changed?.Invoke();
            return;
        }

        bool changed = false;
        for (int channel = 0; channel < ProtocolConstants.Channels; channel++)
        {
            if (pressedAt[channel] is DateTimeOffset since && !longFired[channel] && now - since >= LongPress)
            {
                longFired[channel] = true;
                LongPressed(channel, now);
                changed = true;
            }
            if (picks[channel] is Pick pick && now >= pick.Until && pressedAt[channel] is null)
            {
                EndPick(channel);
                changed = true;
            }
            if (ledUntil[channel] is DateTimeOffset until && now >= until)
            {
                ledMode[channel] = null;
                ledUntil[channel] = null;
                Sync(channel);
            }
        }
        if (changed)
        {
            Changed?.Invoke();
        }

        if (now - lastPing >= PingInterval)
        {
            lastPing = now;
            link.Send(new Ping());
        }
    }

    /// <summary>A fader that was moved follows its source again, once the answers to the hand are in.</summary>
    private void Settle(DateTimeOffset now)
    {
        bool changed = false;
        for (int channel = 0; channel < ProtocolConstants.Channels; channel++)
        {
            if (settling[channel] is DateTimeOffset settled && now >= settled)
            {
                settling[channel] = null;
                if (!touched[channel])
                {
                    TellTouch(channel, false); // the window's hand; a real one says so itself
                }
                Rebuild(channel);
                Sync(channel);
                changed = true;
            }
        }
        if (changed)
        {
            Changed?.Invoke();
        }
    }

    // ---- The window's own hand on a fader -------------------------------------------

    /// <summary>
    /// Puts a fader where it was dragged to in the window: its source is set and the motor
    /// follows. False, and nothing changes, for an empty fader, one whose button is choosing,
    /// and one with a hand on it, which knows better.
    /// </summary>
    public bool Move(int channel, int level, DateTimeOffset now)
    {
        clock = now;
        if (!desired[channel].Assigned || touched[channel] || picks[channel] is not null || bound[channel] is not IFaderSource source)
        {
            return false;
        }
        level = Math.Clamp(level, 0, ProtocolConstants.MaxLevel);
        desired[channel] = desired[channel] with { Level = level };
        // Answers to the places it was dragged through are still on their way, and would pull it back.
        settling[channel] = now + (source.Settle > MoveSettle ? source.Settle : MoveSettle);
        TellTouch(channel, true); // until it settles
        source.SetVolume(ProtocolConstants.ToVolume(level));
        Sync(channel);
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// The window's press of a fader's button: mutes what is on it, or turns a light off, and
    /// back, or does what the mode that is on has the button do. False, and nothing changes,
    /// for an empty fader and one whose button is choosing.
    /// </summary>
    public bool ToggleMute(int channel, DateTimeOffset now)
    {
        clock = now;
        if (PressedInMode(channel, false))
        {
            Changed?.Invoke();
            return true;
        }
        if (!desired[channel].Assigned || picks[channel] is not null || bound[channel] is not IFaderSource source)
        {
            return false;
        }
        // The source is told; the display and LED follow when it reports the change.
        source.SetMuted(!desired[channel].Muted);
        Changed?.Invoke();
        return true;
    }

    /// <summary>The window's long press of a button, in a mode that has a use for one. False in the mixer, whose window has its own ways.</summary>
    public bool HoldButton(int channel, DateTimeOffset now)
    {
        clock = now;
        if (!PressedInMode(channel, true))
        {
            return false;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Sets a source by its id, on a fader or not. One that is on a fader is moved there, so
    /// that the motor follows, and a hand on that fader wins. False if nothing changed.
    /// </summary>
    public bool MoveSource(string id, int level, DateTimeOffset now)
    {
        clock = now;
        int[] on = Enumerable.Range(0, ProtocolConstants.Channels)
            .Where(channel => string.Equals(bound[channel]?.Id, id, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (on.Length > 0)
        {
            return !on.Any(channel => touched[channel]) && on.Count(channel => Move(channel, level, now)) > 0;
        }
        if (!sources.TryGetValue(id, out IFaderSource? source) || source.State is null)
        {
            return false;
        }
        source.SetVolume(ProtocolConstants.ToVolume(Math.Clamp(level, 0, ProtocolConstants.MaxLevel)));
        return true;
    }

    /// <summary>Mutes a source by its id, or turns a light off, and back. False if it is not there.</summary>
    public bool ToggleSource(string id, DateTimeOffset now)
    {
        clock = now;
        if (!sources.TryGetValue(id, out IFaderSource? source) || source.State is not SourceState state)
        {
            return false;
        }
        source.SetMuted(!state.Muted);
        return true;
    }

    // ---- The master fader's two layers ----------------------------------------------

    /// <summary>
    /// Moves the master fader between the output device and the microphone. Returns false,
    /// and changes nothing, when there is no recording device to switch to.
    /// </summary>
    public bool ToggleMasterLayer(DateTimeOffset now)
    {
        clock = now;
        bool switched = SwitchLayer(now);
        if (switched)
        {
            Changed?.Invoke();
        }
        return switched;
    }

    private bool SwitchLayer(DateTimeOffset now)
    {
        if (!micLayer && mic.State is null)
        {
            log("No recording device: the master fader stays on the output.");
            return false;
        }
        ShowLayer(!micLayer, now, blink: true);
        log(micLayer ? "Master fader: microphone." : "Master fader: output.");
        return true;
    }

    private void ShowLayer(bool toMic, DateTimeOffset now, bool blink)
    {
        micLayer = toMic;
        if (mode is not null)
        {
            return; // out of sight until the mode ends
        }
        bound[ProtocolConstants.MasterChannel] = toMic ? mic : output;
        ChangedHands(ProtocolConstants.MasterChannel);
        Rebuild(ProtocolConstants.MasterChannel);
        // Said in full even if the two names happen to match, so the device starts the layer clean.
        sent[ProtocolConstants.MasterChannel] = null;
        if (blink)
        {
            ledMode[ProtocolConstants.MasterChannel] = LedMode.BlinkFast;
            ledUntil[ProtocolConstants.MasterChannel] = now + SwitchBlink;
        }
        Sync(ProtocolConstants.MasterChannel);
    }

    // ---- Button LEDs ----------------------------------------------------------------

    /// <summary>
    /// Takes a button LED away from showing the mute. It stays that way until
    /// <see cref="ClearLed"/>, until the given time, or until the fader is given to
    /// something else.
    /// </summary>
    public void SetLed(int channel, LedMode mode, DateTimeOffset? until = null)
    {
        ledMode[channel] = mode;
        ledUntil[channel] = until;
        Sync(channel);
    }

    /// <summary>Puts a button LED back to showing the mute.</summary>
    public void ClearLed(int channel)
    {
        ledMode[channel] = null;
        ledUntil[channel] = null;
        Sync(channel);
    }

    // ---- Internals ------------------------------------------------------------------

    private bool CanPick(int channel) => mode is null && channel != ProtocolConstants.MasterChannel;

    private void ShortPressed(int channel, DateTimeOffset now)
    {
        if (picks[channel] is not null)
        {
            NextPick(channel, now);
            return;
        }
        ToggleMute(channel, now);
    }

    /// <summary>The mode that is on has the first say about a button. True if it took the press.</summary>
    private bool PressedInMode(int channel, bool isLong)
    {
        if (mode is not { Pressed: { } pressed } || ProblemWith(mode) is not null)
        {
            return false;
        }
        PressResult result = pressed(channel, isLong);
        if (result == PressResult.NewHands)
        {
            for (int each = 0; each < ProtocolConstants.Channels; each++)
            {
                ChangedHands(each);
                Rebuild(each);
                Sync(each);
            }
        }
        return result != PressResult.NotTaken;
    }

    private void LongPressed(int channel, DateTimeOffset now)
    {
        if (PressedInMode(channel, true))
        {
            return;
        }
        if (channel == ProtocolConstants.MasterChannel && mode is null)
        {
            SwitchLayer(now);
        }
        else if (picks[channel] is not null)
        {
            TakePick(channel, now);
        }
        else if (CanPick(channel))
        {
            StartPick(channel, now);
        }
    }

    /// <summary>Everything the app believed about the device, for a fresh start.</summary>
    private void ForgetDevice()
    {
        for (int channel = 0; channel < told.Length; channel++)
        {
            TellTouch(channel, false);
        }
        Array.Clear(sent);
        Array.Clear(touched);
        Array.Clear(awaitingTouch);
        Array.Clear(pressedAt);
        Array.Clear(longFired);
        Array.Clear(moved);
        Array.Clear(settling);
        for (int channel = 0; channel < picks.Length; channel++)
        {
            if (picks[channel] is not null)
            {
                picks[channel] = null;
                Rebuild(channel);
            }
        }
        metersQuiet = true;
        DeviceForgotten?.Invoke();
    }

    /// <summary>MIDI for the program that has the board's port open: whole messages. Nothing goes without a board.</summary>
    public void SendMidi(byte[] messages)
    {
        if (connected)
        {
            link.Send(new MidiBytes(messages));
        }
    }

    /// <summary>The source on a fader hears of a hand once, and of its going once, from whichever source had it.</summary>
    private void TellTouch(int channel, bool on)
    {
        IFaderSource? wanted = on && desired[channel].Assigned ? bound[channel] : null;
        if (!ReferenceEquals(told[channel], wanted))
        {
            told[channel]?.SetTouched(false);
            told[channel] = wanted;
            wanted?.SetTouched(true);
        }
    }

    /// <summary>
    /// A fader now controls something else. A finger still on it, or on its button, was put
    /// there for the old owner: its position is ignored until it touches again, and its
    /// press is dropped.
    /// </summary>
    private void ChangedHands(int channel)
    {
        TellTouch(channel, false);
        touched[channel] = false;
        awaitingTouch[channel] = true;
        pressedAt[channel] = null;
        ledMode[channel] = null;
        ledUntil[channel] = null;
        moved[channel] = false;
        settling[channel] = null;
    }

    /// <summary>Works out what a fader should show from its source and the settings.</summary>
    private void Rebuild(int channel)
    {
        if (picks[channel] is Pick pick)
        {
            desired[channel] = new View(true, Codec.CleanName(pick.Shown.Name), pick.Level, false, pick.Shown.Kind);
            return;
        }
        if (bound[channel] is not IFaderSource source || source.State is not SourceState state)
        {
            desired[channel] = Empty;
            return;
        }
        string name = settings.Names.TryGetValue(source.Id, out string? given) && !string.IsNullOrWhiteSpace(given)
            ? given
            : state.Name;
        int level = ProtocolConstants.ToLevel(state.Volume);
        if (settling[channel] is not null || (touched[channel] && moved[channel] && source.Settle > TimeSpan.Zero))
        {
            // An answer to an earlier position of the hand may still be on its way in.
            level = desired[channel].Level;
        }
        desired[channel] = new View(true, Codec.CleanName(name), level, state.Muted, source.Kind);
    }

    private LedState LedOf(int channel)
    {
        if (picks[channel] is not null)
        {
            return new LedState(LedMode.Pulse, ProtocolConstants.MaxBrightness);
        }
        View view = desired[channel];
        bool marked = LedLook.Marks(view.Kind, view.Muted);
        (LedMode usual, int brightness) = settings.Led.For(view.Assigned, marked);
        return ledMode[channel] is LedMode taken
            ? new LedState(taken, Math.Clamp(settings.Led.Brightness, 0, ProtocolConstants.MaxBrightness))
            : new LedState(usual, brightness);
    }

    /// <summary>Sends the least that brings the device in line with what Windows says.</summary>
    private void Sync(int channel)
    {
        if (!connected)
        {
            return;
        }
        View want = desired[channel];
        if (sent[channel] is not View have || have.Assigned != want.Assigned || have.Name != want.Name || have.Kind != want.Kind)
        {
            link.Send(new Slot(channel, want.Assigned, want.Level, want.Muted, want.Name, want.Kind));
            sent[channel] = want;
            sentLed[channel] = DeviceLed;
            sentText[channel] = string.Empty; // a SLOT clears the second line on the device
        }
        else
        {
            if (have.Level != want.Level && !touched[channel])
            {
                link.Send(new Level(channel, want.Level));
                have = have with { Level = want.Level };
            }
            if (have.Muted != want.Muted)
            {
                link.Send(new Mute(channel, want.Muted));
                have = have with { Muted = want.Muted };
            }
            sent[channel] = have;
        }

        LedState led = LedOf(channel);
        if (sentLed[channel] != led)
        {
            link.Send(new Led(channel, led.Mode, led.Brightness));
            sentLed[channel] = led;
        }

        string text = TextOf(channel);
        if (sentText[channel] != text)
        {
            link.Send(new SecondLine(channel, text));
            sentText[channel] = text;
        }
    }
}
