namespace Faderunner.Core.Settings;

/// <summary>
/// What Windows is told to run at sign-in. It is Faderunner.exe, which the build puts beside
/// Faderunner.dll whichever of the two was started: dotnet.exe is a console program and
/// would open a terminal window at every sign-in.
/// </summary>
public static class StartupCommand
{
    /// <summary>
    /// The command, or null with the reason why there is none worth registering. A build
    /// folder on the WSL share is refused: it is there only once WSL has started, and
    /// Windows holds an exe from it behind an "Open File - Security Warning" (seen 2026-12-21).
    /// </summary>
    public static string? For(string programFolder, bool isNetworkDrive, bool exeExists, out string? why)
    {
        if (programFolder.StartsWith(@"\\", StringComparison.Ordinal) || isNetworkDrive)
        {
            why = "This copy runs from a network folder (the WSL share), which may not be there yet at sign-in, "
                + "and Windows asks before it runs a program from one. Publish the app to a folder on this PC and turn this on in that copy.";
            return null;
        }
        if (!exeExists)
        {
            why = "There is no Faderunner.exe beside this copy.";
            return null;
        }
        why = null;
        return "\"" + Path.TrimEndingDirectorySeparator(programFolder) + "\\Faderunner.exe\"";
    }
}
