using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using Faderunner.Core.Updates;

namespace Faderunner.App;

/// <summary>What there is to show about the app's own version.</summary>
/// <param name="Version">This copy's version, in words.</param>
/// <param name="WhyNot">Why this copy does not update itself, or null.</param>
/// <param name="Offered">A newer release, or null.</param>
/// <param name="Working">What is being done now, or null.</param>
/// <param name="Problem">Why the last check or update came to nothing, or null.</param>
/// <param name="Checked">When GitHub last gave an answer.</param>
internal sealed record AppUpdateState(
    string Version, string? WhyNot, bool HasToken, AppRelease? Offered, string? Working, string? Problem, DateTimeOffset? Checked);

/// <summary>Where this copy is, and what it calls itself.</summary>
/// <param name="Folder">The folder it is installed in.</param>
/// <param name="Work">The folder for the download, the copy of the old version and the notes between the two.</param>
internal sealed record Installation(Version Version, string Folder, string Work, string? WhyNot)
{
    public string Fresh => Path.Combine(Work, "new");

    public string Previous => Path.Combine(Work, "previous");

    /// <summary>Written by a version that has come up: its number.</summary>
    public string UpMark => Path.Combine(Work, "came-up.txt");

    /// <summary>Written when a version did not come up and the old one was put back: its number.</summary>
    public string FailedMark => Path.Combine(Work, "did-not-start.txt");

    public static Installation OfThisCopy(string work)
    {
        Version built = typeof(Installation).Assembly.GetName().Version ?? new Version(0, 0, 0);
        var version = new Version(built.Major, built.Minor, Math.Max(built.Build, 0));
        string folder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string? why = version == new Version(0, 0, 0)
            ? "This copy was built on this PC and has no version number, so it does not look for updates."
            : folder.StartsWith(@"\\", StringComparison.Ordinal)
                ? "This copy runs from a network folder, so it does not look for updates."
                : null;
        return new Installation(version, folder, work, why);
    }
}

/// <summary>
/// Looks for a newer release of the app at the start and every few hours, and installs it
/// when asked. Nothing is downloaded or changed without a click. The files of a running
/// program cannot be replaced from inside it, so this copy is copied aside and that copy,
/// which is known to work, does it (<see cref="FinishUpdate"/>).
/// </summary>
internal sealed class AppUpdater : IDisposable
{
    private static readonly TimeSpan Every = TimeSpan.FromHours(3);
    private static readonly TimeSpan RemindEvery = TimeSpan.FromHours(24);

    private readonly IReleases releases;
    private readonly PasswordStore token;
    private readonly Installation here;
    private readonly Action<Installation> handOver;
    private readonly Action<string> log;
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim one = new(1, 1);
    private volatile AppUpdateState state;
    private Version? reminded;
    private DateTimeOffset remindedAt;

    /// <param name="handOver">Starts the copy that finishes the update.</param>
    public AppUpdater(IReleases releases, PasswordStore token, Installation here, Action<Installation> handOver, Action<string> log)
    {
        this.releases = releases;
        this.token = token;
        this.here = here;
        this.handOver = handOver;
        this.log = log;
        string name = here.Version == new Version(0, 0, 0) ? "a build of this PC's own" : here.Version.ToString(3);
        string? failed = Failed();
        state = new AppUpdateState(name, here.WhyNot, token.Has, null, null,
            failed is null ? null : $"Version {failed} did not start, so {name} was put back.", null);
    }

    public AppUpdateState State => state;

    /// <summary>A newer release to tell the owner of: when it is first seen, and once a day after that. On any thread.</summary>
    public event Action<AppRelease>? Found;

    /// <summary>The other copy waits for this one to end. On any thread.</summary>
    public event Action? Leave;

    /// <summary>True while the update may not go ahead, such as during a firmware load.</summary>
    public Func<bool> Blocked { get; set; } = () => false;

    public void Start()
    {
        log($"This is Faderunner {state.Version}." + (here.WhyNot is null ? string.Empty : " " + here.WhyNot));
        if (here.WhyNot is null)
        {
            _ = Task.Run(async () =>
            {
                using var clock = new PeriodicTimer(Every);
                do
                {
                    await Check();
                }
                while (await clock.WaitForNextTickAsync(stop.Token));
            }, stop.Token);
        }
    }

    /// <summary>This version runs: the copy that installed it is waiting to hear so.</summary>
    public void CameUp()
    {
        try
        {
            if (Directory.Exists(here.Work))
            {
                File.WriteAllText(here.UpMark, here.Version.ToString(3));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log("Could not note that this version runs: " + ex.Message);
        }
    }

    public void SetToken(string? typed)
    {
        if (typed is null)
        {
            token.Forget();
        }
        else
        {
            token.Write(typed.Trim());
        }
        state = state with { HasToken = token.Has, Offered = token.Has ? state.Offered : null, Problem = token.Problem };
        CheckNow();
    }

    public void CheckNow() => _ = Task.Run(Check);

    public void UpdateNow() => _ = Task.Run(Update);

    public async Task Check()
    {
        if (here.WhyNot is not null || !token.Has || !await one.WaitAsync(0))
        {
            return;
        }
        try
        {
            state = state with { Working = "Looking for a new version…" };
            if (token.Read() is not string key)
            {
                state = state with { Problem = token.Problem };
                return;
            }
            AppRelease latest = await releases.Latest(key, stop.Token);
            AppRelease? newer = latest.Version > here.Version ? latest : null;
            // One that did not start is offered on the page and not pressed on anyone.
            string? failed = Failed();
            bool bad = newer is not null && newer.Version.ToString(3) == failed;
            state = state with
            {
                Offered = newer,
                Checked = DateTimeOffset.Now,
                Problem = bad ? $"Version {failed} did not start here before, and the old version was put back." : null,
            };
            if (newer is not null && !bad && (newer.Version != reminded || DateTimeOffset.UtcNow - remindedAt >= RemindEvery))
            {
                reminded = newer.Version;
                remindedAt = DateTimeOffset.UtcNow;
                log($"Version {newer.Version.ToString(3)} is there; this is {state.Version}.");
                Found?.Invoke(newer);
            }
        }
        catch (Exception ex) when (Expected(ex))
        {
            state = state with { Problem = "Could not look for a new version. " + ex.Message };
            log(state.Problem!);
        }
        finally
        {
            state = state with { Working = null };
            one.Release();
        }
    }

    public async Task Update()
    {
        if (here.WhyNot is not null || state.Offered is not AppRelease release)
        {
            return;
        }
        if (Blocked())
        {
            state = state with { Problem = "The board is taking firmware. Update when that is over." };
            return;
        }
        if (!await one.WaitAsync(0))
        {
            return;
        }
        bool leaving = false;
        string version = release.Version.ToString(3);
        try
        {
            state = state with { Working = $"Downloading version {version}…", Problem = null };
            if (token.Read() is not string key)
            {
                state = state with { Problem = token.Problem ?? "There is no token." };
                return;
            }
            Directory.CreateDirectory(here.Work);
            string zip = Path.Combine(here.Work, AppRelease.ZipName);
            await releases.Download(release, key, zip,
                got => state = state with { Working = $"Downloading version {version}: {100 * got / Math.Max(release.Size, 1)} %" }, stop.Token);

            state = state with { Working = "Checking the download…" };
            await using (FileStream file = File.OpenRead(zip))
            {
                if (Convert.ToHexString(await SHA256.HashDataAsync(file, stop.Token)) != release.Sha256)
                {
                    throw new ReleaseException("The download is not what the release says it is. Nothing was changed.");
                }
            }
            if (Directory.Exists(here.Fresh))
            {
                Directory.Delete(here.Fresh, recursive: true);
            }
            ZipFile.ExtractToDirectory(zip, here.Fresh);
            File.Delete(zip);
            if (!File.Exists(Path.Combine(here.Fresh, FinishUpdate.Program)))
            {
                throw new ReleaseException("The release has no " + FinishUpdate.Program + " in it. Nothing was changed.");
            }
            FolderSwap.Copy(here.Folder, here.Previous);
            File.Delete(here.UpMark);
            File.Delete(here.FailedMark);
            if (Blocked())
            {
                throw new ReleaseException("The board is taking firmware. Update when that is over.");
            }
            state = state with { Working = $"Closing, to start again as version {version}…" };
            log($"Updating from {state.Version} to {version}.");
            handOver(here);
            leaving = true;
            Leave?.Invoke();
        }
        catch (Exception ex) when (Expected(ex))
        {
            state = state with { Problem = "The update did not go through. " + ex.Message };
            log(state.Problem!);
        }
        finally
        {
            if (!leaving)
            {
                state = state with { Working = null };
            }
            one.Release();
        }
    }

    public void Dispose() => stop.Cancel();

    /// <summary>Starts the copy put aside, which waits for this one to end.</summary>
    public static void StartCopy(Installation here)
    {
        var start = new ProcessStartInfo(Path.Combine(here.Previous, FinishUpdate.Program)) { WorkingDirectory = here.Previous };
        start.ArgumentList.Add(FinishUpdate.Argument);
        start.ArgumentList.Add(here.Folder);
        Process.Start(start)?.Dispose();
    }

    private string? Failed()
    {
        try
        {
            return File.Exists(here.FailedMark) ? File.ReadAllText(here.FailedMark).Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool Expected(Exception ex) => ex is ReleaseException or HttpRequestException or OperationCanceledException
        or IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception;
}
