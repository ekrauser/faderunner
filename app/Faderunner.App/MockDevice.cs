using System.Diagnostics;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;
// Windows Forms has its own Message and Button; here they mean the protocol's.
using Button = Faderunner.Core.Protocol.Button;
using Message = Faderunner.Core.Protocol.Message;

namespace Faderunner.App;

/// <summary>
/// Stands in for the board. It behaves as docs/protocol.md says the
/// firmware will, and every message in both directions goes through the real encoder,
/// framer and decoder, so the wire format is exercised too. The LED patterns and the
/// meter's fall and peak hold copy firmware/components/fr_core/src/fr_device.c.
/// </summary>
internal sealed class MockDevice : IDeviceLink
{
    public readonly record struct Strip(
        bool Assigned, string Name, int Level, bool Muted, bool Touched, LedMode Led, int Brightness, string Text,
        SlotKind Kind = SlotKind.Program);

    /// <summary>One meter bar as drawn: its length and its peak mark, 0 to 100.</summary>
    public readonly record struct Bar(int Shown, int Peak);

    private const long MeterStaleMs = 250;
    private const double MeterFallMs = 1200;
    private const long MeterHoldMs = 1000;

    private static readonly Strip Blank =
        new(false, string.Empty, 0, false, false, LedMode.FollowMute, ProtocolConstants.MaxBrightness, string.Empty);

    private readonly object gate = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Strip[] strips = new Strip[ProtocolConstants.Channels];
    private readonly bool[] pressed = new bool[ProtocolConstants.Channels];
    private readonly int[] meterTarget = new int[ProtocolConstants.MeterBars];
    private readonly double[] meterShown = new double[ProtocolConstants.MeterBars];
    private readonly double[] meterPeak = new double[ProtocolConstants.MeterBars];
    private readonly long[] meterPeakAt = new long[ProtocolConstants.MeterBars];
    private readonly LineFramer fromPc = new();
    private readonly LineFramer fromDevice = new();
    private long meterAt = long.MinValue / 2;
    private long meterStepAt;
    private bool linked;
    private bool present = true;
    private string firmware = "mock";
    private int protocol = ProtocolConstants.Version;

    public MockDevice()
    {
        Array.Fill(strips, Blank);
    }

    /// <summary>A message from the device to the PC. Raised on whichever thread caused it.</summary>
    public event Action<Message>? Received;

    /// <summary>What the strips show has changed. Not raised for the meters: those are read on a timer.</summary>
    public event Action? Changed;

    /// <summary>The engine asked for the link to be dropped and reopened.</summary>
    public event Action? LinkReset;

    /// <summary>The board has left USB, as it does for its loader: nothing is answered until it is back.</summary>
    public event Action? Gone;

    /// <summary>MIDI from the app, for the program that has the port open. Raised on the thread that sent it.</summary>
    public event Action<byte[]>? ToProgram;

    /// <summary>The board is on USB again, and waits for HELLO.</summary>
    public event Action? Back;

    /// <summary>What it answers HELLO with: what the firmware calls itself.</summary>
    public string Firmware
    {
        get
        {
            lock (gate)
            {
                return firmware;
            }
        }
        set
        {
            lock (gate)
            {
                firmware = value;
            }
        }
    }

    /// <summary>The board leaves USB. Everything it showed is gone.</summary>
    public void Leave()
    {
        lock (gate)
        {
            if (!present)
            {
                return;
            }
            present = false;
            linked = false;
            Array.Fill(strips, Blank);
            Array.Clear(pressed);
            ClearMeters();
            fromPc.Reset();
            fromDevice.Reset();
        }
        Changed?.Invoke();
        Gone?.Invoke();
    }

    /// <summary>The board comes back, running this firmware, which speaks this version of the protocol.</summary>
    public void Return(string runs, int speaks)
    {
        lock (gate)
        {
            present = true;
            firmware = runs;
            protocol = speaks;
        }
        Back?.Invoke();
    }

    public bool Linked
    {
        get
        {
            lock (gate)
            {
                return linked;
            }
        }
    }

    /// <summary>Its firmware has a MIDI port, as every firmware since protocol 4.</summary>
    public bool HasMidi
    {
        get
        {
            lock (gate)
            {
                return protocol >= 4;
            }
        }
    }

    /// <summary>
    /// A program sends to the MIDI port. The firmware passes it on as it comes, cut wherever a
    /// line is full, and throws it away while no app is linked.
    /// </summary>
    public void FromProgram(byte[] bytes)
    {
        foreach (byte[] part in bytes.Chunk(ProtocolConstants.MaxMidiBytes))
        {
            if (Linked && HasMidi)
            {
                Emit(new MidiBytes(part));
            }
        }
    }

    public Strip[] Snapshot()
    {
        lock (gate)
        {
            return (Strip[])strips.Clone();
        }
    }

    /// <summary>How bright a button LED is right now, 0 to 100.</summary>
    public int LedNow(int channel)
    {
        lock (gate)
        {
            if (!linked)
            {
                return 0;
            }
            Strip strip = strips[channel];
            long now = clock.ElapsedMilliseconds;
            switch (strip.Led)
            {
                case LedMode.FollowMute:
                    return strip.Assigned && LedLook.Marks(strip.Kind, strip.Muted) ? strip.Brightness : 0;
                case LedMode.On:
                    return strip.Brightness;
                case LedMode.BlinkSlow:
                    return now % 1000 < 500 ? strip.Brightness : 0;
                case LedMode.BlinkFast:
                    return now % 250 < 125 ? strip.Brightness : 0;
                case LedMode.Pulse:
                    long t = now % 2000;
                    return (int)(strip.Brightness * (t < 1000 ? t : 2000 - t) / 1000);
                default:
                    return 0;
            }
        }
    }

    /// <summary>
    /// Moves the meter bars on and returns them, left then right for each channel. A bar
    /// rises at once and falls at a fixed rate; its peak mark holds, then falls. Call once
    /// per frame.
    /// </summary>
    public Bar[] StepMeters()
    {
        lock (gate)
        {
            long now = clock.ElapsedMilliseconds;
            double fall = Math.Min(now - meterStepAt, MeterFallMs) * ProtocolConstants.MaxMeter / MeterFallMs;
            meterStepAt = now;
            bool stale = !linked || now - meterAt > MeterStaleMs;
            var bars = new Bar[ProtocolConstants.MeterBars];
            for (int i = 0; i < bars.Length; i++)
            {
                // A light and a controller make no sound: they have no meter, whatever is sent for them.
                double target = stale || !strips[i / 2].Assigned || strips[i / 2].Kind is SlotKind.Light or SlotKind.Controller ? 0 : meterTarget[i];
                meterShown[i] = Math.Max(target, Math.Max(0, meterShown[i] - fall));
                if (meterShown[i] >= meterPeak[i])
                {
                    meterPeak[i] = meterShown[i];
                    meterPeakAt[i] = now;
                }
                else if (now - meterPeakAt[i] > MeterHoldMs)
                {
                    meterPeak[i] = Math.Max(meterShown[i], Math.Max(0, meterPeak[i] - fall));
                }
                bars[i] = new Bar((int)Math.Ceiling(meterShown[i]), (int)Math.Ceiling(meterPeak[i]));
            }
            return bars;
        }
    }

    // ---- PC to device -----------------------------------------------------------------

    public void Send(Message message)
    {
        Message? decoded = null;
        lock (gate)
        {
            if (!present)
            {
                return;
            }
            fromPc.Feed(Codec.Encode(message), line => Codec.TryDecode(line, out decoded));
        }
        if (decoded is null)
        {
            return;
        }

        Message? reply = null;
        byte[]? midi = null;
        bool changed = true;
        lock (gate)
        {
            switch (decoded)
            {
                case Hello h:
                    // A fresh start, and answered whatever the version, as the firmware does.
                    Array.Fill(strips, Blank);
                    ClearMeters();
                    linked = h.ProtocolVersion == protocol;
                    reply = new DeviceHello(protocol, firmware, ProtocolConstants.Channels);
                    break;
                case Slot s when linked:
                    // A new program on a strip: the fader parks at its level, nothing is touching it,
                    // and its LED, second line and meter start from scratch.
                    strips[s.Channel] = Blank with
                    {
                        Assigned = s.Assigned,
                        Name = s.Assigned ? s.Name : string.Empty,
                        Level = s.Assigned ? s.Level : 0,
                        Muted = s.Assigned && s.Muted,
                        Kind = s.Assigned ? s.Kind : SlotKind.Program,
                    };
                    ClearMeter(s.Channel);
                    break;
                case Level l when linked && strips[l.Channel].Assigned && !strips[l.Channel].Touched:
                    // The "motor" gets there instantly.
                    strips[l.Channel] = strips[l.Channel] with { Level = l.Value };
                    break;
                case Mute m when linked && strips[m.Channel].Assigned:
                    strips[m.Channel] = strips[m.Channel] with { Muted = m.Muted };
                    break;
                case Led l when linked:
                    strips[l.Channel] = strips[l.Channel] with { Led = l.Mode, Brightness = l.Brightness };
                    break;
                case SecondLine t when linked && strips[t.Channel].Assigned:
                    strips[t.Channel] = strips[t.Channel] with { Text = t.Text };
                    break;
                case Meter m when linked:
                    for (int i = 0; i < meterTarget.Length; i++)
                    {
                        meterTarget[i] = m.Bars[i];
                    }
                    meterAt = clock.ElapsedMilliseconds;
                    changed = false;
                    break;
                case MidiBytes m when linked:
                    midi = m.Bytes.ToArray();
                    changed = false;
                    break;
                case Ping:
                    reply = new Pong();
                    changed = false;
                    break;
                default:
                    changed = false;
                    break;
            }
        }
        if (reply is not null)
        {
            Emit(reply);
        }
        if (midi is not null)
        {
            ToProgram?.Invoke(midi);
        }
        if (changed)
        {
            Changed?.Invoke();
        }
    }

    public void Reset()
    {
        lock (gate)
        {
            linked = false;
            Array.Fill(strips, Blank);
            Array.Clear(pressed);
            ClearMeters();
            fromPc.Reset();
            fromDevice.Reset();
        }
        Changed?.Invoke();
        LinkReset?.Invoke();
    }

    private void ClearMeters()
    {
        for (int channel = 0; channel < ProtocolConstants.Channels; channel++)
        {
            ClearMeter(channel);
        }
        meterAt = long.MinValue / 2;
    }

    private void ClearMeter(int channel)
    {
        for (int i = channel * 2; i < channel * 2 + 2; i++)
        {
            meterTarget[i] = 0;
            meterShown[i] = 0;
            meterPeak[i] = 0;
        }
    }

    // ---- What a person does to the hardware -------------------------------------------

    public void TouchDown(int channel)
    {
        lock (gate)
        {
            if (!linked || strips[channel].Touched)
            {
                return;
            }
            strips[channel] = strips[channel] with { Touched = true };
        }
        Emit(new Touch(channel, true));
    }

    public void Move(int channel, int level)
    {
        lock (gate)
        {
            if (!linked || !strips[channel].Touched)
            {
                return;
            }
            strips[channel] = strips[channel] with { Level = level };
        }
        Emit(new Position(channel, level));
    }

    public void TouchUp(int channel)
    {
        int level;
        lock (gate)
        {
            if (!linked || !strips[channel].Touched)
            {
                return;
            }
            level = strips[channel].Level;
            strips[channel] = strips[channel] with { Touched = false };
        }
        Emit(new Position(channel, level));
        Emit(new Touch(channel, false));
    }

    /// <summary>The button went down. Reported once, however often this is called while it is down.</summary>
    public void ButtonDown(int channel) => SetButton(channel, true);

    public void ButtonUp(int channel) => SetButton(channel, false);

    private void SetButton(int channel, bool down)
    {
        lock (gate)
        {
            if (pressed[channel] == down)
            {
                return;
            }
            pressed[channel] = down;
            if (!linked)
            {
                return;
            }
        }
        Emit(new Button(channel, down));
    }

    private void Emit(Message message)
    {
        Message? decoded = null;
        lock (gate)
        {
            fromDevice.Feed(Codec.Encode(message), line => Codec.TryDecode(line, out decoded));
        }
        if (decoded is not null)
        {
            Received?.Invoke(decoded);
        }
    }
}
