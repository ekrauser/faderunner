namespace Faderunner.Core.Link;

/// <summary>
/// How the app takes its own hands off the board's ports for a firmware load. Everything in
/// the app that keeps a port of the board open, the link and the console, opens it through
/// one gate. While the gate is shut an open comes back empty, which to both is a board that
/// is not there: they go on looking once a second and find it when the gate opens again.
/// </summary>
public sealed class PortGate
{
    private static readonly TimeSpan TellAgain = TimeSpan.FromMilliseconds(100);

    private readonly object gate = new();
    private bool shut;
    private int opening;
    private int held;

    /// <summary>True while the gate is shut.</summary>
    public bool IsShut
    {
        get
        {
            lock (gate)
            {
                return shut;
            }
        }
    }

    /// <summary>
    /// Opens a port through the gate. Null while the gate is shut, and whenever
    /// <paramref name="open"/> gives null; what it throws is passed on.
    /// </summary>
    public IDevicePort? Open(Func<IDevicePort?> open)
    {
        lock (gate)
        {
            if (shut)
            {
                return null;
            }
            opening++;
        }
        IDevicePort? port;
        try
        {
            port = open();
        }
        catch
        {
            NotOpened();
            throw;
        }
        if (port is null)
        {
            NotOpened();
            return null;
        }
        bool keep;
        lock (gate)
        {
            // Decided and counted in one step: a gate that shuts after this waits for the port.
            keep = !shut;
            if (keep)
            {
                opening--;
                held++;
                Monitor.PulseAll(gate);
            }
        }
        if (keep)
        {
            return new Held(this, port);
        }
        // The gate shut while this was being opened: it is closed again and not handed
        // out, and counts as being opened until it is closed.
        try
        {
            port.Dispose();
        }
        catch (Exception)
        {
            // A port whose device has gone can refuse even to close.
        }
        finally
        {
            NotOpened();
        }
        return null;
    }

    /// <summary>
    /// Shuts the gate, has <paramref name="tell"/> ask whoever holds a port that came
    /// through it to close it, and waits for every such port to be closed. False when one
    /// is still open after <paramref name="patience"/>: the gate is then open again, as it
    /// was. <paramref name="tell"/> is called again every tenth of a second until the
    /// ports are closed: a holder that had its port and did not know it yet would
    /// otherwise never be told.
    /// </summary>
    public bool Shut(TimeSpan patience, Action? tell = null)
    {
        DateTime end = DateTime.UtcNow + patience;
        lock (gate)
        {
            shut = true;
        }
        while (true)
        {
            tell?.Invoke();
            lock (gate)
            {
                if (opening == 0 && held == 0)
                {
                    return true;
                }
                TimeSpan left = end - DateTime.UtcNow;
                if (left <= TimeSpan.Zero)
                {
                    shut = false;
                    return false;
                }
                Monitor.Wait(gate, left < TellAgain ? left : TellAgain);
                if (opening == 0 && held == 0)
                {
                    return true;
                }
            }
        }
    }

    /// <summary>Opens the gate again.</summary>
    public void Reopen()
    {
        lock (gate)
        {
            shut = false;
        }
    }

    private void NotOpened()
    {
        lock (gate)
        {
            opening--;
            Monitor.PulseAll(gate);
        }
    }

    private void Closed()
    {
        lock (gate)
        {
            held--;
            Monitor.PulseAll(gate);
        }
    }

    private sealed class Held(PortGate from, IDevicePort port) : IDevicePort
    {
        private int closed;

        public string Name => port.Name;

        public int Read(byte[] buffer) => port.Read(buffer);

        public void Write(byte[] data) => port.Write(data);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0)
            {
                return;
            }
            try
            {
                port.Dispose();
            }
            finally
            {
                from.Closed();
            }
        }
    }
}
