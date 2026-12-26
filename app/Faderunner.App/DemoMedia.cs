using Faderunner.Core.Mixing;

namespace Faderunner.App;

/// <summary>
/// Tracks that nobody is playing, for --demo: one for each of <see cref="DemoAudio"/>'s
/// programs that sounds, each named to Windows in a different way. One of them moves on to
/// its next track now and then. Nothing here is read from Windows.
/// </summary>
internal sealed class DemoMedia(Worker worker, bool silent) : IMediaSessions
{
    private static readonly TimeSpan TrackLength = TimeSpan.FromSeconds(20);

    private static readonly string[] Album = ["Low Tide", "Paper Lanterns", "Slow Train to Halden"];

    private System.Threading.Timer? timer;
    private int track;

    public event Action<IReadOnlyList<MediaSession>>? Changed;

    public void Start()
    {
        worker.Post(Report);
        timer = new System.Threading.Timer(
            _ => worker.Post(() =>
            {
                track++;
                Report();
            }),
            null, TrackLength, TrackLength);
    }

    private void Report() => Changed?.Invoke(
    [
        // An ID the program chose, as a browser has. Too long for a display, so it runs through it.
        new MediaSession("308046B0AF4A39CB", ["firefox.exe"], !silent, false, "Night Bus Radio", "Rain on Sector Nine (live at the Substation)"),
        new MediaSession("Spotify.exe", ["spotify.exe"], !silent, true, "Mira Solano", Album[track % Album.Length]),
        // A packaged app, with no artist.
        new MediaSession("Tidewater_k3v9x2m7p1q4a!App", ["tidewater.exe"], !silent, false, string.Empty, "Harbour Lights"),
        // Paused: its fader shows no track.
        new MediaSession("vlc.exe", ["vlc.exe"], false, false, "Otto Brandt", "Night Shift"),
    ]);

    public void Dispose() => timer?.Dispose();
}
