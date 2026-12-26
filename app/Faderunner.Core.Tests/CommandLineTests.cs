using Faderunner.Core.Settings;

namespace Faderunner.Core.Tests;

/// <summary>
/// What a command line is held to before anything starts. The program's own list of
/// arguments is in Program.cs; this one has an argument of each kind.
/// </summary>
public class CommandLineTests
{
    private static readonly Argument[] Known =
    [
        new("--demo"),
        new("--shots", ArgumentValue.Text, With: "--demo"),
        new("--dark", With: "--demo"),
        new("--probe", ArgumentValue.Number),
        new("--flash", ArgumentValue.Text),
        new("--stdio", With: "--flash"),
    ];

    private static string? Fault(params string[] args) => CommandLine.Fault(args, Known);

    [Fact]
    public void No_arguments_is_the_tray_app_and_is_taken() => Assert.Null(Fault());

    [Theory]
    [InlineData("--demo")]
    [InlineData("--demo", "--dark")]
    [InlineData("--dark", "--demo")]
    [InlineData("--demo", "--shots", @"C:\pictures")]
    [InlineData("--probe")]
    [InlineData("--probe", "10")]
    [InlineData("--flash", "build/faderunner.bin")]
    [InlineData("--flash", "build/faderunner.bin", "--stdio")]
    public void What_the_program_takes_is_let_through(params string[] args) => Assert.Null(Fault(args));

    [Theory]
    [InlineData("--demmo", "--demmo")]            // misspelt
    [InlineData("--Demo", "--Demo")]              // the program reads them in lower case only
    [InlineData("demo", "demo")]                  // no dashes
    [InlineData("--image", "--image", "x.bin")]   // one that only a newer build knows
    [InlineData("--verbose", "--demo", "--verbose")]
    [InlineData("abc", "--probe", "abc")]         // not a number, so not --probe's
    [InlineData("6", "--probe", "5", "6")]        // one number, not two
    [InlineData("x", "--demo", "--dark", "x")]    // --dark takes nothing after it
    public void An_argument_it_does_not_know_is_named(string named, params string[] args)
    {
        string? fault = Fault(args);

        Assert.NotNull(fault);
        Assert.Contains("\"" + named + "\"", fault);
    }

    [Theory]
    [InlineData("--dark")]
    [InlineData("--shots", @"C:\pictures")]
    [InlineData("--stdio")]
    public void An_option_without_what_it_is_an_option_of_is_refused(params string[] args)
    {
        string? fault = Fault(args);

        Assert.NotNull(fault);
        Assert.StartsWith(args[0] + " is an option of ", fault);
    }

    [Fact]
    public void A_file_or_folder_is_not_taken_for_an_argument()
    {
        Assert.Null(Fault("--flash", "--odd-name.bin"));
        Assert.Null(Fault("--demo", "--shots", "demo"));
    }

    [Fact]
    public void A_value_left_out_is_the_programs_to_report()
    {
        // Program.cs says what --flash needs; this check only stops what nothing reads.
        Assert.Null(Fault("--flash"));
    }
}
