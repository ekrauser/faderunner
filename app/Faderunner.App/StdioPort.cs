using System.Collections.Concurrent;
using Faderunner.Core.Link;

namespace Faderunner.App;

/// <summary>
/// This program's standard input and output as a device port. `--flash FILE --stdio` uses
/// it so that firmware/stm32's `make test-flash` can put the loader's own logic, running
/// on the PC, on the other end: the real client against the real loader, with no board.
/// </summary>
internal sealed class StdioPort : IDevicePort
{
    private readonly Stream output = Console.OpenStandardOutput();
    private readonly BlockingCollection<byte[]> chunks = new();
    private byte[] left = [];

    public StdioPort()
    {
        var reader = new Thread(() =>
        {
            using Stream input = Console.OpenStandardInput();
            byte[] buffer = new byte[256];
            for (int count = input.Read(buffer); count > 0; count = input.Read(buffer))
            {
                chunks.Add(buffer[..count]);
            }
            chunks.CompleteAdding();
        })
        { IsBackground = true };
        reader.Start();
    }

    public string Name => "standard input";

    public int Read(byte[] buffer)
    {
        if (left.Length == 0)
        {
            if (chunks.IsCompleted)
            {
                throw new IOException("The other end closed.");
            }
            if (!chunks.TryTake(out byte[]? chunk, TimeSpan.FromMilliseconds(250)))
            {
                return 0;
            }
            left = chunk;
        }
        int count = Math.Min(buffer.Length, left.Length);
        left.AsSpan(0, count).CopyTo(buffer);
        left = left[count..];
        return count;
    }

    public void Write(byte[] data)
    {
        output.Write(data);
        output.Flush();
    }

    public void Dispose() => output.Dispose();
}
