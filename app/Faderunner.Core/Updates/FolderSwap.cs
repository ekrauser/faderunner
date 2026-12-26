namespace Faderunner.Core.Updates;

/// <summary>
/// Puts one version of the app's files in the place of another. Only files that one of the
/// two versions has are touched: anything else in the folder is left where it is.
/// </summary>
public static class FolderSwap
{
    /// <param name="target">The folder the app is installed in.</param>
    /// <param name="next">The files it is to have.</param>
    /// <param name="last">A copy of the files it has had: those that <paramref name="next"/> does not have are removed.</param>
    /// <param name="patience">How long a file may be in use: a program's files are let go a moment after it ends.</param>
    public static void Replace(string target, string next, string last, TimeSpan patience)
    {
        long end = Environment.TickCount64 + (long)patience.TotalMilliseconds;
        string[] files = Files(next);
        var kept = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        foreach (string file in files)
        {
            string to = Path.Combine(target, file);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            Persist(() => File.Copy(Path.Combine(next, file), to, overwrite: true), end);
        }
        foreach (string file in Files(last).Where(f => !kept.Contains(f)))
        {
            Persist(() => File.Delete(Path.Combine(target, file)), end);
        }
    }

    /// <summary>Copies a folder to one that is made fresh.</summary>
    public static void Copy(string from, string to)
    {
        if (Directory.Exists(to))
        {
            Directory.Delete(to, recursive: true);
        }
        Directory.CreateDirectory(to);
        Replace(to, from, to, TimeSpan.Zero);
    }

    private static string[] Files(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f))];

    private static void Persist(Action action, long end)
    {
        while (true)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && Environment.TickCount64 < end)
            {
                Thread.Sleep(100);
            }
        }
    }
}
