using System.Globalization;
using System.Text.RegularExpressions;

namespace Faderunner.Core.Bench;

/// <summary>
/// One line of the board's console, understood. The text is what firmware/stm32/src/main.c
/// prints for people, so everything here is matched whole and strictly: a line that is not
/// exactly one of these is null, and the caller carries on.
/// Faders are counted as the protocol does: 0 is the master, 1 to 4 the others.
/// </summary>
public abstract partial record ConsoleLine
{
    /// <summary>The heading: printed when the port is opened, and for "i".</summary>
    public sealed record Heading(string Firmware, string LastReset) : ConsoleLine;

    /// <summary>A line of "show": a setting's name and value.</summary>
    public sealed record Setting(string Name, int Value) : ConsoleLine;

    /// <summary>A line of "show": a fader's calibration. The master's is the list's last line.</summary>
    public sealed record Stops(int Fader, bool Calibrated, int Low, int High, bool Reversed, bool Flipped) : ConsoleLine;

    /// <summary>The answer to "set". The value is the one now in use, after the firmware's clamping.</summary>
    public sealed record SettingIs(string Name, int Value) : ConsoleLine;

    public sealed record NoSuchSetting(string Name) : ConsoleLine;

    public sealed record DefaultsBack : ConsoleLine;

    /// <summary>Everything in use has been written to flash, or could not be.</summary>
    public sealed record Saved(bool Ok) : ConsoleLine;

    public sealed record CalibrationStarted : ConsoleLine;

    /// <summary>"cal" was not carried out.</summary>
    public sealed record CalibrationRefused(string Why) : ConsoleLine;

    /// <summary>One fader's calibration ended. <paramref name="Why"/> is null when it went well.</summary>
    public sealed record CalibrationEnded(int Fader, int Low, int High, string? Why) : ConsoleLine;

    /// <summary>The report's line on the faders: each one's state word and level, the master first.</summary>
    public sealed record FaderStates(IReadOnlyList<(string State, int Level)> Faders) : ConsoleLine;

    /// <summary>Which displays answered, the master first.</summary>
    public sealed record Displays(IReadOnlyList<bool> Present) : ConsoleLine;

    /// <summary>The report's line on the 12 V converter.</summary>
    public sealed record Boost(bool On, string Text) : ConsoleLine;

    /// <summary>What lights the FAULT LED.</summary>
    public sealed record Fault(string Text) : ConsoleLine;

    /// <summary>The first line of each report: faults belong to the report they follow.</summary>
    public sealed record ReportStart(string Supply) : ConsoleLine;

    public sealed record NotACommand(string Text) : ConsoleLine;

    public static ConsoleLine? Parse(string line)
    {
        line = line.TrimEnd('\r', '\n');
        if (HeadingPattern().Match(line) is { Success: true } heading)
        {
            return new Heading(heading.Groups[1].Value, heading.Groups[2].Value);
        }
        if (SettingPattern().Match(line) is { Success: true } setting && Number(setting.Groups[2], out int value))
        {
            return new Setting(setting.Groups[1].Value, value);
        }
        if (StopsPattern().Match(line) is { Success: true } stops)
        {
            if (stops.Groups[2].Success)
            {
                return Number(stops.Groups[2], out int low) && Number(stops.Groups[3], out int high)
                    ? new Stops(FaderOf(stops.Groups[1].Value), true, low, high, stops.Groups[4].Value == "reversed", stops.Groups[5].Success)
                    : null;
            }
            return new Stops(FaderOf(stops.Groups[1].Value), false, 0, 0, false, false);
        }
        if (SettingIsPattern().Match(line) is { Success: true } now && Number(now.Groups[2], out int inUse))
        {
            return new SettingIs(now.Groups[1].Value, inUse);
        }
        if (NoSuchPattern().Match(line) is { Success: true } none)
        {
            return new NoSuchSetting(none.Groups[1].Value);
        }
        if (CalibratedPattern().Match(line) is { Success: true } done && Number(done.Groups[2], out int from) && Number(done.Groups[3], out int to))
        {
            return new CalibrationEnded(FaderOf(done.Groups[1].Value), from, to, null);
        }
        if (NotCalibratedPattern().Match(line) is { Success: true } failed)
        {
            return new CalibrationEnded(FaderOf(failed.Groups[1].Value), 0, 0, failed.Groups[2].Value);
        }
        if (StatesPattern().Match(line) is { Success: true } states)
        {
            var faders = new (string, int)[5];
            for (int i = 0; i < 5; i++)
            {
                if (!Number(states.Groups[i * 2 + 2], out int level))
                {
                    return null;
                }
                // The board prints the master last.
                faders[(i + 1) % 5] = (states.Groups[i * 2 + 1].Value.Trim(), level);
            }
            return new FaderStates(faders);
        }
        if (DisplaysPattern().Match(line) is { Success: true } displays)
        {
            string found = displays.Groups[1].Value;
            return new Displays([found[4] == 'M', found[0] == '1', found[1] == '2', found[2] == '3', found[3] == '4']);
        }
        if (ReportPattern().Match(line) is { Success: true } report)
        {
            return new ReportStart(report.Groups[1].Value);
        }
        if (line.StartsWith("             boost ", StringComparison.Ordinal))
        {
            string text = line[19..];
            return new Boost(text.StartsWith("ON", StringComparison.Ordinal), text);
        }
        if (line.StartsWith("             FAULT:", StringComparison.Ordinal))
        {
            return new Fault(line[19..].Trim().TrimEnd(';'));
        }
        if (line.StartsWith("not a command: ", StringComparison.Ordinal))
        {
            return new NotACommand(line[15..]);
        }
        return line switch
        {
            "saved" => new Saved(true),
            "NOT SAVED: the flash page did not read back as written" => new Saved(false),
            "settings back to the built-in ones; save keeps that" => new DefaultsBack(),
            "calibrating: keep hands off until it reports" => new CalibrationStarted(),
            "no motor power: nothing can be calibrated (see the boost line)" => new CalibrationRefused("The motors have no power."),
            "a hand is on it: let go first" => new CalibrationRefused("The board feels a hand on a lever. Let go and try again."),
            _ => null,
        };
    }

    /// <summary>A fader as the console's commands name it.</summary>
    public static string FaderWord(int fader) => fader == 0 ? "m" : fader.ToString(CultureInfo.InvariantCulture);

    private static int FaderOf(string word) => word == "M" ? 0 : word[0] - '0';

    private static bool Number(Group group, out int value) =>
        int.TryParse(group.ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    [GeneratedRegex(@"^faderunner board, firmware (\S+(?: \S+)*)\. Last reset by (.+)\.$")]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"^  ([a-z][a-z0-9]*) +(-?\d+)$")]
    private static partial Regex SettingPattern();

    [GeneratedRegex(@"^  fader ([1-4M])      (?:not calibrated|stops (\d+) and (\d+), motor (forward|reversed)(, flipped)?)$")]
    private static partial Regex StopsPattern();

    [GeneratedRegex(@"^([a-z][a-z0-9]*) is (-?\d+); save keeps it$")]
    private static partial Regex SettingIsPattern();

    [GeneratedRegex(@"^no setting called (.+): show lists them$")]
    private static partial Regex NoSuchPattern();

    [GeneratedRegex(@"^fader ([1-4M]) calibrated: stops at (\d+) and (\d+), motor forward (?:raises|lowers) the reading\. Saving\.$")]
    private static partial Regex CalibratedPattern();

    [GeneratedRegex(@"^fader ([1-4M]) NOT calibrated: (.+)$")]
    private static partial Regex NotCalibratedPattern();

    [GeneratedRegex(@"^ {13}fader    1 (.{4}) +(\d+)   2 (.{4}) +(\d+)   3 (.{4}) +(\d+)   4 (.{4}) +(\d+)   M (.{4}) +(\d+)$")]
    private static partial Regex StatesPattern();

    [GeneratedRegex(@"^ {13}buttons  .*   displays ([1-]..[4-][M-])$")]
    private static partial Regex DisplaysPattern();

    [GeneratedRegex(@"^[ *] *\d+\.\d{3} s  (port .+)$")]
    private static partial Regex ReportPattern();
}
