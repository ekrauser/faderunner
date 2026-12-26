using Faderunner.Core.Protocol;

namespace Faderunner.Core.Mixing;

/// <summary>
/// One of the media sessions Windows keeps: what a program says it is playing. It is what
/// the media keys and the volume flyout work from, and a program has one only if it tells
/// Windows about its playback.
/// </summary>
/// <param name="AppId">
/// How Windows names the program here: its app user model ID. An executable's name for some
/// programs, a package's app for others, a word or a number the program chose for the rest.
/// </param>
/// <param name="Programs">
/// The programs that ID belongs to, as the faders know a program (<see cref="AppChanged.Key"/>):
/// an executable's name in lower case. Usually one. A packaged app can run several
/// executables under one ID, and its sound may come from any of them. Empty when the reader
/// could not tell whose the ID is.
/// </param>
/// <param name="Playing">Playing now: not paused, stopped, closed or between tracks.</param>
/// <param name="Current">The session Windows would give the media keys to.</param>
public sealed record MediaSession(
    string AppId, IReadOnlyList<string> Programs, bool Playing, bool Current, string Artist, string Title);

/// <summary>
/// The media sessions of this PC, or a stand-in for them. <see cref="Changed"/> is raised on
/// the engine's thread, with every session there is, whenever one comes, goes or changes.
/// </summary>
public interface IMediaSessions : IDisposable
{
    event Action<IReadOnlyList<MediaSession>>? Changed;

    void Start();
}

/// <summary>What a display's second line says for a program, from the media sessions.</summary>
public static class NowPlaying
{
    /// <summary>Between the artist and the title.</summary>
    public const string Separator = " - ";

    /// <summary>The most of the line an artist may take when the two together are too long for it.</summary>
    public const int MaxArtistBytes = 24;

    /// <summary>
    /// The line for each program that is playing something, by program. A program with
    /// several sessions shows a playing one: the one Windows calls current if it is among
    /// them, or else the first listed. A session that is not playing, or that has no words
    /// the display can draw, gives no line.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Lines(IReadOnlyList<MediaSession> sessions)
    {
        var lines = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (MediaSession session in sessions.OrderByDescending(s => s.Current))
        {
            if (!session.Playing)
            {
                continue;
            }
            string line = Line(session.Artist, session.Title);
            if (line.Length == 0)
            {
                continue;
            }
            foreach (string program in session.Programs)
            {
                lines.TryAdd(program, line);
            }
        }
        return lines;
    }

    /// <summary>
    /// Artist and title as one line that the display can draw and the protocol can carry:
    /// "Artist - Title", or the one of the two there is. What is too long is cut and ends
    /// in an ellipsis, the artist first so that the title keeps most of the room.
    /// </summary>
    public static string Line(string? artist, string? title)
    {
        string who = DisplayText.Plain(artist);
        string what = DisplayText.Plain(title);
        if (who.Length == 0 || what.Length == 0)
        {
            return DisplayText.Fit(who + what, ProtocolConstants.MaxSecondLineBytes);
        }
        if (DisplayText.Bytes(who + Separator + what) > ProtocolConstants.MaxSecondLineBytes)
        {
            who = DisplayText.Fit(who, MaxArtistBytes);
        }
        return DisplayText.Fit(who + Separator + what, ProtocolConstants.MaxSecondLineBytes);
    }
}
