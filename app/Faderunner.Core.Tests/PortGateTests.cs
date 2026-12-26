using Faderunner.Core.Link;

namespace Faderunner.Core.Tests;

/// <summary>The gate the app's own ports to the board are opened through, which a firmware load shuts.</summary>
public class PortGateTests
{
    private sealed class Port : IDevicePort
    {
        public bool Disposed { get; private set; }

        public string Name => "COM9";

        public int Read(byte[] buffer) => 0;

        public void Write(byte[] data)
        {
        }

        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void An_open_gate_hands_the_port_through()
    {
        var gate = new PortGate();
        var inner = new Port();

        using IDevicePort? port = gate.Open(() => inner);

        Assert.Equal("COM9", port!.Name);
        Assert.False(gate.IsShut);
    }

    [Fact]
    public void An_open_that_finds_no_device_or_fails_is_passed_on_as_it_is()
    {
        var gate = new PortGate();

        Assert.Null(gate.Open(() => null));
        Assert.Throws<UnauthorizedAccessException>(() => gate.Open(() => throw new UnauthorizedAccessException("in use")));
        // Neither counts as a port that is open.
        Assert.True(gate.Shut(TimeSpan.Zero));
    }

    [Fact]
    public void A_shut_gate_opens_nothing_and_does_not_look()
    {
        var gate = new PortGate();
        Assert.True(gate.Shut(TimeSpan.Zero));
        int looked = 0;

        Assert.Null(gate.Open(() =>
        {
            looked++;
            return new Port();
        }));

        Assert.Equal(0, looked);
        gate.Reopen();
        Assert.NotNull(gate.Open(() => new Port()));
    }

    [Fact]
    public void Shutting_tells_the_holder_and_waits_for_the_port_to_be_closed()
    {
        var gate = new PortGate();
        var inner = new Port();
        IDevicePort port = gate.Open(() => inner)!;
        bool shutWhenTold = false;

        bool shut = gate.Shut(TimeSpan.FromSeconds(10), () =>
        {
            shutWhenTold = gate.IsShut;
            // The holder closes on a thread of its own, a little later.
            Task.Run(() =>
            {
                Thread.Sleep(30);
                port.Dispose();
            });
        });

        Assert.True(shut);
        Assert.True(shutWhenTold);
        Assert.True(inner.Disposed);
        Assert.True(gate.IsShut);
    }

    [Fact]
    public void A_port_that_is_not_closed_in_time_leaves_the_gate_open_as_it_was()
    {
        var gate = new PortGate();
        using IDevicePort? port = gate.Open(() => new Port());

        Assert.False(gate.Shut(TimeSpan.FromMilliseconds(30)));

        Assert.False(gate.IsShut);
        Assert.NotNull(gate.Open(() => new Port()));
    }

    [Fact]
    public async Task A_port_being_opened_while_the_gate_shuts_is_closed_and_not_handed_out()
    {
        var gate = new PortGate();
        var inner = new Port();
        using var opening = new ManualResetEventSlim();
        using var mayFinish = new ManualResetEventSlim();
        Task<IDevicePort?> open = Task.Run(() => gate.Open(() =>
        {
            opening.Set();
            mayFinish.Wait();
            return inner;
        }));
        opening.Wait();

        bool shut = gate.Shut(TimeSpan.FromSeconds(10), mayFinish.Set);

        // Closed by the time the gate says every port is: a port still open would be in a load's way.
        Assert.True(shut);
        Assert.True(inner.Disposed);
        Assert.Null(await open);
    }

    [Fact]
    public void A_holder_that_did_not_hear_the_first_time_is_told_again()
    {
        // The link has its port back from the gate and has not taken note of it yet, so
        // the first telling finds nothing to close.
        var gate = new PortGate();
        IDevicePort port = gate.Open(() => new Port())!;
        int told = 0;

        bool shut = gate.Shut(TimeSpan.FromSeconds(10), () =>
        {
            if (++told == 3)
            {
                port.Dispose();
            }
        });

        Assert.True(shut);
        Assert.Equal(3, told);
    }

    [Fact]
    public void Closing_a_port_twice_counts_once()
    {
        var gate = new PortGate();
        IDevicePort first = gate.Open(() => new Port())!;
        IDevicePort second = gate.Open(() => new Port())!;
        first.Dispose();
        first.Dispose();

        // The second is still open.
        Assert.False(gate.Shut(TimeSpan.FromMilliseconds(20)));
        second.Dispose();
        Assert.True(gate.Shut(TimeSpan.Zero));
    }
}
