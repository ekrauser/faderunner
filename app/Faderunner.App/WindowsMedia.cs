using System.Threading.Channels;
using Faderunner.Core.Mixing;
using Windows.Media.Control;

namespace Faderunner.App;

/// <summary>
/// The media sessions Windows keeps, which is where a browser or a player says what it is
/// playing (Windows.Media.Control, Windows 10 1809 and later). It only reads: nothing here
/// plays, pauses or skips.
///
/// Windows raises its events on threads of its own and the track has to be asked for with
/// a call that answers later, so none of this runs on the worker. One loop reads everything
/// again whenever anything has changed, a moment after the change so that a new title and
/// its artist arrive together, and hands the worker the whole list when it is different.
///
/// A call into Windows here can fail with any of a dozen exception types, depending on how
/// the failure is numbered, and a session can go between being listed and being asked. So
/// every such call is caught whole, and what fails is left out of the reading.
/// </summary>
internal sealed class WindowsMedia : IMediaSessions
{
    /// <summary>One session with what --probe prints beside it.</summary>
    public sealed record Reading(MediaSession Session, string Status, string Kind, string How)
    {
        /// <summary>All of it as one text, to tell whether a new reading says anything new.</summary>
        public string Told => string.Join(
            '\u001f',
            Session.AppId, string.Join('|', Session.Programs), Session.Playing, Session.Current, Session.Artist, Session.Title, Status, Kind);
    }

    /// <summary>How long after a change the sessions are read: a program sets the parts of a track one by one.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);

    /// <summary>How long until Windows is asked again for a list it refused.</summary>
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(30);

    private readonly Worker worker;
    private readonly Action<string> log;
    private readonly CancellationTokenSource stop = new();
    private readonly CancellationToken stopped;
    private readonly Channel<bool> wake = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly List<GlobalSystemMediaTransportControlsSession> watched = [];
    private Task? loop;
    private string? complaint;
    private int disposed;

    public WindowsMedia(Worker worker, Action<string> log)
    {
        this.worker = worker;
        this.log = log;
        stopped = stop.Token;
    }

    /// <summary>Raised on the worker thread.</summary>
    public event Action<IReadOnlyList<MediaSession>>? Changed;

    /// <summary>The same list at the same moment, with what --probe prints. Raised on the worker thread.</summary>
    public event Action<IReadOnlyList<Reading>>? Read;

    public void Start() => loop ??= Task.Run(Run);

    private async Task Run()
    {
        try
        {
            GlobalSystemMediaTransportControlsSessionManager manager = await Manager();
            manager.SessionsChanged += OnSessionsChanged;
            manager.CurrentSessionChanged += OnCurrentChanged;
            try
            {
                await Follow(manager);
            }
            finally
            {
                Quietly(() =>
                {
                    manager.SessionsChanged -= OnSessionsChanged;
                    manager.CurrentSessionChanged -= OnCurrentChanged;
                });
                Watch([]);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
        catch (Exception ex)
        {
            log("The media sessions are no longer followed, so the displays keep the tracks they have: " + ex.Message);
        }
    }

    /// <summary>Asks Windows for its list until it gives it.</summary>
    private async Task<GlobalSystemMediaTransportControlsSessionManager> Manager()
    {
        while (true)
        {
            try
            {
                return await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            }
            catch (Exception ex)
            {
                Complain("Windows gave no list of media sessions, so the displays show no tracks: " + ex.Message);
            }
            await Task.Delay(Retry, stopped);
        }
    }

    private async Task Follow(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        string? last = null;
        while (true)
        {
            stopped.ThrowIfCancellationRequested();
            Reading[] now;
            try
            {
                // Listening before reading: a change after this is heard, one before it is read.
                Watch(manager.GetSessions());
                now = await ReadAll(manager);
                complaint = null;
            }
            catch (Exception ex)
            {
                Complain("The media sessions could not be read: " + ex.Message);
                now = [];
            }
            string told = string.Join('\u001e', now.Select(reading => reading.Told));
            if (told != last)
            {
                last = told;
                MediaSession[] sessions = now.Select(reading => reading.Session).ToArray();
                worker.Post(() =>
                {
                    Changed?.Invoke(sessions);
                    Read?.Invoke(now);
                });
            }
            await wake.Reader.ReadAsync(stopped);
            await Task.Delay(Settle, stopped);
            while (wake.Reader.TryRead(out _))
            {
            }
        }
    }

    /// <summary>Everything Windows lists, in its order.</summary>
    private static async Task<Reading[]> ReadAll(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        string? current = null;
        try
        {
            current = manager.GetCurrentSession()?.SourceAppUserModelId;
        }
        catch (Exception)
        {
            // None is current.
        }
        var readings = new List<Reading>();
        foreach (GlobalSystemMediaTransportControlsSession session in manager.GetSessions())
        {
            try
            {
                string appId = session.SourceAppUserModelId ?? string.Empty;
                GlobalSystemMediaTransportControlsSessionPlaybackInfo? playback = session.GetPlaybackInfo();
                GlobalSystemMediaTransportControlsSessionMediaProperties? track = await session.TryGetMediaPropertiesAsync();
                AppIds.Found program = AppIds.Find(appId);
                readings.Add(new Reading(
                    new MediaSession(
                        appId,
                        program.Programs,
                        playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                        appId == current,
                        track?.Artist ?? string.Empty,
                        track?.Title ?? string.Empty),
                    playback?.PlaybackStatus.ToString() ?? "no playback info",
                    playback?.PlaybackType?.ToString() ?? "no type",
                    program.How));
            }
            catch (Exception)
            {
                // It went while it was being read. Its going raises an event, and the list is read again.
            }
        }
        return readings.ToArray();
    }

    /// <summary>Listens to these sessions and to no others.</summary>
    private void Watch(IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions)
    {
        foreach (GlobalSystemMediaTransportControlsSession session in watched)
        {
            Quietly(() =>
            {
                session.MediaPropertiesChanged -= OnTrackChanged;
                session.PlaybackInfoChanged -= OnPlaybackChanged;
            });
        }
        watched.Clear();
        foreach (GlobalSystemMediaTransportControlsSession session in sessions)
        {
            Quietly(() =>
            {
                session.MediaPropertiesChanged += OnTrackChanged;
                session.PlaybackInfoChanged += OnPlaybackChanged;
                watched.Add(session);
            });
        }
    }

    // Windows calls these on its own threads. They only ask for another reading.
    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) =>
        wake.Writer.TryWrite(true);

    private void OnCurrentChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) =>
        wake.Writer.TryWrite(true);

    private void OnTrackChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) =>
        wake.Writer.TryWrite(true);

    private void OnPlaybackChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) =>
        wake.Writer.TryWrite(true);

    /// <summary>Logged once, however often it happens in a row.</summary>
    private void Complain(string what)
    {
        if (what != complaint)
        {
            complaint = what;
            log(what);
        }
    }

    private static void Quietly(Action action)
    {
        try
        {
            action();
        }
        catch (Exception)
        {
            // Gone already.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }
        stop.Cancel();
        try
        {
            loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // It ended on a failure of its own.
        }
        stop.Dispose();
    }
}
