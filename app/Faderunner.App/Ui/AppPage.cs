using Faderunner.Core.Loading;
using Faderunner.Core.Mixing;

namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Controls;

/// <summary>
/// The app itself: the board's state, its firmware beside the firmware this app carries and
/// the button that loads one onto the other, starting with Windows, the settings file, the
/// log. Nothing is loaded without a click on this page.
/// </summary>
internal sealed class AppPage : Page
{
    private readonly ControlHub hub;
    private readonly TextBlock board = Parts.Read("", 14, "Bright");
    private readonly Cable cable = new();
    private readonly TextBlock boardDetail = Parts.Text("", 14, "Soft", wrap: true);
    private readonly TextBlock onBoard = Parts.Block("", 30, "Bright");
    private readonly TextBlock inApp = Parts.Block("", 30, "Bright");
    private readonly TextBlock firmwareNote = Parts.Text("", 14, "Soft", wrap: true);
    private readonly Button update;
    private readonly Button choose;
    private readonly StackPanel actions;
    private readonly TextBlock fileLine = Parts.Text("", 14, "Text", wrap: true);
    private readonly Button loadFile;
    private readonly StackPanel fileRow;
    private readonly TextBlock fileProblem = Parts.Text("", 14, "Alert", wrap: true);
    private readonly TextBlock progressLine = Parts.Text("", 14);
    private readonly TextBlock resultWhat = Parts.Text("", 14, "Text", wrap: true);
    private readonly TextBlock resultBoard = Parts.Text("", 14, "Soft", wrap: true);
    private readonly TextBlock version = Parts.Block("", 20, "Bright");
    private readonly TextBlock versionNote = Parts.Text("", 14, "Soft", wrap: true);
    private readonly TextBlock versionProblem = Parts.Text("", 14, "Alert", wrap: true);
    private readonly TextBlock whatsNew = Parts.Text("", 14, "Text", wrap: true);
    private readonly Button updateApp;
    private readonly Button look;
    private readonly Button forgetToken;
    private readonly WrapPanel versionActions = new();
    private readonly PasswordBox token = new() { MaxLength = 256, Width = 250 };
    private readonly StackPanel tokenRow;
    private AppUpdateState? versionShown;
    private readonly CheckBox startup;
    private readonly TextBlock startupNote = Parts.Text("", 13, "Soft", wrap: true);
    private readonly TextBlock file;
    private readonly TextBlock fileNote = Parts.Text("", 13, "Alert", wrap: true);
    private readonly TextBox log;
    private int logShown = -1;
    private StartupState? startupShown;
    private UpdateState? updateShown;
    private bool? updatePrimary;

    public AppPage(ControlHub hub)
        : base("App")
    {
        this.hub = hub;

        // The firmware goes from the left to the right, over the cable between.
        Grid versions = Parts.Columns("*", "190", "*");
        versions.Margin = new Thickness(0, 18, 0, 0);
        versions.Children.Add(Parts.Slab(Parts.Stack(Parts.Label("Firmware in this app"), Tall(inApp), Parts.Read("Loaded only when you ask for it", 13, "Soft")), 16, 12).At(0));
        versions.Children.Add(cable.At(1));
        versions.Children.Add(Parts.Slab(Parts.Stack(Parts.Label("Firmware on the board"), Tall(onBoard), board), 16, 12).At(2));

        update = Parts.Button(UpdateOffer.Update, hub.Updates.LoadCarried);
        choose = Parts.Button("Load a file…", ChooseFile).Named("Load a firmware file");
        actions = Parts.Across(12, update, choose);
        loadFile = Parts.Button("Load it onto the board", hub.Updates.LoadFile, primary: true);
        fileRow = Parts.Stack(fileLine, Parts.Across(12, loadFile, Parts.Button("Forget the file", hub.Updates.ForgetFile)));
        ((FrameworkElement)fileRow.Children[1]).Margin = new Thickness(0, 10, 0, 0);

        foreach (FrameworkElement part in new FrameworkElement[] { boardDetail, firmwareNote, actions, fileRow, fileProblem, progressLine, resultWhat, resultBoard })
        {
            part.MaxWidth = 720;
            part.HorizontalAlignment = HorizontalAlignment.Left;
            part.Margin = new Thickness(0, 14, 0, 0);
        }
        resultBoard.Margin = new Thickness(0, 4, 0, 0);
        firmwareNote.Margin = new Thickness(0, 12, 0, 0);

        updateApp = Parts.Button("Update now", () => hub.App?.UpdateNow(), primary: true);
        look = Parts.Button("Look for a new version", () => hub.App?.CheckNow());
        forgetToken = Parts.Button("Forget the token", () => hub.App?.SetToken(null));
        foreach (Button button in new[] { updateApp, look, forgetToken })
        {
            button.Margin = new Thickness(0, 0, 12, 8);
            versionActions.Children.Add(button);
        }
        token.Named("The GitHub token for updates");
        tokenRow = Parts.Across(10, token, Parts.Button("Keep it", () =>
        {
            if (token.Password.Length > 0)
            {
                hub.App?.SetToken(token.Password);
                token.Clear();
            }
        }));
        foreach (FrameworkElement part in new FrameworkElement[] { versionNote, whatsNew, versionProblem, versionActions, tokenRow })
        {
            part.MaxWidth = 720;
            part.HorizontalAlignment = HorizontalAlignment.Left;
            part.Margin = new Thickness(0, 10, 0, 0);
        }

        startup = Parts.Switch("Start Faderunner when I sign in to Windows", hub.SetStartup);
        startup.HorizontalAlignment = HorizontalAlignment.Left;
        startupNote.Margin = new Thickness(29, 6, 0, 0);
        startupNote.MaxWidth = 700;
        startupNote.HorizontalAlignment = HorizontalAlignment.Left;

        file = Parts.Text(hub.ConfigPath, 13);
        file.ToolTip = Parts.Text(hub.ConfigPath);
        fileNote.Margin = new Thickness(0, 8, 0, 0);
        StackPanel fileButtons = Parts.Across(12, Parts.Button("Open its folder", () =>
        {
            Directory.CreateDirectory(hub.ConfigFolder);
            hub.OpenWithShell(hub.ConfigFolder);
        }), Parts.Button("Read it again", hub.Reload));
        fileButtons.Margin = new Thickness(0, 12, 0, 0);

        log = new TextBox
        {
            IsReadOnly = true,
            Height = 190,
            FontSize = 13,
            Padding = new Thickness(12, 10, 12, 10),
            VerticalContentAlignment = VerticalAlignment.Top,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            TextWrapping = TextWrapping.Wrap,
        }.Named("The log's last lines");
        Button openLog = Parts.Button("Open the whole log", () => hub.OpenWithShell(hub.Log.FilePath));

        StackPanel program = Parts.Stack(
            Parts.Heading("This app"),
            Parts.Slab(Parts.Stack(version, versionNote, whatsNew, versionProblem, versionActions, tokenRow), 16, 14));
        StackPanel here = Parts.Stack(
            Parts.Heading("On this PC"),
            Parts.Slab(Parts.Stack(startup, startupNote), 16, 14),
            Gap(),
            Parts.Slab(Parts.Stack(
                Parts.Label("Settings file"),
                file,
                Parts.Text("Everything this window changes is kept here, and it can be edited by hand.", 13, "Soft", wrap: true),
                fileNote,
                fileButtons), 16, 14));
        Lay(
            versions,
            boardDetail,
            firmwareNote,
            progressLine,
            actions,
            fileRow,
            fileProblem,
            resultWhat,
            resultBoard,
            Parts.Halves(program, here),
            Parts.Heading("Log", beside: openLog),
            log);
    }

    /// <summary>A version stands in a line of one height, whether it is a number or a sentence.</summary>
    private static TextBlock Tall(TextBlock version)
    {
        version.Height = 44;
        version.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        version.LineHeight = 44;
        return version;
    }

    private static Border Gap() => new() { Height = 10 };

    /// <summary>A number large, and what is not one small enough to be read whole.</summary>
    private static void Show(TextBlock block, string version)
    {
        block.Set(version);
        block.FontSize = version.Length <= 8 ? 30 : 17;
        block.ToolTip = version.Length <= 8 ? null : Parts.Text(version, wrap: true);
    }

    public override void Shown(bool shown)
    {
        if (!shown)
        {
            hub.Updates.Dismiss();
        }
    }

    public override void Frame(double seconds, long milliseconds)
    {
        MixerSnapshot mixer = hub.Mixer;
        UpdateState updates = hub.Updates.State;
        bool inLoader = updates.Board.InLoader && !mixer.Connected;
        board.Set(
            updates.Busy ? "Loading firmware"
            : mixer.Connected ? "Connected, " + (hub.Port ?? "USB")
            : inLoader ? "In its loader"
            : mixer.DeviceProblem is not null || hub.PortProblem is not null ? "Not usable"
            : "Not connected");
        boardDetail.Set(
            updates.Busy ? "The app has let go of the board until the load is over."
            : mixer.Connected ? string.Empty
            : inLoader ? "It is on USB as its loader, and runs no firmware."
            : mixer.DeviceProblem
              ?? (hub.PortProblem is string why ? "Its serial port could not be opened: " + why
                  : "Looking for the board on USB once a second. Windows works as usual without it."));

        boardDetail.ShowIf(boardDetail.Text.Length > 0);

        // Before the blocks go in the cable is empty; after the last one it is full.
        UpdateProgress? load = updates.Busy ? updates.Progress : null;
        cable.Set(
            updates.Busy ? CableState.Busy
            : mixer.Connected ? CableState.On
            : mixer.DeviceProblem is not null || hub.PortProblem is not null ? CableState.Broken
            : CableState.Idle,
            load is null ? -1
            : load.Of > 0 ? (double)load.Done / load.Of
            : load.Step is UpdateStep.Starting or UpdateStep.Connecting ? 1 : 0);
        cable.Step(seconds);

        if (!ReferenceEquals(updates, updateShown))
        {
            updateShown = updates;
            ShowFirmware(updates);
        }

        AppUpdateState now = hub.App?.State ?? NoUpdates;
        if (!ReferenceEquals(now, versionShown))
        {
            versionShown = now;
            ShowVersion(now);
        }

        StartupState start = hub.Startup;
        if (!ReferenceEquals(start, startupShown))
        {
            startupShown = start;
            startup.Set(start.On);
            startup.IsEnabled = start.CanChange;
            startupNote.Set(start.Note ?? string.Empty);
            startupNote.ShowIf(start.Note is not null);
        }

        SettingsState settings = hub.Settings;
        string? note = settings.Problem is not null
            ? settings.Problem + " Changes made here work until the app closes and are not written down. Mend the file, then read it again."
            : settings.CommentsKeptIn is not null
                ? "The file had comments, which are lost when it is written. The old file is kept as " + Path.GetFileName(settings.CommentsKeptIn) + "."
                : null;
        fileNote.Set(note ?? string.Empty);
        fileNote.ShowIf(note is not null);

        int count = hub.Log.Count;
        if (count != logShown)
        {
            logShown = count;
            log.Text = string.Join("\n", hub.Log.Recent());
            log.ScrollToEnd();
        }
    }

    /// <summary>The button a person would press to load the firmware the app carries, if it is offered now.</summary>
    public bool PressUpdate()
    {
        if (update.Visibility != Visibility.Visible)
        {
            return false;
        }
        hub.Updates.LoadCarried();
        return true;
    }

    private static readonly AppUpdateState NoUpdates = new("run for a test", "It does not look for updates.", false, null, null, null, null);

    private void ShowVersion(AppUpdateState now)
    {
        bool can = now.WhyNot is null;
        version.Set("Faderunner " + now.Version);
        versionNote.Set(
            now.WhyNot
            ?? now.Working
            ?? (!now.HasToken ? "To look for new versions it needs a GitHub token that can read the contents of " + GitHubReleases.Repository + ", and nothing else."
                : now.Offered is not null ? $"Version {now.Offered.Version.ToString(3)} is there. The app closes, and starts again by itself. The faders stand still meanwhile."
                : now.Checked is DateTimeOffset at ? $"This is the newest version. Looked at {at:t}."
                : "It has not looked for a new version yet."));
        whatsNew.Set(now.Offered?.Notes ?? string.Empty);
        whatsNew.ShowIf(can && whatsNew.Text.Length > 0);
        versionProblem.Set(now.Problem ?? string.Empty);
        versionProblem.ShowIf(now.Problem is not null);
        updateApp.ShowIf(can && now.Offered is not null);
        updateApp.IsEnabled = now.Working is null;
        look.ShowIf(can && now.HasToken);
        look.IsEnabled = now.Working is null;
        forgetToken.ShowIf(can && now.HasToken);
        forgetToken.IsEnabled = now.Working is null;
        versionActions.ShowIf(can && now.HasToken);
        tokenRow.ShowIf(can && !now.HasToken);
    }

    private void ShowFirmware(UpdateState now)
    {
        UpdateOffer offer = now.Offer;
        Show(onBoard, offer.OnBoard);
        Show(inApp, offer.InApp);
        firmwareNote.Set(now.Available
            ? offer.Note
            : "The test faders stand in for the board here, and take no firmware.");
        firmwareNote.Coloured(TextBlock.ForegroundProperty, now.Available && offer.Alert ? "Alert" : "Soft");

        bool idle = now.Available && !now.Busy;
        bool offered = idle && offer.Button is not null;
        update.ShowIf(offered);
        if (offered)
        {
            update.Content = offer.Button;
            // The filled button for the way forward; the plain one for a thing that can be done.
            if (updatePrimary != offer.Recommended)
            {
                updatePrimary = offer.Recommended;
                if (offer.Recommended)
                {
                    update.SetResourceReference(StyleProperty, "Primary");
                }
                else
                {
                    update.ClearValue(StyleProperty);
                }
            }
        }
        choose.ShowIf(idle && offer.CanLoad);
        // By itself it stands at the left edge, not a gap in from it.
        choose.Margin = new Thickness(offered ? 12 : 0, 0, 0, 0);
        actions.ShowIf(update.Visibility == Visibility.Visible || choose.Visibility == Visibility.Visible);

        bool chosen = idle && now.File is not null;
        fileRow.ShowIf(chosen);
        if (now.File is FirmwareImage image)
        {
            fileLine.Set(string.Create(
                System.Globalization.CultureInfo.GetCultureInfo("en-US"),
                $"{now.FileName} is firmware {image.Version}, {image.Bytes.Length:N0} bytes."));
            loadFile.IsEnabled = offer.CanLoad;
        }
        fileProblem.Set(now.FileProblem ?? string.Empty);
        fileProblem.ShowIf(!now.Busy && now.FileProblem is not null);

        progressLine.ShowIf(now.Busy);
        progressLine.Set(now.Progress?.Text ?? string.Empty);

        UpdateResult? last = now.Busy ? null : now.Last;
        resultWhat.Set(last?.What ?? string.Empty);
        resultWhat.Coloured(TextBlock.ForegroundProperty, last is { Ok: false } ? "Alert" : "Text");
        resultWhat.ShowIf(last is not null);
        resultBoard.Set(last?.Board ?? string.Empty);
        resultBoard.ShowIf(last is not null);
    }

    private void ChooseFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Firmware to load onto the board",
            Filter = "Firmware (*.bin)|*.bin|All files|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            hub.Updates.Choose(dialog.FileName);
        }
    }
}
