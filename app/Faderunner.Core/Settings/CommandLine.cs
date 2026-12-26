namespace Faderunner.Core.Settings;

/// <summary>What may follow an argument on the command line.</summary>
public enum ArgumentValue
{
    /// <summary>Nothing.</summary>
    None,

    /// <summary>A whole number, or nothing.</summary>
    Number,

    /// <summary>Whatever comes next: a file or a folder.</summary>
    Text,
}

/// <summary>One argument the program takes.</summary>
/// <param name="Name">As it is typed, with its dashes.</param>
/// <param name="Value">What may follow it.</param>
/// <param name="With">The argument it is an option of, or null if it stands by itself.</param>
public sealed record Argument(string Name, ArgumentValue Value = ArgumentValue.None, string? With = null);

/// <summary>
/// The check a command line gets before anything is started. With no arguments the program is
/// the tray app on the real board and the real settings, so an argument it does not know has
/// to stop it. Read past, a misspelt --demo, an option of --demo without it, or an argument
/// only a newer build knows would start the real thing (seen 2026-12-22: an older build given
/// --image started the tray app).
/// </summary>
public static class CommandLine
{
    /// <summary>What is wrong with the arguments, or null if the program takes every one.</summary>
    public static string? Fault(IReadOnlyList<string> args, IReadOnlyList<Argument> known)
    {
        for (int i = 0; i < args.Count; i++)
        {
            string name = args[i];
            Argument? argument = known.FirstOrDefault(a => a.Name == name);
            if (argument is null)
            {
                return $"\"{name}\" is not an argument this program takes";
            }
            if (argument.With is string with && !args.Contains(with))
            {
                return $"{name} is an option of {with}";
            }
            // Its value is not looked at here. A file that is missing is the program's to say.
            bool follows = i + 1 < args.Count;
            if (follows && (argument.Value == ArgumentValue.Text
                || (argument.Value == ArgumentValue.Number && int.TryParse(args[i + 1], out _))))
            {
                i++;
            }
        }
        return null;
    }
}
