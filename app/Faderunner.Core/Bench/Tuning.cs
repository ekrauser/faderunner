namespace Faderunner.Core.Bench;

/// <summary>One of the board's tuned numbers, as docs/firmware.md, "Console", lists them.</summary>
/// <param name="Min">The range the firmware clamps to (firmware/stm32/src/fr_settings.c).</param>
public sealed record TuningInfo(string Name, string Group, string Label, string Unit, int Min, int Max, int Default, string Hint);

/// <summary>
/// What the app knows about the board's settings. The board's own list decides what is
/// shown: a setting that is not described here is shown by its name alone.
/// </summary>
public static class Tuning
{
    public const string Movement = "Movement";
    public const string Limits = "Limits and stalls";
    public const string Calibration = "Calibration";
    public const string Touch = "Touch";
    public const string Hardware = "Displays, lights, current";

    public static IReadOnlyList<TuningInfo> Known { get; } =
    [
        new("kp", Movement, "Proportional gain", "millionths", 0, 100000, 4000, "Drive for each level of error."),
        new("ki", Movement, "Integral gain", "millionths", 0, 1000000, 4000, "Drive for each level-second of error."),
        new("kd", Movement, "Derivative gain", "millionths", 0, 100000, 100, "Slows the fader as it arrives."),
        new("maxduty", Movement, "Most drive", "thousandths", 0, 1000, 500, "The 9 V cap applies whatever this says."),
        new("minduty", Movement, "Least drive", "thousandths", 0, 500, 180, "The least that still moves the fader."),
        new("deadband", Movement, "Deadband", "tenths of a level", 0, 500, 60, "This close to the target the motor is off."),
        new("imax", Movement, "Integral limit", "thousandths", 0, 1000, 200, "The most drive the integral term may add."),
        new("slew", Movement, "Slew", "thousandths per ms", 0, 1000, 50, "The most the drive may change in a millisecond."),
        new("alpha", Movement, "Wiper smoothing", "thousandths", 10, 1000, 400, "1000 is no smoothing."),
        new("startband", Movement, "Start band", "levels", 1, 200, 10, "A fader at rest moves when it is this far off."),
        new("settle", Movement, "Settle time", "ms", 0, 2000, 50, "Inside the deadband this long: arrived."),
        new("stallduty", Limits, "Stall drive", "thousandths", 50, 1000, 250, "Driven at least this hard..."),
        new("stallcounts", Limits, "Stall movement", "counts", 1, 500, 12, "...and moved less than this..."),
        new("stallms", Limits, "Stall time", "ms", 20, 2000, 150, "...for this long: the motor is cut."),
        new("movemax", Limits, "Longest move", "ms", 100, 10000, 2000, "A move that takes longer is cut."),
        new("blocked", Limits, "Wait after a cut", "ms", 100, 60000, 1000, "Before the fader is tried again."),
        new("tries", Limits, "Tries", "", 1, 10, 3, "How often a cut fader is tried in all."),
        new("calduty", Calibration, "Drive to the stops", "thousandths", 100, 1000, 350, "While calibration looks for a stop."),
        new("calstill", Calibration, "Still time", "ms", 50, 2000, 200, "A reading still for this long is a stop."),
        new("calmax", Calibration, "Longest search", "ms", 500, 20000, 4000, "Either search gives up after this long."),
        new("calspan", Calibration, "Least span", "counts", 100, 4000, 1200, "Less between the stops is no calibration."),
        new("calmargin", Calibration, "End margin", "counts", 0, 200, 12, "Taken off each end, so 0 and 100 % can be reached."),
        new("touchon", Touch, "Touch threshold", "thousandths", 500, 999, 900, "A touch is a count under this much of its resting value."),
        new("touchoff", Touch, "Release threshold", "thousandths", 500, 999, 950, "Never lower than the touch threshold."),
        new("touchalpha", Touch, "Drift", "millionths", 0, 1000000, 20000, "How fast the resting value follows drift."),
        new("touchhold", Touch, "Release hold", "readings", 1, 100, 2, "Readings back up before a release counts."),
        new("ilim", Hardware, "Motor current limit", "mA", 300, 1030, 300, "The supply may allow less."),
        new("oled", Hardware, "Display controller", "0 SH1106, 1 SSD1306", 0, 1, 0, "The wrong one shows a shifted or scrambled picture."),
        new("ledgamma", Hardware, "Even LED dimming", "0 or 1", 0, 1, 1, "1 makes 50 % look half as bright."),
    ];

    public static TuningInfo? Find(string name) => Known.FirstOrDefault(info => info.Name == name);
}
