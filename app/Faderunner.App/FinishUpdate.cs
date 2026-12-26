using System.Diagnostics;
using Faderunner.Core.Updates;

namespace Faderunner.App;

/// <summary>
/// The second half of an update, run by the copy of the old version: waits for the app to
/// end, puts the new files in place, starts it, and waits to hear that it came up. If it
/// does not, the old files go back and the old version is started.
/// </summary>
internal sealed class FinishUpdate(Installation at, Func<bool> ended, Func<FinishUpdate.IRunning> start, Action<string> log)
{
    public const string Argument = "--finish-update";
    public const string Program = "Faderunner.exe";

    /// <summary>The app that was started.</summary>
    internal interface IRunning : IDisposable
    {
        bool Ended { get; }

        void Kill();
    }

    /// <summary>How long a file may stay in use after the app has ended.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>How long the new version has to come up.</summary>
    public TimeSpan ComeUp { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>True if the new version runs.</summary>
    public bool Run()
    {
        if (!ended())
        {
            log("The update was given up: the app did not close. Nothing was changed.");
            return false;
        }
        try
        {
            FolderSwap.Replace(at.Folder, at.Fresh, at.Previous, Patience);
            File.Delete(at.UpMark);
            using IRunning app = start();
            if (CameUp(app))
            {
                log("The new version runs.");
                return true;
            }
            log("The new version did not come up. Putting the old one back.");
            app.Kill();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            log("The new version could not be put in place: " + ex.Message + " Putting the old one back.");
        }
        FolderSwap.Replace(at.Folder, at.Previous, at.Fresh, Patience);
        File.WriteAllText(at.FailedMark, FreshVersion());
        start().Dispose();
        return false;
    }

    /// <summary>What the argument does: this process is the copy, and <paramref name="folder"/> is where the app is installed.</summary>
    public static int Finish(string folder)
    {
        var log = new AppLog();
        string work = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!;
        var at = new Installation(new Version(0, 0, 0), folder, work, null);
        if (!File.Exists(Path.Combine(folder, Program)) || !File.Exists(Path.Combine(at.Fresh, Program)))
        {
            log.Write("There is no update to finish. Nothing was changed.");
            return 2;
        }
        try
        {
            return new FinishUpdate(at, AppHasEnded, () => new Started(Path.Combine(folder, Program)), log.Write).Run() ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            log.Write($"The old version could not be put back: {ex.Message} A whole copy of it is in {at.Previous}.");
            return 1;
        }
    }

    /// <summary>The app holds this mutex for as long as it runs.</summary>
    private static bool AppHasEnded()
    {
        using var single = new Mutex(initiallyOwned: false, App.Program.SingleInstance);
        try
        {
            if (!single.WaitOne(TimeSpan.FromSeconds(60)))
            {
                return false;
            }
        }
        catch (AbandonedMutexException)
        {
            // It ended without letting go, and the mutex is this one's now.
        }
        single.ReleaseMutex();
        return true;
    }

    private bool CameUp(IRunning app)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < ComeUp)
        {
            if (File.Exists(at.UpMark))
            {
                return true;
            }
            if (app.Ended)
            {
                return false;
            }
            Thread.Sleep(50);
        }
        return false;
    }

    private string FreshVersion()
    {
        string? text = FileVersionInfo.GetVersionInfo(Path.Combine(at.Fresh, "Faderunner.dll")).FileVersion;
        return Version.TryParse(text, out Version? v) ? v.ToString(3) : "unknown";
    }

    private sealed class Started : IRunning
    {
        private readonly Process process;

        public Started(string program) =>
            process = Process.Start(new ProcessStartInfo(program) { WorkingDirectory = Path.GetDirectoryName(program) })!;

        public bool Ended => process.HasExited;

        public void Kill()
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(10000);
            }
        }

        public void Dispose() => process.Dispose();
    }
}
