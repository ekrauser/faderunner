using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Faderunner.App;

/// <summary>
/// Which program an app user model ID belongs to. A media session names its program by such
/// an ID and the faders name theirs by executable, so this is what joins the two. Windows
/// has no one call for it, because an ID is one of three things:
/// <list type="bullet">
/// <item>The executable's name, with or without folders before it ("Spotify.exe"): what
/// Windows makes up for a program that chose no ID.</item>
/// <item>A packaged app, "Family_publisher!App". A process of a package can be asked for its
/// ID, so the running processes are asked.</item>
/// <item>Whatever the program chose ("MSEdge", "308046B0AF4A39CB"). No process can be asked
/// for that, but the program's Start menu entry carries the same ID, and the entry says
/// which executable it starts.</item>
/// </list>
/// Nothing is remembered between calls: a package's processes come and go, and asking
/// every process on the workstation took about 3 ms (2026-12-22).
/// </summary>
internal static class AppIds
{
    /// <param name="Programs">The executables' names in lower case, as the faders key a program; empty if none was found.</param>
    /// <param name="How">How they were found, or what was tried, for --probe.</param>
    public sealed record Found(IReadOnlyList<string> Programs, string How);

    public static Found Find(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            return None("the session has no ID");
        }
        if (appId.Contains('!'))
        {
            return OfPackage(appId) ?? None("a packaged app, and no running process has this ID");
        }
        if (appId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return new Found([Key(appId)], "the ID is the executable");
        }
        return OfStartMenu(appId)
            ?? OfProcessName(appId)
            ?? None("no Start menu entry has this ID and no process has it as its name");
    }

    private static Found None(string why) => new([], why);

    /// <summary>The last part of a path, as the faders key a program: "firefox.exe".</summary>
    private static string Key(string path) =>
        path[(path.LastIndexOfAny(['\\', '/']) + 1)..].ToLowerInvariant();

    // ---- A packaged app: ask the processes ------------------------------------------

    private const uint QueryLimitedInformation = 0x1000;
    private const int ErrorInsufficientBuffer = 122;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, [Out] char[] id);

    /// <summary>The ID of a process that belongs to a package; null for one that does not, or that may not be asked.</summary>
    private static string? IdOfProcess(int processId)
    {
        IntPtr handle = OpenProcess(QueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            char[] buffer = new char[256];
            uint length = (uint)buffer.Length;
            int result = GetApplicationUserModelId(handle, ref length, buffer);
            if (result == ErrorInsufficientBuffer)
            {
                buffer = new char[length];
                result = GetApplicationUserModelId(handle, ref length, buffer);
            }
            // The length counts the zero at the end.
            return result == 0 && length > 1 ? new string(buffer, 0, (int)length - 1) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>Every executable that runs under the package's ID: an app and its helpers share one.</summary>
    private static Found? OfPackage(string appId)
    {
        var names = new List<string>();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (string.Equals(IdOfProcess(process.Id), appId, StringComparison.OrdinalIgnoreCase))
                    {
                        string name = process.ProcessName.ToLowerInvariant() + ".exe";
                        if (!names.Contains(name))
                        {
                            names.Add(name);
                        }
                    }
                }
                catch (InvalidOperationException)
                {
                    // It ended while it was being asked.
                }
            }
        }
        return names.Count > 0 ? new Found(names, "these run under this ID") : null;
    }

    // ---- An ID the program chose: its Start menu entry ------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct PropertyKey(Guid format, uint id)
    {
        public readonly Guid Format = format;
        public readonly uint Id = id;
    }

    /// <summary>System.Link.TargetParsingPath: what a shortcut starts.</summary>
    private static readonly PropertyKey LinkTarget = new(new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);

    private static readonly Guid ShellItem2 = new("7E9FB0D3-919F-4307-AB2E-9B1860310C93");

    /// <summary>
    /// IShellItem2, as far as GetString. Only that method is called; the ones before it are
    /// there to keep its place in the interface.
    /// </summary>
    [ComImport]
    [Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2
    {
        void BindToHandler();

        void GetParent();

        void GetDisplayName();

        void GetAttributes();

        void Compare();

        void GetPropertyStore();

        void GetPropertyStoreWithCreateObject();

        void GetPropertyStoreForKeys();

        void GetPropertyDescriptionList();

        void Update();

        void GetProperty();

        void GetCLSID();

        void GetFileTime();

        void GetInt32();

        [PreserveSig]
        int GetString(in PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] out string? value);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        string path, IntPtr bindContext, in Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out IShellItem2? item);

    /// <summary>
    /// What the Start menu entry with this ID starts. Windows lists every entry, by its ID,
    /// in the folder shell:AppsFolder.
    /// </summary>
    private static Found? OfStartMenu(string appId)
    {
        IShellItem2? item = null;
        try
        {
            if (SHCreateItemFromParsingName(@"shell:AppsFolder\" + appId, IntPtr.Zero, ShellItem2, out item) != 0 || item is null)
            {
                return null;
            }
            if (item.GetString(LinkTarget, out string? target) != 0 || string.IsNullOrWhiteSpace(target)
                || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return new Found([Key(target)], "its Start menu entry starts " + target);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (item is not null)
            {
                Marshal.ReleaseComObject(item);
            }
        }
    }

    // ---- Last: a process called what the ID says ------------------------------------

    private static Found? OfProcessName(string appId)
    {
        if (appId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return null;
        }
        Process[] same = Process.GetProcessesByName(appId);
        try
        {
            return same.Length > 0
                ? new Found([same[0].ProcessName.ToLowerInvariant() + ".exe"], "a running process has the ID as its name")
                : null;
        }
        finally
        {
            Array.ForEach(same, process => process.Dispose());
        }
    }
}
