using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Faderunner.Core.Link;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Tests;

public class DeviceLinkTests
{
    /// <summary>Short, so that a test which waits for a second look does not take a second.</summary>
    private static readonly TimeSpan Retry = TimeSpan.FromMilliseconds(10);

    private static void WaitFor(Func<bool> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "Timed out waiting for: " + what);
            Thread.Sleep(2);
        }
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static string Line(Message message) => Encoding.UTF8.GetString(Codec.Encode(message));

    /// <summary>A serial port that a test drives from the device's end.</summary>
    private class FakePort(string name = "COM9") : IDevicePort
    {
        private readonly BlockingCollection<byte[]> incoming = new();
        private readonly object gate = new();
        private readonly List<byte> written = [];
        private readonly ManualResetEventSlim takingData = new(true);
        private volatile bool broken;
        private volatile bool writesFail;
        private volatile bool disposed;

        public string Name { get; } = name;

        public bool Disposed => disposed;

        /// <summary>Everything written to the port so far.</summary>
        public string Written
        {
            get
            {
                lock (gate)
                {
                    return Encoding.UTF8.GetString(written.ToArray());
                }
            }
        }

        public string[] Lines => Written.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        /// <summary>The device sends these bytes; they arrive in one read.</summary>
        public void Says(byte[] bytes) => incoming.Add(bytes);

        public void Says(string text) => Says(Ascii(text));

        /// <summary>The device is unplugged: every read from now on fails.</summary>
        public void Break() => broken = true;

        public void FailWrites() => writesFail = true;

        /// <summary>The device stops taking data: a write waits until the port is closed.</summary>
        public void StopTakingData() => takingData.Reset();

        public int Read(byte[] buffer)
        {
            if (broken)
            {
                throw new IOException("A device attached to the system is not functioning.");
            }
            if (!incoming.TryTake(out byte[]? chunk, 20))
            {
                return 0;
            }
            chunk.CopyTo(buffer, 0);
            return chunk.Length;
        }

        public virtual void Write(byte[] data)
        {
            takingData.Wait();
            if (writesFail)
            {
                throw new TimeoutException("The write timed out.");
            }
            lock (gate)
            {
                written.AddRange(data);
            }
        }

        public void Dispose()
        {
            disposed = true;
            takingData.Set();
        }
    }

    /// <summary>A port with the device's side of the handshake behind it, as fr_core answers.</summary>
    private sealed class AnsweringPort(string name) : FakePort(name)
    {
        public override void Write(byte[] data)
        {
            base.Write(data);
            string line = Encoding.UTF8.GetString(data);
            if (line.StartsWith("HELLO,", StringComparison.Ordinal))
            {
                Says(Codec.Encode(new DeviceHello(ProtocolConstants.Version, "bring-up 2", ProtocolConstants.Channels)));
            }
            else if (line.StartsWith("PING*", StringComparison.Ordinal))
            {
                Says(Codec.Encode(new Pong()));
            }
        }
    }

    /// <summary>A link under test, with everything it reported, in order.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly object gate = new();
        private readonly List<string> events = [];
        private readonly List<string> log = [];
        private readonly ConcurrentQueue<Func<IDevicePort?>> answers = new();
        private int looks;

        public Rig()
        {
            Link = new DeviceLink(Open, Log, Retry);
            Link.Opened += () => Note("opened");
            Link.Closed += () => Note("closed");
            Link.Received += message => Note(Codec.Body(message));
        }

        public DeviceLink Link { get; }

        /// <summary>How many times the link has looked for the device.</summary>
        public int Looks => Volatile.Read(ref looks);

        public string[] Events
        {
            get
            {
                lock (gate)
                {
                    return events.ToArray();
                }
            }
        }

        public string[] LogLines
        {
            get
            {
                lock (gate)
                {
                    return log.ToArray();
                }
            }
        }

        public int Count(string what) => Events.Count(e => e == what);

        /// <summary>What the next look finds. With nothing queued the device is not there.</summary>
        public void NextLook(Func<IDevicePort?> answer) => answers.Enqueue(answer);

        public FakePort Plug(FakePort? port = null)
        {
            port ??= new FakePort();
            NextLook(() => port);
            return port;
        }

        private IDevicePort? Open()
        {
            Interlocked.Increment(ref looks);
            return answers.TryDequeue(out Func<IDevicePort?>? answer) ? answer() : null;
        }

        private void Note(string what)
        {
            lock (gate)
            {
                events.Add(what);
            }
        }

        private void Log(string line)
        {
            lock (gate)
            {
                log.Add(line);
            }
        }

        public void Dispose() => Link.Dispose();
    }

    [Fact]
    public void Opens_the_port_when_the_device_is_there()
    {
        using var rig = new Rig();
        rig.Plug(new FakePort("COM3"));
        Assert.Null(rig.Link.PortName);

        rig.Link.Start();

        WaitFor(() => rig.Count("opened") == 1, "the port to open");
        Assert.Equal("COM3", rig.Link.PortName);
        Assert.Contains("Device port COM3 opened.", rig.LogLines);
    }

    [Fact]
    public void Keeps_looking_until_the_device_appears_and_says_nothing_meanwhile()
    {
        using var rig = new Rig();
        rig.Link.Start();
        WaitFor(() => rig.Looks >= 5, "five looks for a device that is not there");
        Assert.Empty(rig.Events);
        Assert.Empty(rig.LogLines);

        rig.Plug();

        WaitFor(() => rig.Count("opened") == 1, "the port to open");
    }

    [Fact]
    public void A_port_that_cannot_be_opened_is_logged_once_and_tried_again()
    {
        using var rig = new Rig();
        for (int i = 0; i < 4; i++)
        {
            rig.NextLook(() => throw new UnauthorizedAccessException("Access to the path 'COM3' is denied."));
        }
        FakePort port = rig.Plug();

        rig.Link.Start();

        WaitFor(() => rig.Count("opened") == 1, "the port to open once the other program lets go");
        Assert.False(port.Disposed);
        Assert.Single(rig.LogLines, line => line.Contains("Access to the path 'COM3' is denied."));
    }

    [Fact]
    public void Turns_what_the_device_sends_into_messages()
    {
        using var rig = new Rig();
        FakePort port = rig.Plug();
        rig.Link.Start();
        WaitFor(() => rig.Count("opened") == 1, "the port to open");

        // A line in two pieces, two lines in one piece, a line ending in CR LF.
        port.Says("HELLO,4,bring-");
        port.Says("up 2,5*" + Crc("HELLO,4,bring-up 2,5") + "\n");
        port.Says("PONG*D687\nTOUCH,3,1*" + Crc("TOUCH,3,1") + "\n");
        port.Says("POS,3,417*" + Crc("POS,3,417") + "\r\n");
        // Lines that must be dropped: a wrong checksum, no checksum, an unknown type.
        port.Says("PONG*0000\n");
        port.Says("PONG\n");
        port.Says("WHAT,1*" + Crc("WHAT,1") + "\n");
        port.Says("BTN,0,1*" + Crc("BTN,0,1") + "\n");

        WaitFor(() => rig.Events.Contains("BTN,0,1"), "the last message");
        Assert.Equal(
            ["opened", "HELLO,4,bring-up 2,5", "PONG", "TOUCH,3,1", "POS,3,417", "BTN,0,1"],
            rig.Events);
    }

    [Fact]
    public void Sends_a_message_as_one_protocol_line()
    {
        using var rig = new Rig();
        FakePort port = rig.Plug();
        rig.Link.Start();
        WaitFor(() => rig.Count("opened") == 1, "the port to open");

        rig.Link.Send(new Level(2, 575));
        rig.Link.Send(new Ping());

        // The first is the example in docs/protocol.md.
        WaitFor(() => port.Written == "LVL,2,575*ECC8\nPING*" + Crc("PING") + "\n", "both lines, in order");
    }

    [Fact]
    public void A_message_sent_with_no_port_open_is_dropped()
    {
        using var rig = new Rig();
        rig.Link.Send(new Ping());
        rig.Link.Reset();
        rig.Link.Start();
        rig.Link.Send(new Ping());
        FakePort port = rig.Plug();
        WaitFor(() => rig.Count("opened") == 1, "the port to open");

        rig.Link.Send(new Level(1, 10));

        WaitFor(() => port.Written.Length > 0, "the first line");
        Assert.Equal(Line(new Level(1, 10)), port.Written);
    }

    [Fact]
    public void A_port_that_fails_is_closed_and_the_device_is_found_again()
    {
        using var rig = new Rig();
        FakePort first = rig.Plug(new FakePort("COM3"));
        rig.Link.Start();
        WaitFor(() => rig.Count("opened") == 1, "the port to open");

        // Unplugged half way through a line.
        first.Says("PON");
        Thread.Sleep(50);
        first.Break();

        WaitFor(() => rig.Count("closed") == 1, "the port to close");
        Assert.True(first.Disposed);
        Assert.Null(rig.Link.PortName);
        Assert.Contains(rig.LogLines, line => line.StartsWith("Device port COM3 closed: A device attached", StringComparison.Ordinal));

        FakePort second = rig.Plug(new FakePort("COM3"));
        WaitFor(() => rig.Count("opened") == 2, "the port to open again");

        // The half line is not joined to what the device says next.
        second.Says("G*D687\n");
        second.Says("PONG*D687\n");
        rig.Link.Send(new Ping());

        WaitFor(() => second.Written.Length > 0 && rig.Events.Contains("PONG"), "traffic both ways on the new port");
        Assert.Equal(["opened", "closed", "opened", "PONG"], rig.Events);
        Assert.Equal(string.Empty, first.Written);
    }

    [Fact]
    public void Reset_closes_the_port_and_opens_it_again()
    {
        using var rig = new Rig();
        FakePort first = rig.Plug();
        FakePort second = rig.Plug();
        rig.Link.Start();
        WaitFor(() => rig.Count("opened") == 1, "the port to open");

        rig.Link.Reset();

        WaitFor(() => rig.Count("opened") == 2, "the port to open again");
        Assert.True(first.Disposed);
        Assert.False(second.Disposed);
        Assert.Equal(["opened", "closed", "opened"], rig.Events);
        Assert.Contains(rig.LogLines, line => line.Contains("closed: the app asked for a fresh connection"));
    }

    [Fact]
    public void A_write_that_fails_closes_the_port()
    {
        using var rig = new Rig();
        FakePort port = rig.Plug();
        rig.Link.Start();
        WaitFor(() => rig.Count("opened") == 1, "the port to open");

        port.FailWrites();
        rig.Link.Send(new Ping());

        WaitFor(() => rig.Count("closed") == 1, "the port to close");
        Assert.True(port.Disposed);
        Assert.Contains(rig.LogLines, line => line.Contains("closed: The write timed out."));
    }

    [Fact]
    public void A_device_that_takes_nothing_is_dropped_when_too_much_is_waiting()
    {
        using var rig = new Rig();
        FakePort port = rig.Plug();
        rig.Link.Start();
        WaitFor(() => rig.Count("opened") == 1, "the port to open");

        port.StopTakingData();
        // One is held by the stuck write, the rest fill the queue, and one more does not fit.
        for (int i = 0; i < DeviceLink.MaxWaiting + 2; i++)
        {
            rig.Link.Send(new Ping());
        }

        WaitFor(() => rig.Count("closed") == 1, "the port to close");
        Assert.True(port.Disposed);
        Assert.Contains(rig.LogLines, line => line.Contains("closed: the device stopped taking data"));
    }

    [Fact]
    public void Dispose_closes_the_port_and_stops_looking()
    {
        var rig = new Rig();
        FakePort port = rig.Plug();
        rig.Link.Start();
        WaitFor(() => rig.Count("opened") == 1, "the port to open");

        rig.Link.Dispose();

        Assert.True(port.Disposed);
        Assert.Equal(["opened", "closed"], rig.Events);
        int looks = rig.Looks;
        Thread.Sleep(100);
        Assert.Equal(looks, rig.Looks);
        // And using it afterwards does nothing and throws nothing.
        rig.Link.Send(new Ping());
        rig.Link.Reset();
        rig.Link.Dispose();
    }

    private sealed class NoAudio : IAudioControl
    {
        public void SetMasterVolume(double volume)
        {
        }

        public void SetMasterMute(bool muted)
        {
        }

        public void SetMicVolume(double volume)
        {
        }

        public void SetMicMute(bool muted)
        {
        }

        public void SetAppVolume(string key, double volume)
        {
        }

        public void SetAppMute(string key, bool muted)
        {
        }
    }

    /// <summary>The engine wired to the link the way the tray app wires it.</summary>
    [Fact]
    public void The_engine_connects_through_it_and_again_after_the_port_fails()
    {
        var first = new AnsweringPort("COM3");
        var second = new AnsweringPort("COM3");
        var ports = new ConcurrentQueue<IDevicePort>([first, second]);
        using var link = new DeviceLink(() => ports.TryDequeue(out IDevicePort? port) ? port : null, null, Retry);

        // The engine is not thread-safe: the tray app runs it on one thread, a lock does the same here.
        var gate = new object();
        var engine = new MixerEngine(new NoAudio(), link, new SlotAllocator());
        link.Opened += () =>
        {
            lock (gate)
            {
                engine.OnLinkOpened(DateTimeOffset.UtcNow);
            }
        };
        int closes = 0;
        link.Closed += () =>
        {
            lock (gate)
            {
                engine.OnLinkClosed();
            }
            Interlocked.Increment(ref closes);
        };
        link.Received += message =>
        {
            lock (gate)
            {
                engine.OnDevice(message, DateTimeOffset.UtcNow);
            }
        };
        bool Connected()
        {
            lock (gate)
            {
                return engine.Connected;
            }
        }
        lock (gate)
        {
            engine.OnAudio(new MasterChanged(0.5, false, "Speakers"), DateTimeOffset.UtcNow);
        }

        link.Start();

        WaitFor(Connected, "the handshake on the first port");
        WaitFor(() => first.Lines.Count(line => line.StartsWith("SLOT,", StringComparison.Ordinal)) == 5, "five SLOT lines");
        Assert.Equal("HELLO,4*" + Crc("HELLO,4"), first.Lines[0]);
        Assert.Contains("SLOT,0,1,500,0,1,Speakers*" + Crc("SLOT,0,1,500,0,1,Speakers"), first.Lines);

        first.Break();

        WaitFor(() => Volatile.Read(ref closes) == 1, "the engine to hear that the port closed");
        WaitFor(Connected, "the handshake on the second port");
        // Everything is said again: the device keeps nothing across a disconnect.
        WaitFor(() => second.Lines.Count(line => line.StartsWith("SLOT,", StringComparison.Ordinal)) == 5, "five SLOT lines again");
        Assert.Equal("HELLO,4*" + Crc("HELLO,4"), second.Lines[0]);
    }

    [Fact]
    public void The_registry_key_for_a_serial_port_is_the_one_Windows_uses()
    {
        // Read from the workstation's registry on 2026-12-21 with the board plugged in.
        Assert.Equal(
            @"SYSTEM\CurrentControlSet\Enum\USB\VID_1209&PID_0001&MI_00",
            UsbSerialPort.RegistryPath(0x1209, 0x0001, 0));
        Assert.Equal(
            @"SYSTEM\CurrentControlSet\Enum\USB\VID_1209&PID_0001&MI_02",
            UsbSerialPort.RegistryPath(0x1209, 0x0001, 2));
        Assert.Equal(
            @"SYSTEM\CurrentControlSet\Enum\USB\VID_0483&PID_DF11&MI_0A",
            UsbSerialPort.RegistryPath(0x0483, 0xDF11, 10));
    }

    [Fact]
    public void A_remembered_port_is_chosen_only_if_it_is_there_now()
    {
        Assert.Equal("COM3", UsbSerialPort.Choose(["COM3"], ["COM7", "COM3"]));
        Assert.Equal("COM5", UsbSerialPort.Choose(["COM3", "COM5"], ["COM5", "COM7"]));
        Assert.Equal("COM3", UsbSerialPort.Choose(["COM3"], ["com3"]));
        Assert.Null(UsbSerialPort.Choose(["COM3"], ["COM7", "COM9"]));
        Assert.Null(UsbSerialPort.Choose(["COM3"], []));
        Assert.Null(UsbSerialPort.Choose([], ["COM3"]));
    }

    /// <summary>
    /// CRC-16/CCITT-FALSE as four hex digits, worked out here and not by the code under test.
    /// </summary>
    private static string Crc(string body)
    {
        int crc = 0xFFFF;
        foreach (byte b in Encoding.UTF8.GetBytes(body))
        {
            crc ^= b << 8;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x1021) & 0xFFFF : (crc << 1) & 0xFFFF;
            }
        }
        return crc.ToString("X4", System.Globalization.CultureInfo.InvariantCulture);
    }
}
