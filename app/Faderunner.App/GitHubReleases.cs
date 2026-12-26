using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Faderunner.Core.Updates;

namespace Faderunner.App;

/// <summary>Why there is no answer about releases, in words for the App page.</summary>
internal sealed class ReleaseException(string message) : Exception(message);

/// <summary>Where new versions of the app come from.</summary>
internal interface IReleases
{
    Task<AppRelease> Latest(string token, CancellationToken stop);

    Task Download(AppRelease release, string token, string file, Action<long> got, CancellationToken stop);
}

/// <summary>
/// The releases of the app's own repository, which is private: every request carries the
/// owner's token, which can read that one repository. A download is handed on by GitHub to
/// another host; HttpClient leaves the token out of a request it was redirected to.
/// </summary>
internal sealed class GitHubReleases : IReleases, IDisposable
{
    public const string Repository = "ekrauser/faderunner";

    private readonly HttpClient http;

    public GitHubReleases(HttpMessageHandler? handler = null)
    {
        http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = TimeSpan.FromMinutes(5);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Faderunner");
        http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    public async Task<AppRelease> Latest(string token, CancellationToken stop)
    {
        using HttpResponseMessage answer = await Ask(
            new Uri($"https://api.github.com/repos/{Repository}/releases/latest"), "application/vnd.github+json", token, stop);
        return AppRelease.Parse(await answer.Content.ReadAsStringAsync(stop), out string? why) ?? throw new ReleaseException(why!);
    }

    public async Task Download(AppRelease release, string token, string file, Action<long> got, CancellationToken stop)
    {
        using HttpResponseMessage answer = await Ask(release.Download, "application/octet-stream", token, stop);
        await using Stream from = await answer.Content.ReadAsStreamAsync(stop);
        await using FileStream to = File.Create(file);
        byte[] some = new byte[81920];
        long all = 0;
        for (int n; (n = await from.ReadAsync(some, stop)) > 0;)
        {
            await to.WriteAsync(some.AsMemory(0, n), stop);
            all += n;
            if (all > release.Size)
            {
                throw new ReleaseException("The download is longer than the release says it is.");
            }
            got(all);
        }
    }

    public void Dispose() => http.Dispose();

    private async Task<HttpResponseMessage> Ask(Uri address, string kind, string token, CancellationToken stop)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Accept.ParseAdd(kind);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpResponseMessage answer = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
        if (answer.IsSuccessStatusCode)
        {
            return answer;
        }
        HttpStatusCode code = answer.StatusCode;
        answer.Dispose();
        throw new ReleaseException(code switch
        {
            HttpStatusCode.Unauthorized => "GitHub did not take the token. It may have run out: make a new one.",
            HttpStatusCode.NotFound => "GitHub shows no release to this token. The token has to be able to read the contents of " + Repository + ".",
            _ => $"GitHub answered {(int)code}.",
        });
    }
}
