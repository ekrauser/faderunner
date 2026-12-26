using System.Collections.Concurrent;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Link;

/// <summary>An open connection to the device: bytes each way. On the PC it is a serial port.</summary>
public interface IDevicePort : IDisposable
{
    /// <summary>What the log calls it, such as COM3.</summary>
    string Name { get; }

    /// <summary>
    /// Waits a short time, a quarter of a second or so, for bytes. Returns how many it put in
    /// the buffer, or 0 if none came in that time. Throws when the port is gone.
    /// </summary>
    int Read(byte[] buffer);

    /// <summary>Sends every byte. Throws when the port is gone or does not take them in time.</summary>
    void Write(byte[] data);
}

/// <summary>
/// Keeps a connection to the device: looks for it, opens it, turns bytes into messages and
/// back, and when the port fails, closes it and looks again. See docs/protocol.md,
/// "Behaviour".
///
/// It has two threads of its own. One opens the port and reads from it; every event
/// below is raised on that one. The other writes, so that a device which has stopped
/// taking data holds up neither the reader nor whoever called <see cref="Send"/>.
/// </summary>
public sealed class DeviceLink : IDeviceLink, IDisposable
{
    /// <summary>How long between looks for a device that is not there, and before a port that failed is opened again.</summary>
    public static readonly TimeSpan DefaultRetry = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How many messages may wait to be written. The app sends about 30 a second, so this
    /// is several seconds of a device that takes nothing; past it the port is closed.
    /// </summary>
    public const int MaxWaiting = 256;

    private readonly Func<IDevicePort?> open;
    private readonly Action<string> log;
    private readonly TimeSpan retry;
    private readonly object gate = new();
    private readonly CancellationTokenSource stopping = new();
    private Thread? thread;
    private Connection? current;
    private string? lastOpenError;

    /// <param name="open">
    /// Looks for the device and opens it. Returns null when it is not there, and throws when
    /// it is there and cannot be opened.
    /// </param>
    public DeviceLink(Func<IDevicePort?> open, Action<string>? log = null, TimeSpan? retry = null)
    {
        this.open = open;
        this.log = log ?? (_ => { });
        this.retry = retry ?? DefaultRetry;
    }

    /// <summary>A message from the device.</summary>
    public event Action<Message>? Received;

    /// <summary>A port has been opened. Nothing has been said on it yet.</summary>
    public event Action? Opened;

    /// <summary>The port that was open is closed.</summary>
    public event Action? Closed;

    /// <summary>The open port's name, or null while there is none.</summary>
    public string? PortName
    {
        get
        {
            lock (gate)
            {
                return current?.Port.Name;
            }
        }
    }

    /// <summary>Why the device's port cannot be opened, while the device is there; otherwise null.</summary>
    public string? OpenError => Volatile.Read(ref lastOpenError);

    /// <summary>Starts looking for the device. Subscribe to the events first.</summary>
    public void Start()
    {
        lock (gate)
        {
            if (thread is not null)
            {
                return;
            }
            thread = new Thread(Run) { IsBackground = true, Name = "device link" };
        }
        thread.Start();
    }

    /// <summary>Queues a message for the device. Dropped if no port is open.</summary>
    public void Send(Message message)
    {
        Connection? connection;
        lock (gate)
        {
            connection = current;
        }
        connection?.Queue(Codec.Encode(message));
    }

    /// <summary>Closes the port. It is looked for and opened again, as after any failure.</summary>
    public void Reset()
    {
        Connection? connection;
        lock (gate)
        {
            connection = current;
        }
        connection?.Fail("the app asked for a fresh connection");
    }

    public void Dispose()
    {
        stopping.Cancel();
        Thread? running;
        lock (gate)
        {
            running = thread;
        }
        if (running is not null && running != Thread.CurrentThread)
        {
            running.Join(TimeSpan.FromSeconds(3));
        }
    }

    private void Run()
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                IDevicePort? port = TryOpen();
                if (port is not null)
                {
                    Serve(port);
                }
            }
            catch (Exception ex)
            {
                // Nothing here may end the thread: without it the device is never found again.
                log("Device link error: " + ex);
            }
            stopping.Token.WaitHandle.WaitOne(retry);
        }
    }

    private IDevicePort? TryOpen()
    {
        try
        {
            IDevicePort? port = open();
            // Null when the port opened, and when the device has gone since.
            Volatile.Write(ref lastOpenError, null);
            return port;
        }
        catch (Exception ex)
        {
            // Said once and not once a second: another program can hold the port for hours.
            if (ex.Message != lastOpenError)
            {
                Volatile.Write(ref lastOpenError, ex.Message);
                log("The device is there but its port could not be opened: " + ex.Message);
            }
            return null;
        }
    }

    private void Serve(IDevicePort port)
    {
        var connection = new Connection(port);
        lock (gate)
        {
            current = connection;
        }
        log($"Device port {port.Name} opened.");
        connection.StartWriter();
        Opened?.Invoke();

        // A framer of its own: half a line from the last connection is not part of this one.
        var framer = new LineFramer();
        byte[] buffer = new byte[256];
        while (!connection.Failed && !stopping.IsCancellationRequested)
        {
            int count;
            try
            {
                count = port.Read(buffer);
            }
            catch (Exception ex)
            {
                connection.Fail(ex.Message);
                break;
            }
            if (count > 0)
            {
                framer.Feed(buffer.AsSpan(0, count), line =>
                {
                    if (Codec.TryDecode(line, out Message? message) && message is not null)
                    {
                        Received?.Invoke(message);
                    }
                });
            }
        }

        connection.Fail("the app is stopping");
        lock (gate)
        {
            current = null;
        }
        connection.Close();
        log($"Device port {port.Name} closed: {connection.Reason}.");
        Closed?.Invoke();
    }

    /// <summary>One open port, the messages waiting to go out on it, and the thread that writes them.</summary>
    private sealed class Connection(IDevicePort port)
    {
        private readonly BlockingCollection<byte[]> waiting = new(MaxWaiting);
        private Thread? writer;
        private string? reason;

        public IDevicePort Port { get; } = port;

        /// <summary>Why the connection ended. The first reason given is the one kept.</summary>
        public string Reason => Volatile.Read(ref reason) ?? string.Empty;

        public bool Failed => Volatile.Read(ref reason) is not null;

        public void StartWriter()
        {
            writer = new Thread(Write) { IsBackground = true, Name = "device link writer" };
            writer.Start();
        }

        public void Queue(byte[] line)
        {
            if (Failed)
            {
                return;
            }
            try
            {
                if (!waiting.TryAdd(line))
                {
                    Fail("the device stopped taking data");
                }
            }
            catch (InvalidOperationException)
            {
                // The connection ended between the check and here.
            }
        }

        /// <summary>
        /// Marks the connection as over. The port itself is closed by the reading thread,
        /// which sees this within one read's wait: closing a serial port under a read
        /// from another thread is not something to rely on.
        /// </summary>
        public void Fail(string why)
        {
            if (Interlocked.CompareExchange(ref reason, why, null) is not null)
            {
                return;
            }
            try
            {
                waiting.CompleteAdding();
            }
            catch (ObjectDisposedException)
            {
                // Already closed.
            }
        }

        /// <summary>Called by the reading thread once it has stopped reading.</summary>
        public void Close()
        {
            // A write that is under way gets its own timeout to finish; closing the port ends one that has not.
            bool writerDone = writer is null || writer.Join(TimeSpan.FromSeconds(2));
            try
            {
                Port.Dispose();
            }
            catch (Exception)
            {
                // A port whose device has gone can refuse even to close.
            }
            if (!writerDone)
            {
                writer!.Join(TimeSpan.FromSeconds(2));
            }
            waiting.Dispose();
        }

        private void Write()
        {
            try
            {
                foreach (byte[] line in waiting.GetConsumingEnumerable())
                {
                    if (Failed)
                    {
                        break;
                    }
                    try
                    {
                        Port.Write(line);
                    }
                    catch (Exception ex)
                    {
                        Fail(ex.Message);
                        break;
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                // The connection was closed while this thread was waiting for a message.
            }
        }
    }
}
