using System.Globalization;

namespace Faderunner.App;

/// <summary>A plain text log in %LOCALAPPDATA%\Faderunner. Started fresh when it passes 1 MB.</summary>
internal sealed class AppLog
{
    private const long MaxBytes = 1024 * 1024;
    private const int RecentLines = 200;
    private readonly object gate = new();
    private readonly Queue<string> recent = new();

    /// <param name="folder">Where to keep it instead: a run on fake parts has a log of its own.</param>
    public AppLog(string? folder = null)
    {
        folder ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Faderunner");
        Directory.CreateDirectory(folder);
        FilePath = Path.Combine(folder, "faderunner.log");
    }

    public string FilePath { get; }

    /// <summary>Goes up with every line, so that a window can tell whether there is anything new.</summary>
    public int Count { get; private set; }

    /// <summary>The last lines of this run, oldest first.</summary>
    public string[] Recent()
    {
        lock (gate)
        {
            return recent.ToArray();
        }
    }

    public void Write(string line)
    {
        string stamped = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + line + Environment.NewLine;
        lock (gate)
        {
            recent.Enqueue(stamped.TrimEnd());
            if (recent.Count > RecentLines)
            {
                recent.Dequeue();
            }
            Count++;
            try
            {
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxBytes)
                {
                    File.Move(FilePath, FilePath + ".old", overwrite: true);
                }
                File.AppendAllText(FilePath, stamped);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Logging must never take the app down.
            }
        }
    }
}
