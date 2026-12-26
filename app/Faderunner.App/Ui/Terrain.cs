using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

/// <summary>
/// The sound as ground flown over. Each channel is a ridge as high as it is loud: what sounds
/// now is on the horizon, and drifts towards the eye for some seconds after. It is a field of
/// points put into a bitmap by hand, because thousands of WPF shapes would be drawn again
/// for every frame.
/// </summary>
internal sealed class Terrain : FrameworkElement
{
    private const int Points = 20000;
    private const int Channels = 5;
    private const double Travel = 6;       // seconds from the horizon to the eye
    private const double Apart = 0.72;     // from one channel's ridge to the next
    private const int Kept = 256;          // frames of sound remembered, a power of two
    private const double PerSecond = 30;
    private const int Steps = 8192;        // from the horizon to the eye, for what is worked out once
    private const int Widest = 1100;       // pixels: a larger tube shows the same picture stretched

    private readonly float[] across = new float[Points];
    private readonly float[] start = new float[Points];
    private readonly float[] ripple = new float[Points];
    private readonly float[] sieve = new float[Points];
    private readonly int[] first = new int[Points];     // the two channels nearest to a point: the others add nothing that is seen
    private readonly float[] share = new float[Points * 2];
    private readonly float[] closeAt = new float[Steps];
    private readonly float[] groundAt = new float[Steps];
    private readonly float[] hazeAt = new float[Steps];
    private readonly float[] loud = new float[Kept * Channels];
    private readonly float[] smooth = new float[Channels];
    private int[] pixels = [];
    private WriteableBitmap? picture;
    private int drawnFrom;               // the rows that have something in them
    private int drawnTo;
    private int newest;
    private double time;
    private double since;

    public Terrain()
    {
        IsHitTestVisible = false;
        var random = new Random(3);
        for (int i = 0; i < Points; i++)
        {
            double u = (random.NextDouble() * 2 - 1) * 1.9;
            double row = (i + random.NextDouble()) / Points; // in order of depth, so that neighbours here are neighbours in the picture
            across[i] = (float)u;
            start[i] = (float)row;
            sieve[i] = random.NextSingle();
            // The shape of the ground itself, which comes round with the points.
            double turn = row * Math.PI * 2;
            ripple[i] = (float)(0.5 + 0.28 * Math.Sin(u * 9 + turn * 5) + 0.22 * Math.Sin(u * 21 - turn * 11));
            first[i] = Math.Clamp((int)Math.Floor(u / Apart + 2), 0, Channels - 2);
            for (int k = 0; k < 2; k++)
            {
                double off = (u - (first[i] + k - 2) * Apart) / 0.3;
                share[i * 2 + k] = (float)Math.Exp(-off * off);
            }
        }
    }

    /// <summary>One frame further, with what sounds now.</summary>
    public void Step(double seconds, IReadOnlyList<FaderView> faders)
    {
        if (picture is null)
        {
            return;
        }
        if (SystemParameters.ClientAreaAnimation)
        {
            time += seconds;
            since += seconds;
        }
        for (int channel = 0; channel < Channels; channel++)
        {
            FaderView fader = faders[channel < 4 ? channel + 1 : ProtocolConstants.MasterChannel];
            float now = (fader.MeterLeft + fader.MeterRight) / 200f;
            smooth[channel] += (now - smooth[channel]) * 0.16f; // slower than the bars: a ridge is seen as one shape and not as slices
        }
        for (; since >= 1 / PerSecond; since -= 1 / PerSecond)
        {
            newest = (newest + 1) % Kept;
            smooth.CopyTo(loud, newest * Channels);
        }
        Plot();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (ActualWidth < 1 || ActualHeight < 1)
        {
            return;
        }
        double scale = Math.Min(1, Widest / ActualWidth);
        int wide = Math.Max(1, (int)(ActualWidth * scale));
        int high = Math.Max(1, (int)(Seen * scale));
        picture = new WriteableBitmap(wide, high, 96, 96, PixelFormats.Pbgra32, null);
        pixels = new int[wide * high];
        (drawnFrom, drawnTo) = (0, high);
        double unit = high / 568.0;            // the picture was composed on ground this high
        for (int i = 0; i < Steps; i++)
        {
            double way = (i + 0.5) / Steps;
            double near = way * Math.Sqrt(way); // 0 on the horizon, 1 at the eye: it lingers far off, where the ridges are seen whole
            double close = 1 / (0.13 + 1.5 * (1 - near));
            closeAt[i] = (float)close;
            groundAt[i] = (float)((205 + close * 47) * unit);
            hazeAt[i] = (float)Math.Min(1, way * 9);
        }
        Plot();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (picture is not null)
        {
            drawing.DrawImage(picture, new Rect(0, 0, ActualWidth, Seen));
        }
    }

    /// <summary>The ground ends above the numbers.</summary>
    private double Seen => Math.Max(1, ActualHeight - GlassStrip.Under + 70);

    private void Plot()
    {
        int wide = picture!.PixelWidth;
        int high = picture.PixelHeight;
        // Most rows are always empty: only the last picture's are cleared, and only the two pictures' are sent.
        Array.Clear(pixels, drawnFrom * wide, (drawnTo - drawnFrom) * wide);
        int from = high;
        int to = 0;
        float unit = high / 568f;
        float middle = wide * 0.5f;
        float spread = wide * 0.108f;
        float right = wide - 3;
        float lowest = high - 8;
        float turns = (float)(time / Travel % 1);
        const float rows = (float)(Travel * PerSecond);
        for (int i = 0; i < Points; i++)
        {
            float way = start[i] + turns;
            way -= way >= 1 ? 1 : 0;
            int step = Math.Min((int)(way * Steps), Steps - 1);
            float close = closeAt[step];
            float x = middle + across[i] * close * spread;
            if (x < 1 || x >= right)
            {
                continue;
            }
            int row = ((newest - (int)(way * rows)) & (Kept - 1)) * Channels + first[i];
            float up = share[i * 2] * loud[row] + share[i * 2 + 1] * loud[row + 1];
            float height = up * (0.6f + 1.3f * ripple[i]) + 0.1f * ripple[i];
            float lit = Math.Min(1, height);
            if (sieve[i] > 0.2f + lit * 0.9f)
            {
                continue;
            }
            float y = groundAt[step] - height * close * 50 * unit;
            if (y < 1 || y >= lowest)
            {
                continue;
            }
            // Out of the haze on the horizon, and gone before it runs into the words at the foot.
            float strength = (0.3f + 0.7f * lit) * hazeAt[step] * Math.Min(1, (high - y) / (130 * unit));
            int colour = lit > 0.2f
                ? (int)(255 * strength) << 16 | (int)((120 + 80 * lit) * strength) << 8 | (int)((28 + 50 * lit) * strength)
                : (int)(50 * strength) << 16 | (int)(170 * strength) << 8 | (int)(150 * strength);
            int tall = close > 4 ? 3 : close > 1.8f ? 2 : 1;
            int across2 = close > 3 ? 2 : 1;
            int top = (int)y;
            from = Math.Min(from, top);
            to = Math.Max(to, top + tall);
            for (int down = 0; down < tall; down++)
            {
                int at = (top + down) * wide + (int)x;
                for (int side = 0; side < across2; side++)
                {
                    pixels[at + side] = Add(pixels[at + side], colour);
                }
            }
        }
        from = Math.Min(from, to);
        int sendFrom = Math.Min(from, drawnFrom);
        int sendTo = Math.Max(to, drawnTo);
        (drawnFrom, drawnTo) = (from, to);
        if (sendTo > sendFrom)
        {
            picture.WritePixels(new Int32Rect(0, sendFrom, wide, sendTo - sendFrom), pixels, wide * 4, sendFrom * wide);
        }
    }

    /// <summary>Light on light. As clear as its brightest colour, so that dark points do not cover the glass.</summary>
    private static int Add(int one, int other)
    {
        int red = Math.Min(255, (one >> 16 & 255) + (other >> 16 & 255));
        int green = Math.Min(255, (one >> 8 & 255) + (other >> 8 & 255));
        int blue = Math.Min(255, (one & 255) + (other & 255));
        return Math.Max(red, Math.Max(green, blue)) << 24 | red << 16 | green << 8 | blue;
    }
}
