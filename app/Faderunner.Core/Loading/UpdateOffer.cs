using Faderunner.Core.Protocol;

namespace Faderunner.Core.Loading;

/// <summary>What the app knows of the board when it decides what to offer.</summary>
/// <param name="Answer">What the firmware answered the app's HELLO with; null while the app has no link to it.</param>
/// <param name="InLoader">The board is on USB as its loader.</param>
/// <param name="Loader">What the loader said of itself, if it could be asked.</param>
/// <param name="LoaderProblem">Why it could not be asked, as the end of a sentence.</param>
public sealed record BoardSeen(BoardAnswer? Answer, bool InLoader = false, LoaderInfo? Loader = null, string? LoaderProblem = null)
{
    public static readonly BoardSeen Nothing = new(Answer: null);
}

/// <summary>
/// What the control window's App page says about the board's firmware and the firmware the
/// app carries, and whether it offers to load the second onto the first. Nothing here
/// loads anything.
/// </summary>
/// <param name="OnBoard">The firmware on the board, in a few words.</param>
/// <param name="InApp">The firmware the app carries, in a few words.</param>
/// <param name="Note">How the two stand to each other, as sentences.</param>
/// <param name="Alert">The note is about something that is wrong.</param>
/// <param name="Button">What the button that loads the carried firmware says; null when it is not offered.</param>
/// <param name="Recommended">The button is the way forward, and not only a thing that can be done.</param>
/// <param name="CanLoad">A board is there that firmware can be loaded onto: a file may be chosen.</param>
public sealed record UpdateOffer(
    string OnBoard, string InApp, string Note, bool Alert, string? Button, bool Recommended, bool CanLoad)
{
    public const string Update = "Update the board";

    private const string NoneCarried = "This app was built without firmware.";
    private const string Rebuild = "build the firmware and the app again from one source";
    private const string Off = "Its motors and button lights are off.";

    public static UpdateOffer For(BoardSeen board, CarriedFirmware carried, int appProtocol = ProtocolConstants.Version)
    {
        FirmwareImage? image = carried.Image;
        bool speaks = image is not null && carried.Protocol == appProtocol;
        string inApp = image is null ? (carried.Problem is null ? "None" : "None that can be used")
            : speaks ? image.Version
            : carried.Protocol > 0 ? $"{image.Version}, speaking protocol {carried.Protocol}"
            : $"{image.Version}, speaking a protocol the build did not name";
        // Why the carried firmware cannot be offered, when it cannot.
        string? unfit = image is null ? carried.Problem ?? NoneCarried
            : speaks ? null
            : $"The firmware this app carries does not speak protocol {appProtocol}, which this app speaks, so it is not offered: {Rebuild}.";
        string load = image is null ? string.Empty : $"Load {image.Version} onto the board";

        if (board.InLoader)
        {
            return InLoader(board, image, inApp, unfit, load);
        }
        if (board.Answer is not BoardAnswer answer)
        {
            return new UpdateOffer(
                "No board to ask", inApp,
                unfit ?? "With a board connected, this page says whether its firmware is the one this app carries.",
                carried.Problem is not null, null, false, false);
        }

        bool usable = answer.Protocol == appProtocol;
        string onBoard = usable ? answer.Firmware : $"{answer.Firmware}, speaking protocol {answer.Protocol}";
        if (FirmwareVersion.IsBeforeTheLoader(answer.Firmware))
        {
            return new UpdateOffer(
                onBoard, inApp,
                $"Firmware {answer.Firmware} is from before the loader, so nothing can be loaded onto this board from here. "
                + "Behind a USB hub, make -C firmware/stm32 recover HUB=1 puts the loader and the firmware on it (docs/firmware.md).",
                !usable, null, false, false);
        }
        int? order = image is null ? null : FirmwareVersion.Compare(image.Version, answer.Firmware);

        if (!usable)
        {
            string lead = $"The board speaks protocol {answer.Protocol} and this app speaks {appProtocol}, so the app cannot use it.";
            if (unfit is not null)
            {
                return new UpdateOffer(
                    onBoard, inApp,
                    $"{lead} {unfit} A firmware file that speaks protocol {appProtocol} can be loaded, or an app that speaks protocol {answer.Protocol} used.",
                    true, null, false, true);
            }
            return order < 0
                ? new UpdateOffer(
                    onBoard, inApp,
                    $"{lead} This app carries {image!.Version}, which speaks protocol {appProtocol} and is older than the board's: a newer app would use the board as it is.",
                    true, load, false, true)
                : new UpdateOffer(
                    onBoard, inApp, $"{lead} This app carries {image!.Version}, which speaks protocol {appProtocol}.",
                    true, Update, true, true);
        }

        if (unfit is not null)
        {
            return new UpdateOffer(
                onBoard, inApp,
                image is null && carried.Problem is null
                    ? NoneCarried + " It cannot say whether the board's is current; a firmware file can be loaded."
                    : unfit + " A firmware file can be loaded.",
                image is not null || carried.Problem is not null, null, false, true);
        }
        return order switch
        {
            0 => new UpdateOffer(onBoard, inApp, "The board has the firmware this app carries.", false, null, false, true),
            > 0 => new UpdateOffer(onBoard, inApp, "This app carries newer firmware than the board has.", false, Update, true, true),
            < 0 => new UpdateOffer(onBoard, inApp, "The board has newer firmware than this app carries.", false, load, false, true),
            _ => new UpdateOffer(
                onBoard, inApp, "The two differ, and what they are called does not say which is newer.", false, load, false, true),
        };
    }

    private static UpdateOffer InLoader(BoardSeen board, FirmwareImage? image, string inApp, string? unfit, string load)
    {
        if (board.Loader is not LoaderInfo info)
        {
            string asked = board.LoaderProblem is null
                ? "The board is in its loader. Asking it what it holds."
                : $"The board is in its loader, and could not be asked what it holds: {board.LoaderProblem}. Another program may be loading it.";
            return new UpdateOffer(
                "Not known", inApp, unfit is null ? asked : $"{asked} {unfit}",
                board.LoaderProblem is not null, board.LoaderProblem is null || unfit is not null ? null : load, false,
                board.LoaderProblem is not null);
        }
        if (info.Protocol != LoaderClient.Protocol)
        {
            return new UpdateOffer(
                "Not known", inApp,
                $"The board is in its loader, which speaks version {info.Protocol} of the loader's protocol. This app speaks version {LoaderClient.Protocol} and cannot load through it.",
                true, null, false, false);
        }

        bool whole = info.Image == "OK";
        string onBoard = whole ? $"{info.Version}, not running"
            : info.Version.Length > 0 ? $"{info.Version}, not whole"
            : "None";
        string state = info.Why == "HUNG" && whole
            ? $"The board is in its loader: its watchdog ended three starts of firmware {info.Version} in a row. {Off}"
            : whole
                ? $"The board is in its loader because it was asked for. {Off} Firmware {info.Version} in its flash is whole, and starts when the board is unplugged and plugged in again."
                : info.Version.Length > 0
                    ? $"The board is in its loader: the firmware in its flash is not whole, which is what a load that was cut off leaves. {Off}"
                    : $"The board is in its loader: there is no firmware in its flash. {Off}";
        if (unfit is not null)
        {
            return new UpdateOffer(onBoard, inApp, $"{state} {unfit} A firmware file can be loaded.", true, null, false, true);
        }
        // The firmware that hung is the one this app carries: the same bytes again will hang again.
        bool same = whole && info.Why == "HUNG" && info.Version == image!.Version;
        return new UpdateOffer(
            onBoard, inApp,
            same ? state + " It is the firmware this app carries, and loading it again is unlikely to help." : state,
            true, load, !same, true);
    }
}
