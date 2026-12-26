using System.Globalization;

namespace Faderunner.Core.Loading;

/// <summary>
/// What the firmware calls itself (firmware/stm32/src/fr_version.h): numbers with dots
/// between them, such as 0.3.2. A name that is anything else cannot be put in order.
/// </summary>
public static class FirmwareVersion
{
    /// <summary>
    /// The first firmware that sits behind the faderunner loader. To older firmware the
    /// console's "loader" is the chip's own loader, which this app cannot load through.
    /// </summary>
    public const string FirstWithLoader = "0.2.0";

    /// <summary>
    /// Below zero when <paramref name="a"/> is the older, zero when the two are the same,
    /// above zero when it is the newer. Null when either is not numbers and dots, so that
    /// nothing says which is newer.
    /// </summary>
    public static int? Compare(string a, string b)
    {
        if (Numbers(a) is not int[] left || Numbers(b) is not int[] right)
        {
            return null;
        }
        for (int i = 0; i < Math.Max(left.Length, right.Length); i++)
        {
            int difference = (i < left.Length ? left[i] : 0).CompareTo(i < right.Length ? right[i] : 0);
            if (difference != 0)
            {
                return difference;
            }
        }
        return 0;
    }

    /// <summary>True for firmware that is known to be from before the faderunner loader.</summary>
    public static bool IsBeforeTheLoader(string version) => Compare(version, FirstWithLoader) < 0;

    private static int[]? Numbers(string version)
    {
        string[] parts = version.Split('.');
        int[] numbers = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length is 0 or > 6 || !parts[i].All(char.IsAsciiDigit)
                || !int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
            {
                return null;
            }
        }
        return numbers;
    }
}
