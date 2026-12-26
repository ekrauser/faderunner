using System.Globalization;

namespace Faderunner.Core.Loading;

/// <summary>
/// The firmware image a build of the app carries, for the control window to load onto the
/// board (docs/loader.md, "The firmware in the app"). The image's header says what the
/// firmware calls itself and not which version of the app's protocol it speaks, so the
/// build says that beside it, from the firmware's source.
/// </summary>
public sealed class CarriedFirmware
{
    /// <summary>A build with no image in it.</summary>
    public static readonly CarriedFirmware None = new(null, 0, null);

    private CarriedFirmware(FirmwareImage? image, int protocol, string? problem)
    {
        Image = image;
        Protocol = protocol;
        Problem = problem;
    }

    /// <summary>The image, or null if the build carries none it can use.</summary>
    public FirmwareImage? Image { get; }

    /// <summary>The version of the app's protocol the image speaks; 0 if the build did not say.</summary>
    public int Protocol { get; }

    /// <summary>What is wrong with the image the build carries, as a sentence; null when it is whole, and when there is none.</summary>
    public string? Problem { get; }

    /// <summary>An image whose protocol is known: for the tests, and for a made-up board.</summary>
    public static CarriedFirmware Of(FirmwareImage image, int protocol) => new(image, protocol, null);

    /// <summary>
    /// Takes what the build put into the app. The image gets the checks every firmware
    /// file gets, so a damaged one is never offered.
    /// </summary>
    /// <param name="image">The bytes of faderunner.bin, or null if the build carries none.</param>
    /// <param name="protocol">FR_PROTOCOL_VERSION as the build read it, as text.</param>
    public static CarriedFirmware Read(byte[]? image, string? protocol)
    {
        if (image is null)
        {
            return None;
        }
        try
        {
            FirmwareImage parsed = FirmwareImage.Parse(image);
            return new CarriedFirmware(
                parsed,
                int.TryParse(protocol, NumberStyles.None, CultureInfo.InvariantCulture, out int speaks) ? speaks : 0,
                null);
        }
        catch (FirmwareImageException ex)
        {
            return new CarriedFirmware(null, 0, $"The firmware built into this app cannot be used: {ex.Message}.");
        }
    }

    /// <summary>One line for a terminal: what this build carries.</summary>
    public string Describe() => Image is not null
        ? string.Create(CultureInfo.InvariantCulture,
            $"This build carries firmware {Image.Version}, {Image.Bytes.Length} bytes, CRC-32 {Image.Checksum:X8}, speaking protocol {(Protocol > 0 ? Protocol.ToString(CultureInfo.InvariantCulture) : "unknown")}.")
        : Problem ?? "This build carries no firmware.";
}
