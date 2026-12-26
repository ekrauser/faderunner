using Faderunner.Core.Updates;

namespace Faderunner.Core.Tests;

public sealed class AppReleaseTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("faderunner-test").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private static readonly string Hash = new('a', 64);

    private static string Answer(string tag = "v1.0.12", string name = "Faderunner.zip", string? digest = null,
        string url = "https://api.github.com/repos/ekrauser/faderunner/releases/assets/7") =>
        $$"""{"tag_name":"{{tag}}","body":"- One\n- Two\n","assets":[{"name":"other.txt","url":"x","size":1},{"name":"{{name}}","url":"{{url}}","size":1234,"digest":"{{digest ?? "sha256:" + Hash}}"}]}""";

    [Fact]
    public void GitHubs_answer_is_read()
    {
        AppRelease release = AppRelease.Parse(Answer(), out string? why)!;
        Assert.Null(why);
        Assert.Equal(new Version(1, 0, 12), release.Version);
        Assert.Equal("- One\n- Two", release.Notes);
        Assert.Equal(1234, release.Size);
        Assert.Equal(Hash.ToUpperInvariant(), release.Sha256);
    }

    [Fact]
    public void A_release_that_could_not_be_checked_or_is_elsewhere_is_refused_with_the_reason()
    {
        (string Json, string Why)[] bad =
        [
            (Answer(tag: "nightly"), "not a version"),
            (Answer(tag: "v1.0"), "not a version"),
            (Answer(name: "Something.zip"), "has no Faderunner.zip"),
            (Answer(digest: ""), "no checksum"),
            (Answer(digest: "sha256:abc"), "no checksum"),
            (Answer(url: "https://example.com/x"), "not GitHub's API"),
            (Answer(url: "http://api.github.com/x"), "not GitHub's API"),
            ("{}", "could not be read"),
            ("<html>", "could not be read"),
        ];
        foreach ((string json, string expected) in bad)
        {
            Assert.Null(AppRelease.Parse(json, out string? why));
            Assert.Contains(expected, why);
        }
    }

    [Fact]
    public void The_tenth_release_is_newer_than_the_ninth()
    {
        Assert.True(AppRelease.TryVersion("v1.0.10", out Version? ten) && AppRelease.TryVersion("1.0.9", out Version? nine) && ten > nine);
    }

    private string Make(string name, params (string File, string Text)[] files)
    {
        string made = Path.Combine(folder, name);
        foreach ((string file, string text) in files)
        {
            string path = Path.Combine(made, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        return made;
    }

    [Fact]
    public void A_swap_changes_the_apps_files_and_no_others_and_can_be_undone()
    {
        string app = Make("app", ("a.dll", "old"), ("gone.dll", "old"), ("Fonts/f.txt", "old"));
        string previous = Path.Combine(folder, "previous");
        FolderSwap.Copy(app, previous);
        File.WriteAllText(Path.Combine(app, "the owner's.txt"), "mine");
        string next = Make("next", ("a.dll", "new"), ("de/added.dll", "new"), ("Fonts/f.txt", "new"));

        FolderSwap.Replace(app, next, previous, TimeSpan.Zero);
        Assert.Equal("new", File.ReadAllText(Path.Combine(app, "a.dll")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(app, "de", "added.dll")));
        Assert.False(File.Exists(Path.Combine(app, "gone.dll")));

        FolderSwap.Replace(app, previous, next, TimeSpan.Zero);
        Assert.Equal("old", File.ReadAllText(Path.Combine(app, "a.dll")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(app, "gone.dll")));
        Assert.False(File.Exists(Path.Combine(app, "de", "added.dll")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(app, "the owner's.txt")));
    }
}
