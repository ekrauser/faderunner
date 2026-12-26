using System.Globalization;
using System.Text;

namespace Faderunner.Core.Protocol;

/// <summary>
/// Text made ready for the displays, which draw few characters
/// (firmware/stm32/src/fr_display.h): ASCII, U+00C0 to U+00FF, and the typographic quotes,
/// dashes and ellipsis. Anything else comes out there as a question mark each, so the app
/// turns what it can into those characters first.
/// </summary>
public static class DisplayText
{
    /// <summary>What marks a line that was cut short. The displays have a shape for it.</summary>
    public const string Ellipsis = "\u2026";

    private const char Unknown = '?';

    /// <summary>
    /// The text in characters the displays draw.
    /// <list type="bullet">
    /// <item>A letter with an accent the displays lack becomes its base letter, a ligature or a
    /// full-width form its plain letters, a typographic quote or dash the plain one, which
    /// also takes fewer bytes.</item>
    /// <item>A run of letters or digits with no such form, such as a word in another script,
    /// becomes one question mark.</item>
    /// <item>Other symbols, emoji among them, are left out.</item>
    /// </list>
    /// Empty if nothing but such question marks would be left to read.
    /// </summary>
    public static string Plain(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }
        var plain = new StringBuilder(text.Length);
        bool unknownRun = false;
        bool anyUnknown = false;
        foreach (Rune rune in Composed(text).EnumerateRunes())
        {
            int start = plain.Length;
            if (!Append(plain, rune))
            {
                // Its parts may be drawable where the whole is not: "ř" is r and a caron, "ﬁ" is f and i.
                bool letter = Rune.IsLetterOrDigit(rune);
                bool drawn = false;
                foreach (Rune part in Parts(rune))
                {
                    if (Append(plain, part))
                    {
                        drawn = true;
                    }
                    else if (Rune.GetUnicodeCategory(part) is not (UnicodeCategory.NonSpacingMark
                                 or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark))
                    {
                        letter |= Rune.IsLetterOrDigit(part);
                    }
                }
                if (!drawn && letter)
                {
                    anyUnknown = true;
                    if (!unknownRun)
                    {
                        plain.Append(Unknown);
                    }
                    unknownRun = true;
                    continue;
                }
            }
            if (plain.Length > start)
            {
                unknownRun = false;
            }
        }

        string result = string.Join(' ', plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return anyUnknown && !result.Any(char.IsLetterOrDigit) ? string.Empty : result;
    }

    /// <summary>How many bytes the text takes in a message.</summary>
    public static int Bytes(string text) => Encoding.UTF8.GetByteCount(text);

    /// <summary>The text in at most so many bytes. One that has to be cut ends in an ellipsis, which is counted.</summary>
    public static string Fit(string text, int maxBytes)
    {
        if (Bytes(text) <= maxBytes)
        {
            return text;
        }
        int room = maxBytes - Bytes(Ellipsis);
        var cut = new StringBuilder(text.Length);
        int bytes = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > room)
            {
                break;
            }
            bytes += rune.Utf8SequenceLength;
            cut.Append(rune.ToString());
        }
        return cut.ToString().TrimEnd(' ', '-', ',', '(') + Ellipsis;
    }

    /// <summary>Appends what the displays draw for a character. False if they draw nothing for it.</summary>
    private static bool Append(StringBuilder plain, Rune rune)
    {
        int value = rune.Value;
        switch (value)
        {
            case >= 0x20 and <= 0x7E:
            case >= 0xC0 and <= 0xFF:
            case 0x2026: // the ellipsis
                plain.Append((char)value);
                return true;
            case < 0x20 or 0x7F or 0xA0 or 0x2028 or 0x2029:
                plain.Append(' ');
                return true;
            case >= 0x2010 and <= 0x2015 or 0x2212 or 0x2022 or 0xB7 or 0x2219 or 0x30FB:
                plain.Append('-');
                return true;
            case >= 0x2018 and <= 0x201B or 0x2032 or 0xB4 or 0x2BC or 0x2039 or 0x203A:
                plain.Append('\'');
                return true;
            case >= 0x201C and <= 0x201F or 0x2033 or 0xAB or 0xBB:
                plain.Append('"');
                return true;
            case 0x2044:
                plain.Append('/');
                return true;
            // Letters that Unicode does not take apart.
            case 0x141:
                plain.Append('L');
                return true;
            case 0x142:
                plain.Append('l');
                return true;
            case 0x110:
                plain.Append('D');
                return true;
            case 0x111:
                plain.Append('d');
                return true;
            case 0x131:
                plain.Append('i');
                return true;
            case 0x152:
                plain.Append("OE");
                return true;
            case 0x153:
                plain.Append("oe");
                return true;
            default:
                if (Rune.IsWhiteSpace(rune))
                {
                    plain.Append(' ');
                    return true;
                }
                return false;
        }
    }

    /// <summary>A character taken apart as far as Unicode does it; just itself if that changes nothing.</summary>
    private static IEnumerable<Rune> Parts(Rune rune)
    {
        string whole = rune.ToString();
        try
        {
            string apart = whole.Normalize(NormalizationForm.FormKD);
            if (apart != whole)
            {
                return apart.EnumerateRunes();
            }
        }
        catch (ArgumentException)
        {
            // Not a character Unicode knows how to take apart.
        }
        return Enumerable.Empty<Rune>();
    }

    /// <summary>An accent that came apart from its letter is put back, so that "é" in two parts is the "é" the displays have.</summary>
    private static string Composed(string text)
    {
        try
        {
            return text.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return text; // half a surrogate pair somewhere: taken as it is
        }
    }
}
