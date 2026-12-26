# Releases and app updates

A merge to `main` that changes the app or the firmware becomes a release on
GitHub, and the installed app offers it. Installing takes one click and never
happens by itself.

## How a release is made

`.github/workflows/release.yml` runs on a push to `main` that changes `app/`,
`firmware/` or the workflow. Docs and the enclosure do not start it. It can be
started by hand from the repository's Actions page.

| Job | Runs on | Does |
|---|---|---|
| `firmware` | `ubuntu-22.04`, whose ARM GCC is the 10.3 the firmware is developed with | The host tests and the firmware build. The emulator tests are not run there |
| `app` | `windows-latest` | Every app test, then a publish with that firmware in it, zipped as `Faderunner.zip` |

- The version is `1.1.` and the workflow's run number. It is the app's own: the
  firmware keeps its number in `fr_version.h`.
- The notes are the titles of the pull requests merged since the last release.
- A pull request that changes the workflow runs all of it except the release.
- A build made on the PC has no version (0.0.0). It says so on the App page and
  never looks for updates.

The runners are GitHub's own, which cost nothing for a public repository.

## The first install, and the token

The copy that is installed has to be a release. Close the app from its tray
menu, download `Faderunner.zip` from the newest release, and unpack it into
`%LOCALAPPDATA%\Programs\Faderunner`, over what is there.

The app looks for nothing without a GitHub token, although the releases are
public. Removing that is the next change ([design.md](design.md#open-items)).
Until then, on GitHub: Settings, Developer settings, Fine-grained tokens, Generate new token.

- Repository access: only `ekrauser/faderunner`.
- Permissions: Contents, read-only. Nothing else.

Paste it under "This app" on the App page and press "Keep it". It is encrypted
by Windows for the signed-in user, in
`%LOCALAPPDATA%\Faderunner\github-token.bin`, and is never logged. When it runs
out, the page says GitHub did not take it: press "Forget the token" and paste a
new one.

## What the app does

- It looks at the start and every 3 hours. Without the internet it says so on
  the App page and in the log, works as usual, and looks again later.
- A new version gives a Windows notification, at most once a day, and an entry
  at the top of the tray menu. A click on either opens the App page, which
  shows what changed and has "Update now". Leaving it alone is "later".
- "Update now" downloads the zip, checks it against the SHA-256 GitHub gives
  for it, and refuses one that differs or a release without one. The checksum
  comes from GitHub too: it finds a damaged download, not a release made by
  someone with the owner's GitHub account.
- An update does not start while the board takes firmware. The board's own
  firmware is never loaded by an app update: a newer one is offered afterwards
  as "Update the board" ([loader.md](loader.md#the-pcs-side)).

## How the files are swapped

A running program's files cannot be replaced from inside it.

1. The app unpacks the new version to `%LOCALAPPDATA%\Faderunner\updates\new`
   and copies itself to `updates\previous`.
2. It starts that copy with `--finish-update FOLDER` and closes. The argument is
   the app's own and is not for use by hand.
3. The copy waits up to 60 s for the app to end, puts the new files in place and
   starts the new version. Files in the folder that belong to neither version
   are left alone. The settings are in another folder.
4. The new version writes `updates\came-up.txt` 3 s after its window's thread is
   running. If that does not come within 30 s, or the program ends, the copy
   ends it, puts the old files back and starts the old version.
5. A version that failed is named on the App page and gives no notification
   again. The next one does.

If the PC loses power during step 3, the folder can hold a mixture. A whole copy
of the old version is in `updates\previous`: copy it over the installed folder.

The code is `AppUpdater.cs`, `FinishUpdate.cs` and `GitHubReleases.cs` in
`Faderunner.App`, and `Updates/` in `Faderunner.Core`.

## What has been tried

2026-12-25, on the workstation with the board connected, between two published
copies in a temporary folder: a good version was swapped in and came up, and a
version with a broken `Faderunner.Core.dll` was taken out again and the old one
came back. The helper was started by hand in both, with the download already in
place. Not tried: a real release fetched from GitHub with a real token.
