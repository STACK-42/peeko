# Peeko for Windows (v1)

An early port. It sits beside the macOS app and shares its data contract: the same
`tasks.json` / `days/*.json` shapes, `schemaVersion` rules and verifier semantics. Nothing here
touches `Sources/` or the macOS build.

The current release is **v1** (`dist/Peeko-Windows-v1.zip`, GitHub release tag `windows-v1`; the footer says "v1.0.0 · build 13"; the code on `main` is build 16).
Give the next one a new number and a new zip name, so an old exe is never mistaken for it. To release, push a `windows-vN` tag: `.github/workflows/release-windows.yml` runs the checks, builds the zip on GitHub's Windows runners, and publishes it as a prerelease.

| Path | What |
|---|---|
| `src/Peeko.Core` | Portable logic: models, tracker, verifiers, store, scheduler. No UI, no Win32. |
| `src/Peeko.Windows` | Tray app (WinForms `NotifyIcon`) and the Win32 providers (foreground window, idle time). |
| `checks/Peeko.Checks` | Console checks, the equivalent of `make check`. Runs on any OS. |
| `Resources/catalog.windows.json` | Windows presets. Same shape as the Mac catalog, with `processNames` instead of `bundleIDs`. |
| `Resources/Peeko.ico` | The exe icon, cut from the Mac `AppIcon.icns`. Rebuild with `python3 windows/scripts/make-ico.py` (needs Pillow). |

## Try it

```
dotnet run --project checks/Peeko.Checks        # any OS
dotnet run --project src/Peeko.Windows          # Windows only
```

Data lives in `%APPDATA%\Peeko`. Launching `Peeko.exe` again brings the window forward; closing the
window hides it to the tray. Use **Quit** in the footer or the tray menu to exit.

If something goes wrong, Peeko shows a message and writes the details to `%APPDATA%\Peeko\error.log`.
A problem in a click keeps Peeko running; only a fatal one closes it.

A self-contained exe: `dotnet publish src/Peeko.Windows -c Release -r win-x64 --self-contained true
-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
-o dist/<name>` (about 72 MB).

## What's here

Shaped like the macOS app, and drawn by hand to match it:

- **Tray popover:** left-click the tray face. Header with the face, done / total and streak;
  Today, Explore, History and Settings tabs; footer with *Open window* and *Quit*. Fixed size, opens
  next to the taskbar, hides when you click elsewhere (or press Esc).
- **Main window:** resizable, with a sidebar (Ctrl+1–4) and a wide column. Explore is a card grid
  with search (Ctrl+F) and category chips; History shows 20 weeks. Closing it keeps Peeko in the tray.
- **Right-click the tray face** for a quick menu.

- **Explore:** 24 presets grouped by how Peeko checks them, each group with its own color. Switching one on asks for what it needs (a
  folder, a username, a feed link); a username or handle that can't be right is turned away at
  once instead of waiting forever. At the bottom you can add your own: a manual task, or an
  app-time task like the Mac's (pick a running app or choose a program, *at least* / *at most*,
  minutes). They're saved in the same shape as the Mac's custom tasks, with `processNames` where
  the Mac has `bundleIDs`.
- **Tasks from a Mac:** a preset switched on in the Mac app picks up this catalog's `processNames`
  on load (its `bundleIDs` stay), so it ticks here too. A custom Mac app-time task names its app
  by bundle ID only, so it shows "Mac only" instead of counting every app.
- **Settings:** GitHub username and an optional token, balloons, evening reminder (time), break
  reminders (interval), launch at login, open the data folder, export everything as JSON, and
  *Check now* for updates.
- **Launch at login is on by default**, like the Mac: the first launch adds the `HKCU\…\Run` key
  once and records that in `HKCU\Software\Peeko`, so switching it off sticks. A launch from a
  temporary folder (an exe opened straight from the zip) skips it and the next launch tries again.
  The toggle is on only when the Run value starts *this* exe; if it points at a copy that moved or was
  deleted (say, a newer build unzipped into another folder), the released exe points it at itself on start.
- **GitHub token:** optional, so private pushes count. It lives in Windows Credential Manager
  (target `Peeko/github-token`), never in `settings.json`; with one, Peeko asks `/users/{name}/events`
  with `Authorization: Bearer` instead of `/events/public`, and a 401 shows "GitHub didn't accept your token".
- **Updates install themselves**, like Sparkle on the Mac. A minute after launch and then once a
  day, Peeko asks GitHub's releases API for the newest `windows-vN` tag and shows one balloon per new
  release; Settings → *Check now* asks right away. Saying yes downloads `Peeko-Windows-vN.zip`,
  checks its Ed25519 signature (`.zip.sig`) against **the Mac's Sparkle key** (`SUPublicEDKey`,
  copied into `UpdateSignature.PublicKey`; a check fails if they drift apart), stages the files in
  `.peeko-update` beside the exe, renames the running exe to `Peeko.exe.old`, moves the new files in
  (the catalog too) and restarts with `--after-update <pid>`. Nothing is written until the signature
  checks out, and if the exe can't be moved in the old one is put back. A dev build, a protected
  folder or an unsigned release (v1) falls back to opening the release page. The current release
  number is the major of `<Version>` in the csproj.
- **First launch:** the Mac's three-step welcome (who Peeko is, balloons, GitHub username) in both
  the popover and the window. Windows asks no permission for balloons, so "Not now" switches them
  off in Settings instead. It sets the shared `hasCompletedOnboarding`; existing users skip it.

## Scope

Runs `manual`, `appTime`, `appLimit` (with window-title filters), `activity` (quiet / start / gap
windows), `remoteCheck` (GitHub, feeds, Duolingo, LeetCode, Codeforces), `folderActivity`,
`gitCommits` and `folderTidy`.

`backup` (Time Machine) and `reminders` (EventKit) are macOS-only: they stay in `tasks.json`
untouched and show "Mac only".

Not done yet: an installer and Authenticode signing (so Windows stops warning about an unknown publisher).

CI: `.github/workflows/ci-windows.yml` runs the checks and a warnings-as-errors build on every push to
`main` and every pull request that touches `windows/`.

## Layout of the core

| File | What |
|---|---|
| `Scheduler.cs` | The 10-second tick: roll the day, credit time, log activity, evaluate, save. |
| `ActivityTracker.cs` | `appTime` / `appLimit` credit, idle cutoff, title filter, time window. |
| `Verifiers.cs` | Pure verifiers (manual, appTime, appLimit, activity) and the async ones. |
| `ActivityWindow.cs` | The activity log and the quiet / start / gap rules. |
| `OnlineChecks.cs`, `Http.cs` | `CachedFetcher`, `GitHubEventsClient`, parsers, the `IHttp` seam. |
| `LocalChecks.cs` | `FolderScanner` (word counts), `FolderTidy`, `GitScanner`. |
| `Reminders.cs` | `BreakTracker`, evening nudge, `ReminderEngine`. |
| `Updates.cs` | `UpdateChecker` (newest `windows-vN` release), `UpdateSignature` (Ed25519, the Mac's key), `UpdatePackage` (fetch, check, install) and the launch-at-login-once rule. |

## Rules

- The JSON files are the contract with the macOS app (same shapes, `schemaVersion`, additive only).
- Don't change anything outside `windows/` for Windows work.
- The UI can't be run from macOS or Linux; `dotnet build` and the checks prove it compiles, not that it renders.
