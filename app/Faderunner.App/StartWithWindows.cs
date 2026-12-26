using Faderunner.Core.Settings;
using Microsoft.Win32;

namespace Faderunner.App;

/// <summary>Whether Windows starts the app at sign-in, as the App page shows it.</summary>
/// <param name="CanChange">False when this copy is not one to register.</param>
/// <param name="Note">What there is to know about it, or null.</param>
internal sealed record StartupState(bool On, bool CanChange, string? Note);

internal interface IStartupEntry
{
    StartupState Read();

    void Write(bool on);
}

/// <summary>
/// The per-user Run key, HKCU\Software\Microsoft\Windows\CurrentVersion\Run. No rights are
/// needed, and Task Manager's Startup page lists it and can switch it off by itself.
/// </summary>
internal sealed class RunKey : IStartupEntry
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string Name = "Faderunner";

    public StartupState Read()
    {
        string? command = Command(out string? why);
        using RegistryKey? run = Registry.CurrentUser.OpenSubKey(Run);
        string? registered = run?.GetValue(Name) as string;
        if (registered is null)
        {
            return new StartupState(false, command is not null, why);
        }
        if (!string.Equals(registered, command, StringComparison.OrdinalIgnoreCase))
        {
            return new StartupState(true, true, "Windows starts another copy: " + registered);
        }
        // Task Manager leaves the entry and marks it here; an odd first byte is "disabled".
        using RegistryKey? approved = Registry.CurrentUser.OpenSubKey(Approved);
        return approved?.GetValue(Name) is byte[] { Length: > 0 } mark && (mark[0] & 1) != 0
            ? new StartupState(false, false, "Switched off in Task Manager, Startup apps. Switch it on there.")
            : new StartupState(true, true, null);
    }

    public void Write(bool on)
    {
        using RegistryKey run = Registry.CurrentUser.CreateSubKey(Run);
        if (!on)
        {
            run.DeleteValue(Name, throwOnMissingValue: false);
        }
        else if (Command(out _) is string command)
        {
            run.SetValue(Name, command);
        }
    }

    private static string? Command(out string? why)
    {
        string folder = AppContext.BaseDirectory;
        bool network = Path.GetPathRoot(folder) is { Length: > 0 } root && root[0] != '\\'
            && new DriveInfo(root).DriveType == DriveType.Network;
        return StartupCommand.For(folder, network, File.Exists(Path.Combine(folder, "Faderunner.exe")), out why);
    }
}

/// <summary>A switch that is wired to nothing, for --demo.</summary>
internal sealed class FakeStartup : IStartupEntry
{
    private bool on;

    public StartupState Read() => new(on, true, null);

    public void Write(bool wanted) => on = wanted;
}
