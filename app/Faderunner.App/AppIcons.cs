namespace Faderunner.App;

/// <summary>The app's icons, drawn by art/logo_gen.py and embedded in the program.</summary>
internal static class AppIcons
{
    /// <summary>For a window's Icon property: every size, so Windows picks the title bar's and the taskbar's.</summary>
    public static Icon Window { get; } = Load("faderunner.ico", null);

    /// <summary>The same picture for a WPF window. WPF picks the size from the frame's decoder.</summary>
    public static System.Windows.Media.ImageSource WindowImage { get; } = LoadImage("faderunner.ico");

    /// <summary>The tray icon while a device is connected.</summary>
    public static Icon Tray { get; } = Load("faderunner.ico", SystemInformation.SmallIconSize);

    /// <summary>The tray icon with no device: the same picture without colour, every fader at the bottom.</summary>
    public static Icon TrayOffline { get; } = Load("faderunner-offline.ico", SystemInformation.SmallIconSize);

    private static System.Windows.Media.Imaging.BitmapFrame LoadImage(string name)
    {
        using Stream stream = Open(name);
        return System.Windows.Media.Imaging.BitmapFrame.Create(
            stream,
            System.Windows.Media.Imaging.BitmapCreateOptions.None,
            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
    }

    private static Stream Open(string name) =>
        typeof(AppIcons).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("The program has no icon " + name + " in it.");

    private static Icon Load(string name, Size? size)
    {
        using Stream stream = Open(name);
        return size is Size wanted ? new Icon(stream, wanted) : new Icon(stream);
    }
}
