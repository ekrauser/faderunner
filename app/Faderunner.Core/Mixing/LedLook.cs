using Faderunner.Core.Protocol;

namespace Faderunner.Core.Mixing;

/// <summary>
/// What a button LED does while its channel is muted, and while it is not. A light has it the
/// other way about: its button is lit while the light is on, so the look for a muted channel
/// is the look of a light that is on. A MIDI controller's button is lit while it is on, which
/// is what its muted says.
/// </summary>
/// <param name="Brightness">0 to 100, for a muted channel.</param>
/// <param name="LiveBrightness">0 to 100, for one that is not.</param>
public sealed record LedLook(LedMode Muted, LedMode Live, int Brightness, int LiveBrightness)
{
    /// <summary>True in the state a channel's button marks: muted, or for a light or a controller, on.</summary>
    public static bool Marks(SlotKind kind, bool muted) => kind == SlotKind.Light ? !muted : muted;

    /// <summary>Lit while muted, dark otherwise: what the device does by itself.</summary>
    public static readonly LedLook Default =
        new(LedMode.On, LedMode.Off, ProtocolConstants.MaxBrightness, ProtocolConstants.MaxBrightness);

    /// <summary>The mode and brightness to send for a channel in this state.</summary>
    /// <param name="marked">See <see cref="Marks"/>.</param>
    public (LedMode Mode, int Brightness) For(bool assigned, bool marked)
    {
        int brightness = Math.Clamp(Brightness, 0, ProtocolConstants.MaxBrightness);
        if (!assigned || (Muted == LedMode.On && Live == LedMode.Off))
        {
            // The device can do this one alone, so a mute needs no second message.
            return (LedMode.FollowMute, brightness);
        }
        return marked ? (Muted, brightness) : (Live, Math.Clamp(LiveBrightness, 0, ProtocolConstants.MaxBrightness));
    }

    /// <summary>How bright an LED is at a moment, 0 to 100: the same patterns as fr_device_led in the firmware.</summary>
    public static int BrightnessAt(LedMode mode, int brightness, bool marked, long milliseconds)
    {
        switch (mode)
        {
            case LedMode.FollowMute:
                return marked ? brightness : 0;
            case LedMode.On:
                return brightness;
            case LedMode.BlinkSlow:
                return milliseconds % 1000 < 500 ? brightness : 0;
            case LedMode.BlinkFast:
                return milliseconds % 250 < 125 ? brightness : 0;
            case LedMode.Pulse:
                long t = milliseconds % 2000;
                return (int)(brightness * (t < 1000 ? t : 2000 - t) / 1000);
            default:
                return 0;
        }
    }
}
