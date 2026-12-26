using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using Faderunner.Core.Updates;

namespace Faderunner.App.Tests;

/// <summary>An update from the check to the restart, with a made-up GitHub and made-up programs.</summary>
public sealed class AppUpdaterTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("faderunner-test").FullName;
    private readonly List<string> log = [];
    private readonly FakeReleases releases = new();
    private readonly PasswordStore token;
    private readonly Installation here;
    private int handedOver;

    public AppUpdaterTests()
    {
        token = new PasswordStore(Path.Combine(folder, "token.bin"), "token", "a test");
        token.Write("secret-token");
        here = new Installation(new Version(1, 0, 5), Path.Combine(folder, "app"), Path.Combine(folder, "updates"), null);
        Directory.CreateDirectory(here.Folder);
        File.WriteAllText(Path.Combine(here.Folder, FinishUpdate.Program), "old");
        File.WriteAllText(Path.Combine(here.Folder, "Faderunner.dll"), "old");
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private AppUpdater Updater(Installation? at = null) => new(releases, token, at ?? here, _ => handedOver++, log.Add);

    private sealed class FakeReleases : IReleases
    {
        public byte[] Zip = MakeZip(FinishUpdate.Program, "Faderunner.dll");
        public string? Hash;
        public Version Version = new(1, 0, 6);
        public string? Refuses;
        public int Asked;

        public Task<AppRelease> Latest(string token, CancellationToken stop)
        {
            Asked++;
            Assert.Equal("secret-token", token);
            return Refuses is null
                ? Task.FromResult(new AppRelease(Version, "- New", new Uri("https://api.github.com/x"), Zip.Length, Hash ?? Convert.ToHexString(SHA256.HashData(Zip))))
                : throw new ReleaseException(Refuses);
        }

        public Task Download(AppRelease release, string token, string file, Action<long> got, CancellationToken stop)
        {
            File.WriteAllBytes(file, Zip);
            got(Zip.Length);
            return Task.CompletedTask;
        }
    }

    private static byte[] MakeZip(params string[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string file in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(file).Open());
                writer.Write("new");
            }
        }
        return stream.ToArray();
    }

    [Fact]
    public async Task A_newer_release_is_offered_once_and_nothing_is_done_until_asked()
    {
        using AppUpdater updater = Updater();
        int told = 0;
        updater.Found += _ => told++;
        await updater.Check();
        await updater.Check();
        Assert.Equal(new Version(1, 0, 6), updater.State.Offered!.Version);
        Assert.Equal((1, 0), (told, handedOver));
        Assert.False(Directory.Exists(here.Work));
        Assert.Null(updater.State.Working);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(4)]
    public async Task The_same_or_an_older_release_is_not_offered(int build)
    {
        releases.Version = new Version(1, 0, build);
        using AppUpdater updater = Updater();
        await updater.Check();
        Assert.Null(updater.State.Offered);
        Assert.NotNull(updater.State.Checked);
    }

    [Fact]
    public async Task A_build_of_the_PCs_own_and_one_without_a_token_ask_nobody()
    {
        using (AppUpdater own = Updater(here with { WhyNot = "own" }))
        {
            await own.Check();
        }
        token.Forget();
        using AppUpdater without = Updater();
        await without.Check();
        Assert.Equal(0, releases.Asked);
    }

    [Fact]
    public async Task A_refusal_is_shown_and_the_token_is_in_no_text()
    {
        releases.Refuses = "GitHub did not take the token.";
        using AppUpdater updater = Updater();
        await updater.Check();
        Assert.Contains("did not take the token", updater.State.Problem);
        Assert.DoesNotContain(log, line => line.Contains("secret-token"));
    }

    [Fact]
    public async Task Asked_for_it_is_downloaded_checked_and_handed_over_with_the_old_version_put_aside()
    {
        using AppUpdater updater = Updater();
        bool left = false;
        updater.Leave += () => left = true;
        await updater.Check();
        await updater.Update();
        Assert.True(left);
        Assert.Equal(1, handedOver);
        Assert.Equal("new", File.ReadAllText(Path.Combine(here.Fresh, FinishUpdate.Program)));
        Assert.Equal("old", File.ReadAllText(Path.Combine(here.Previous, FinishUpdate.Program)));
        Assert.Equal("old", File.ReadAllText(Path.Combine(here.Folder, FinishUpdate.Program)));
    }

    [Fact]
    public async Task A_download_that_is_not_the_release_changes_nothing()
    {
        releases.Hash = new string('0', 64);
        await Stays("not what the release says");
        releases.Hash = null;
        releases.Zip = MakeZip("readme.txt");
        await Stays("has no Faderunner.exe");
    }

    [Fact]
    public async Task No_update_starts_while_the_board_takes_firmware()
    {
        using AppUpdater updater = Updater();
        await updater.Check();
        updater.Blocked = () => true;
        await updater.Update();
        Assert.Contains("taking firmware", updater.State.Problem);
        Assert.Equal(0, handedOver);
    }

    private async Task Stays(string why)
    {
        using AppUpdater updater = Updater();
        await updater.Check();
        await updater.Update();
        Assert.Contains(why, updater.State.Problem);
        Assert.Null(updater.State.Working);
        Assert.Equal(0, handedOver);
        Assert.Equal("old", File.ReadAllText(Path.Combine(here.Folder, FinishUpdate.Program)));
    }

    private sealed class FakeRun(bool ended) : FinishUpdate.IRunning
    {
        public bool Killed;

        public bool Ended => ended;

        public void Kill() => Killed = true;

        public void Dispose()
        {
        }
    }

    private async Task Ready()
    {
        using AppUpdater updater = Updater();
        await updater.Check();
        await updater.Update();
    }

    private FinishUpdate Finisher(Func<FinishUpdate.IRunning> start, bool closed = true) =>
        new(here, () => closed, start, log.Add) { Patience = TimeSpan.FromSeconds(1), ComeUp = TimeSpan.FromMilliseconds(400) };

    private string Installed => File.ReadAllText(Path.Combine(here.Folder, FinishUpdate.Program));

    [Fact]
    public async Task A_new_version_that_comes_up_stays()
    {
        await Ready();
        Assert.True(Finisher(() =>
        {
            Assert.Equal("new", Installed);
            Updater(here with { Version = new Version(1, 0, 6) }).CameUp();
            return new FakeRun(ended: false);
        }).Run());
        Assert.Equal("new", Installed);
        Assert.False(File.Exists(here.FailedMark));
    }

    [Theory]
    [InlineData(true)]  // it ends at once
    [InlineData(false)] // it hangs
    public async Task One_that_does_not_come_up_is_ended_and_the_old_one_put_back_and_it_is_not_pressed_on_anyone_again(bool ended)
    {
        await Ready();
        var started = new List<(string What, FakeRun Run)>();
        Assert.False(Finisher(() =>
        {
            started.Add((Installed, new FakeRun(ended)));
            return started[^1].Run;
        }).Run());
        Assert.Equal(["new", "old"], started.Select(s => s.What));
        Assert.True(started[0].Run.Killed);
        Assert.False(started[1].Run.Killed);
        Assert.Equal("old", Installed);

        File.WriteAllText(here.FailedMark, "1.0.6"); // the made-up program has no version to read
        using AppUpdater after = Updater();
        Assert.Contains("1.0.6 did not start", after.State.Problem);
        int told = 0;
        after.Found += _ => told++;
        await after.Check();
        Assert.Equal(0, told);
        Assert.NotNull(after.State.Offered);
        releases.Version = new Version(1, 0, 7);
        await after.Check();
        Assert.Equal(1, told);
    }

    [Fact]
    public async Task If_the_app_does_not_close_nothing_is_changed()
    {
        await Ready();
        Assert.False(Finisher(() => throw new InvalidOperationException("started"), closed: false).Run());
        Assert.Equal("old", Installed);
    }

    private sealed class Handler(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Asked;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Asked = request;
            Assert.Equal("Bearer t", request.Headers.Authorization!.ToString());
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "did not take the token")]
    [InlineData(HttpStatusCode.NotFound, "no release to this token")]
    [InlineData(HttpStatusCode.BadGateway, "answered 502")]
    public async Task What_GitHub_refuses_is_said_in_words(HttpStatusCode code, string words)
    {
        var handler = new Handler(code, "");
        using var github = new GitHubReleases(handler);
        var ex = await Assert.ThrowsAsync<ReleaseException>(() => github.Latest("t", default));
        Assert.Contains(words, ex.Message);
        Assert.Equal("https://api.github.com/repos/ekrauser/faderunner/releases/latest", handler.Asked!.RequestUri!.ToString());
    }

    [Fact]
    public async Task A_download_longer_than_it_should_be_is_stopped()
    {
        using var github = new GitHubReleases(new Handler(HttpStatusCode.OK, "far too much"));
        var release = new AppRelease(new Version(1, 0, 6), "", new Uri("https://api.github.com/x"), 3, "");
        await Assert.ThrowsAsync<ReleaseException>(() => github.Download(release, "t", Path.Combine(folder, "z"), _ => { }, default));
    }
}
