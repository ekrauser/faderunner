namespace Faderunner.Core.Protocol;

public delegate void LineHandler(ReadOnlySpan<byte> line);

/// <summary>
/// Cuts a byte stream into protocol lines. A line longer than the protocol allows is
/// dropped whole, and framing recovers at the next newline.
/// </summary>
public sealed class LineFramer
{
    private readonly byte[] buffer = new byte[ProtocolConstants.MaxLineBytes];
    private int length;
    private bool overflow;

    /// <summary>Feeds received bytes. Calls <paramref name="onLine"/> once per complete line, newline removed.</summary>
    public void Feed(ReadOnlySpan<byte> data, LineHandler onLine)
    {
        foreach (byte b in data)
        {
            if (b == (byte)'\n')
            {
                if (!overflow && length > 0)
                {
                    onLine(buffer.AsSpan(0, length));
                }
                length = 0;
                overflow = false;
            }
            else if (overflow)
            {
                // Discard until the next newline.
            }
            else if (length == ProtocolConstants.MaxLineBytes - 1)
            {
                overflow = true;
            }
            else
            {
                buffer[length++] = b;
            }
        }
    }

    public void Reset()
    {
        length = 0;
        overflow = false;
    }
}
