# Kino Enhanced — Windows

Native Windows client for [Kino Enhanced](https://github.com/Sriharan-S/kino-enhanced), a cross-platform synced media player.

- **Stack:** C# / .NET 10 + WinUI 3 (Windows App SDK, unpackaged, self-contained), playback via **libmpv**
- **Spec:** [Wiki → docs](https://github.com/Sriharan-S/kino-enhanced/wiki/docs) · [Protocol](https://github.com/Sriharan-S/kino-enhanced/tree/main/protocol)
- **Roadmap / progress:** [`ROADMAP.md`](ROADMAP.md) (the Windows checklist, with what's done, what's partial and
  what to fix first), which follows the [master roadmap](https://github.com/Sriharan-S/kino-enhanced/blob/main/ROADMAP.md)

## Prerequisites

- Windows 10 2004 (build 19041) or later, x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download). No admin rights needed if you use the per-user install:
  ```powershell
  Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile dotnet-install.ps1
  .\dotnet-install.ps1 -Channel 10.0 -InstallDir "$env:LOCALAPPDATA\Microsoft\dotnet"
  ```
  If a system-wide .NET *runtime* without an SDK is installed in `C:\Program Files\dotnet`, it is found first on `PATH`.
  In that case, call the per-user SDK explicitly: `& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" ...`
- Optional, for a local theatre: Node.js 20+ and a checkout of [`kino-enhanced`](https://github.com/Sriharan-S/kino-enhanced) (`theatre/`)

## Theatres

At startup the app loads the theatre list from the
[directory](https://kino.sriharan.me/servers.json). If that fails, it uses the last good copy
(`%LOCALAPPDATA%\Kino\servers.json`), and after that the list built into the app (`TheatreDirectory.Bundled`).

The app opens on the **home page** (the lobby): the logo and **your name** at the top (click it to change it; it's what
others see), cards to **create a screen**, **join with a code** and **watch alone** (open a file), the screens, and
**About** (version, **Check for updates**, licence, source links, credits). There are no player controls on it.

- **Screens:** every listed screen from every theatre in one list, with its host, theatre, ping and viewers, and each
  theatre's state above it (a dot, its ping, or why it can't be used). You can search, filter by public/private or theatre, and sort by viewers, ping or name. The list refreshes every 15 s and when you click Refresh. A theatre that is down shows as *unavailable* and doesn't hold up the others.
- **Join:** click a screen, or enter a code. Codes are looked up on every theatre in parallel, so you never have to say which theatre a screen is on. Private screens ask for their password in place.
- **Create a screen:** a name is required. The theatre defaults to **Fastest** (the reachable, compatible theatre with the lowest ping). Private screens need a password and can be hidden from the lobby. Max viewers is 2–25.
- **Playing alone**, **Lobby** on the top bar goes back to the home page and **Back to video** returns. **In a screen**
  the only way back is **Leave**; an invite to another screen opened meanwhile asks before leaving.
- `--theatre http://127.0.0.1:8787` uses only a local `wrangler dev` theatre instead of the directory.

## Roles, co-hosts and moderation

Once in a screen, the **viewer count** on the top bar opens a panel beside the video. It lists everyone, with Host / Acting host / Co-host #n, their roles,
device and ping. Click a viewer for what you're allowed to do:

- **Host only:** make or remove co-hosts and set their priority, make someone else the host, close the screen.
- **With permission, on viewers ranked below you:** assign roles, set per-viewer overrides (**Permissions…**), mute chat, kick, ban.

**Roles…** (for viewers with `roles.manage`) lets you create, edit and delete roles below your own rank. You can't grant permissions
you don't have. When the host drops out, the top co-host who is present takes over as **acting host**; the host takes back control on
return. The theatre enforces all of this. The app just hides or disables what would be refused.

## Playlist

The **Playlist** tab in the side panel holds the screen's items: local files and links.

- **Add** (top of the tab) → **Files… / A folder…** (with `playlist.add`): Kino reads each file's duration and sends only its **name and duration**.
  Paths and contents never leave your PC. Folders are added A–Z in natural order (`EP 2` before `EP 10`).
- **Add → A link…** (with `playlist.add_external`): a direct video URL, a **Google Drive** share link (Kino turns it into
  Drive's direct download link and says so plainly if the file isn't public or Drive won't serve it), or a **YouTube**
  link. Everyone streams it straight from the source. A link's menu has **Use my own link…**: you play another link (a
  mirror, your own copy) for the same item, still in step with everyone; **Use the shared link** goes back.
- **YouTube (0.7.0)** plays in Kino's own player, like a link: Kino's controls, picture settings, boost and the gentle
  speed correction, no ads. Kino ships [yt-dlp](https://github.com/yt-dlp/yt-dlp) with the
  [QuickJS-ng](https://github.com/quickjs-ng/quickjs) JavaScript engine (yt-dlp needs one for YouTube) in its `yt-dlp`
  folder, keeps a copy of yt-dlp in its data folder and updates it at most once a day (checked against the release's
  SHA2-256SUMS and test-run first; a failed update keeps the copy it has). The video's captions are in **Subtitles**
  (the uploader's, then YouTube's automatic ones in the video's language), its dubbed languages in **Audio**, and
  **Picture** has **Quality** (screen default, Auto, or any height the video has; kept on this PC). The screen's
  **YouTube quality** (Screen settings, default 1080p) is the highest height for everyone who hasn't chosen otherwise.
  When Kino can't open a video directly (yt-dlp fails, a sign-in, age or region wall, members-only, DRM, a live stream,
  no picture within 20 s, or the stream fails twice), that video plays in the official YouTube player (in a WebView2
  over the video area) for the rest of the session, with a notice saying why; there, up to 0.5 s apart is fine, beyond
  1.5 s Kino seeks, and ads count as buffering. A YouTube item moves on only when everyone has finished it, unless the
  host skips.
- **Tracks for everyone (0.7.0):** with the permission *Choose tracks for everyone* (the host and co-hosts), the Audio
  and Subtitles panels have **For everyone**: a default track everyone switches to at once, and optionally which tracks
  viewers may pick. Each viewer's copy is matched by language, title, codec and channels, so another release of the same
  film works too; if a copy doesn't have the track, Kino says so and keeps its own choice.
- **Your copies:** Kino matches each local item to a file you've opened or offered, by **duration first, then name**.
  **Match my files…** offers a whole folder, and an item's menu has **Choose my file…** to pick one by hand.
  Each row shows the kind (file, link, YouTube), the length and *Your copy*, *Your copy: other name*, *Length differs* or
  *Pick your copy*. A mismatch only warns; it never blocks. Pointing at a row shows Play, Move up, Move down and Remove.
- When an item ends, the theatre moves everyone to the next one (or stops, if *When an item ends* is set to *Stop* in
  Screen settings). If your copy is shorter, you wait at its end. Previous and next skip with `playback.skip`.

## Player

- **Layout:** the top bar shows what's playing (also the window's title: "<item> – Kino") and, in a screen, the room
  pill `Movie night · Aurora · 42 ms`, with **Screen settings** on the right if you may change any. Below the video:
  elapsed time (click it for the time remaining), the seek bar (with chapter marks) and the total time; then play/pause,
  10 s back, 10 s forward, previous, next, volume and (for a video with chapters) Chapters on the left, and the panels,
  audio, subtitles, picture and fullscreen on the right.
- **Open with Kino** (0.7.1): Kino is a video and audio player to Windows: right-click a video or audio file → **Open
  with** → Kino, or pick Kino in Settings → Default apps (Kino never makes itself the default; Windows asks you). A file
  opened with Kino plays alone at once, where you left it, with a subtitle file of the same name offered; with Kino
  already open it goes to that window. In a screen it opens there for everyone if you may add to the playlist;
  otherwise a notice offers **Play alone instead**. Several files opened together: alone the first plays; in a screen
  the first opens and the rest are added. The installer registers this (and the uninstaller removes it); the portable
  copy has **Register as a video player** and **Remove registration** in About on the home page.
- **Make it a screen** (0.7.1): while something plays alone (a file, a link or a YouTube video), the top bar's **Make it
  a screen** creates a screen that starts with it where it is now, playing or paused, without reloading it; invite
  people from Screen settings. Creating a screen from the home page while something plays alone does the same.
- **Picture** (bottom bar): zoom 50–400% with pan, aspect override, fit (fit, fit width, fit height, stretch, fill), the
  video's format (HDR10, HLG, Dolby Vision or SDR) with an **HDR** switch when an HDR video is on a display with
  Windows' HDR on (off: tone-mapped to SDR), and whether the sync details show over the video. These settings stay on
  your PC: global defaults, or **Remember for this file only**.
- **Audio** (the sound-wave button): the file's audio tracks, a **personal sync offset** (±2000 ms, e.g. +200 for
  Bluetooth headphones) and what volume boost means.
- **Volume:** 0–100% is normal; the slider marks 100–200% as boost, which asks first each time Kino starts. The mouse
  wheel over the video and ↑/↓ change it in 5% steps, and the volume shows at the top left for a moment. The speaker
  button mutes.
- **Chapters:** a list of the chapters with a small picture of each, its time and its name; a click jumps there.
- **Fullscreen:** the fullscreen button, F, F11 or a double-click on the video; Esc exits. The controls lie over the
  video and fade after 3 seconds while playing; move the pointer to the top or bottom edge, or press any key, to bring
  them back (moving over the picture only shows the pointer, which hides again when it rests). In a window they always
  show.
- **Mouse:** a click on the video doesn't play or pause (the play button, Space, K and the media keys do); a double click
  toggles fullscreen, and in fullscreen a click brings the hidden controls back.
- **Side panel** (Viewers, Playlist, Chat, from the bottom bar): it slides open and closed and the video resizes with it.
  Transitions are short and follow Windows' "Animation effects" setting.
- **Shortcuts:** Space/K play-pause · ←/→ 5 s · J/L 10 s · ↑/↓ volume · M mute · F fullscreen · Esc leave fullscreen ·
  N/P next/previous · Home restart. They work whatever has focus, except while you type. In a screen, seeking and
  play/pause still need the matching permission.
- **Resume:** each file's position is saved locally every few seconds. Opening it again outside a screen resumes it.
- If a file can't be played, Kino says why, and names the codec if a decoder is missing.
- **Log file:** each run keeps a log in `%LOCALAPPDATA%\Kino\Logs` (portable: `Data\Logs`), the last ten runs, never shown
  in Kino; a crash or a frozen window also leaves a small `.dmp` file there. Send the newest files when reporting a
  problem. (Crashes are also written to `%LOCALAPPDATA%\Kino\crash.log`.) The log has the controls used (never what you
  type; a list row as "Playlist row 3: <its name>", a chat message only by its place, a track as "audio track 2 (eng)"),
  the menus, flyouts and side panel opening and closing, and chat messages and reactions arriving as a kind and a
  count, never what they say. Those lines and every warning are on disk at once (the rest within a second), so the last
  moments before a crash are in the file.
- **Crash dumps for a crash Kino can't catch:** some of WinUI's own errors (a "fail-fast", code `0xc000027b` in
  `Microsoft.UI.Xaml.dll`) end Kino at once, before any of its handlers runs, so neither the log's crash line nor Kino's
  own `.dmp` is written. Windows can keep a dump of those itself. In a Command Prompt run as administrator:

  ```
  reg add "HKLM\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\Kino.exe" /v DumpType /t REG_DWORD /d 2 /f
  reg add "HKLM\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\Kino.exe" /v DumpCount /t REG_DWORD /d 3 /f
  ```

  The next crashes of Kino.exe leave a full dump (the last three are kept, each can be hundreds of MB) in
  `%LOCALAPPDATA%\CrashDumps` (Windows' default folder when no `DumpFolder` is set). Send the newest `Kino.exe.*.dmp`
  with the log of that run. To stop: `reg delete "HKLM\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\Kino.exe" /f`.

## Subtitles

**Subtitles** (bottom bar) lets you choose, for each video: **off**, a track **in the file**, any file someone
**shared** with the screen, or **your own** file (`.srt`, `.vtt`, `.ass`, `.ssa`). A same-named subtitle file next to the
video is picked up automatically.

- **Also share with viewers** (with `subtitles.share`) uploads the file, compressed (1 MB at most). Everyone can then
  pick it, and chat announces it. It belongs to that playlist item only.
- **Timing offset** (per file) and the **look** (font, size, colour, outline, background box, position) stay on your PC.

## Chat

The **Chat** tab has text chat (500 characters), GIFs and reactions. Reactions float briefly over the video. The quick
reactions are the eight you use most; on theatres with `react.emoji`, **More…** opens a picker with every emoji
(search and categories; Windows' Win + . panel works too). In fullscreen a chat pop-up makes the edge of the video glow
in the sender's colour. System lines
show joins, leaves, role and host changes, and what's now playing. People who join later see the last 100 messages.

- **GIFs** are searched on GIPHY straight from your PC; only the chosen GIF's link is sent to the screen. Kino has its own
  GIPHY key, built into releases from the repository secret `GIPHY_API_KEY` (set `KINO_GIPHY_API_KEY` when building to
  include one); a build without it has no GIF button. Pasting a GIF link into the message box works either way.
- Sending needs `chat.send`, `chat.gif` or `chat.react` (everyone has them by default). Muted viewers can't send anything.

## Sync status, buffering and ready checks

- The viewers panel shows everyone as a card: the name with a *host* or *co-host* badge, the **ping**, and the device;
  the **sync status** (in sync, catching up, buffering, file differs, waiting, no file) and roles are in the card's
  tooltip. Each app reports its own status, only
  when it changes.
- **When someone is buffering** (Invite & settings): *Keep playing* (default), or *Wait for everyone*. With *Wait*, anyone
  buffering for more than 2 s pauses the screen ("Waiting for Alex…"). It resumes for everyone when they're ready. Anyone who
  can play/pause can **Resume anyway**.
- **Ready check** (viewers panel, `screen.ready_check`): everyone gets a ✅ Ready / ❌ Not yet prompt over the video, with a live
  tally. It closes after 30 s, and the result goes to chat.

## Invites, settings and reconnecting

- **Screen settings** (top bar, if you may change any) or **Invite & settings…** (viewers panel, for everyone) opens a dialog over the video with the screen code and its invite link, for example
  `https://kino.sriharan.me/join#aurora/7K3QXM`. The web page opens the app through `kino://join/aurora/7K3QXM`.
  With `screen.invite` you can make a **new code**; the old code and links stop working. With `screen.settings` you can change
  the name, visibility, password, hide-from-lobby, max viewers and whether devices are shown.
- The app registers the `kino://` link scheme for the current user on startup (`HKCU\Software\Classes\kino`, no admin rights
  needed). Kino runs **one window per profile**. Opening a link while it's running hands the link to that window.
- If the connection drops, playback carries on from the last sync point and the app reconnects by itself for up to 60 s.
  Others see you as *reconnecting…* and your seat is kept. **Leave** (top bar) frees the seat at once.

Opt-in live test against a real theatre: `$env:KINO_LIVE_THEATRE="https://kino-aurora.srie.workers.dev"; dotnet test tests\Kino.Core.Tests`.

Visual Studio is optional. Everything builds with the `dotnet` CLI.

## Build, test, run

```powershell
.\tools\Fetch-LibMpv.ps1                      # pinned libmpv (SHA-256 verified) into libs/mpv/x64 (git-ignored); -Arch x86|arm64, -All
dotnet build Kino.slnx -p:Platform=x64        # or x86, ARM64
dotnet test tests\Kino.Core.Tests             # sync engine, clock sync, protocol contract tests

$kino = ".\src\Kino.App\bin\x64\Debug\net10.0-windows10.0.19041.0\win-x64\Kino.exe"
& $kino                                        # then use Open…, Create screen or Join
```

## Releases

**Users:** download from [Releases → Latest](https://github.com/Sriharan-S/kino-enhanced-windows/releases/latest).
These links always point at the newest version:

| | Installer | Portable |
|---|---|---|
| x64 (most PCs) | [Kino-Setup-x64.exe](https://github.com/Sriharan-S/kino-enhanced-windows/releases/latest/download/Kino-Setup-x64.exe) | [Kino-Portable-x64.zip](https://github.com/Sriharan-S/kino-enhanced-windows/releases/latest/download/Kino-Portable-x64.zip) |
| ARM64 | [Kino-Setup-arm64.exe](https://github.com/Sriharan-S/kino-enhanced-windows/releases/latest/download/Kino-Setup-arm64.exe) | [Kino-Portable-arm64.zip](https://github.com/Sriharan-S/kino-enhanced-windows/releases/latest/download/Kino-Portable-arm64.zip) |
| x86 (32-bit) | [Kino-Setup-x86.exe](https://github.com/Sriharan-S/kino-enhanced-windows/releases/latest/download/Kino-Setup-x86.exe) | [Kino-Portable-x86.zip](https://github.com/Sriharan-S/kino-enhanced-windows/releases/latest/download/Kino-Portable-x86.zip) |

- **Installer** ([Inno Setup](https://jrsoftware.org/isinfo.php), `installer/Kino.iss`): per user, no admin (admins may
  choose all users). Start menu entry, uninstall in Settings → Apps, `kino://` links, and Kino in Open with and
  Default apps for video and audio files (never the default by itself). Newer versions upgrade in place.
  Uninstalling keeps your data unless you ask it to remove it.
- **Portable:** a `Kino\` folder with a `portable` marker, so all data goes to `Kino\Data` (identity included). Good
  for USB sticks. It is in Open with only if you choose **Register as a video player** in About (Undo and
  **Remove registration** take it back; after moving the folder, register again to update the path).
- **Updates:** Kino checks GitHub for a newer release at start and every 6 hours, and offers it in a pop-up in the
  lobby. "Update now" downloads the file for your edition and architecture, checks its SHA-256 against the release's
  `SHA256SUMS.txt`, then runs the installer silently (or, portable, swaps the files and keeps `Data`) and restarts
  Kino. **Check for updates** is in About on the home page. Turn automatic checks off with
  `"checkForUpdates": false` in `settings.json`.

**Maintainers:**

```powershell
.\tools\Build-Release.ps1        # all six files + SHA256SUMS.txt into dist\ (or -Arch x64 -SkipInstaller)
```

Publishing a release:
1. Set `<Version>` in `Directory.Build.props` ([SemVer](https://semver.org)), and add a `## <version>` section to
   `CHANGELOG.md`. That section becomes the release notes.
2. Commit, then tag and push: `git tag v0.2.0; git push origin v0.2.0`.
3. The **Release** workflow checks that the tag matches the version, runs the tests, builds x64/x86/ARM64 installers and
   portable zips in parallel, and publishes them with checksums. Plain versions are marked **Latest**; `-beta.N`
   versions are pre-releases.

Inno Setup comes from the `Tools.InnoSetup` NuGet package (pinned, signature checked) via `tools/Get-InnoSetup.ps1`.
No install is needed.

**Code signing:** the release workflow signs Kino's files and installers through SignPath as soon as the repository
variable `SIGNPATH_ORGANIZATION_ID` and secret `SIGNPATH_API_TOKEN` exist. Until then, releases are unsigned and
SmartScreen asks first-time users to confirm. The artifact configurations to paste into SignPath are in
`.signpath/artifact-configurations/` (see [Code signing policy](#code-signing-policy)).

## Try sync with two windows on one PC

```powershell
# 1. A seekable test video (no ffmpeg needed; uses libmpv's encoder)
dotnet run --project tools\Kino.TestMedia -p:Platform=x64 -- testdata\sync-test.mkv 300

# 2. Host and viewer (separate profiles = separate device identities); uses the live theatres
& $kino testdata\sync-test.mkv --profile host --create "Sync test" --autoplay --codefile code.txt --synclog host.csv
& $kino testdata\sync-test.mkv --profile viewer --join (Get-Content code.txt) --synclog viewer.csv --perturb 1.5

# 3. Compare the two logs (same PC = same clock)
node tools\analyze-sync.mjs host.csv viewer.csv
```

To test against a local theatre, run `npm install; npm run dev` in `kino-enhanced/theatre` and add
`--theatre http://127.0.0.1:8787` to both commands.

Between two PCs, just open the same file on both, click **Create screen** on one, and enter its code on the other.

`--perturb 1.5` knocks the viewer 1.5 s off after it has been in sync for 20 s, so you can watch the smooth correction.
The other options are listed in `src/Kino.App/LaunchOptions.cs`.

## Layout

```
Kino.slnx
src/Kino.Core/            Platform-neutral core (net10.0): protocol, theatre API, WebSocket session,
                          clock sync, rate controller, sync engine, device identity
src/Kino.Player/          libmpv bindings + MpvPlayer (implements IPlayback) + native VideoHost window
src/Kino.App/             WinUI 3 app
tests/Kino.Core.Tests/    xUnit tests, including a simulated player for the sync engine
tools/Fetch-LibMpv.ps1    Downloads the pinned libmpv build per architecture
tools/Build-Release.ps1   Installers + portable zips for x64/x86/ARM64
installer/Kino.iss        Inno Setup script
tools/Kino.TestMedia/     Generates seekable test videos
tools/analyze-sync.mjs    Compares host/viewer sync logs
tools/make-icons.mjs      Regenerates the player icons (Fluent System Icons) as XAML path markup
```

## How video embedding works

1. A native child window (`VideoHost`, its own window class) is placed exactly over a XAML placeholder and kept aligned on resize and DPI changes. It owns the mouse over the video: the arrow cursor (hidden in fullscreen when the controls fade), clicks and double-clicks.
2. libmpv renders into it through the `wid` option (`vo=gpu-next`, hardware decoding `auto-safe`).
3. XAML can't draw on top of a native child window (the "airspace" limitation). Overlays therefore use **windowed popups** (`Popup.ShouldConstrainToRootBounds = false`), and in fullscreen the top and bottom bars move into two of them. These are separate windows owned by the main window, so they always stay above the video.

## Sync results (two windows on one PC)

| Scenario | Local theatre | Aurora (Cloudflare, ~65 ms RTT) |
|---|---|---|
| Late join during playback | Joined 0.40 s off; eased into sync in ~18 s | Joined 0.29 s off; eased in smoothly |
| Viewer knocked 1.5 s ahead | Slowed smoothly to 0.95×, back in sync in ~45 s, no jump or overshoot | Same: 0.95× max, in sync in ~40 s |
| Host seeks (+208 s, −128 s, +67 s, −59 s 1.5 s apart) | n/a | Both start together on schedule; viewer in sync ~1.7 s after each seek; no speed bending |
| Steady state | Viewer within ~0.04–0.07 s of the host | Viewer within ±0.03 s of the host |

Repeat the seek test with `--seeks 20=226.8,28=99.1,33.5=165.6,35=106.2` on the host
(seconds after autoplay = target position).

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
[SignPath Foundation](https://signpath.org).

- **Committers and reviewers:** [Sriharan-S](https://github.com/Sriharan-S)
- **Approvers:** [Sriharan-S](https://github.com/Sriharan-S)
- Only Kino's own files are signed (`Kino.exe`, `Kino*.dll` and the installers). Releases are built from this repository
  by GitHub Actions (`.github/workflows/release.yml`) and signed only after each signing request is approved.
- Third-party components are included as published by their authors: Microsoft's .NET and Windows App SDK files (signed
  by Microsoft), libmpv (unsigned), and yt-dlp and QuickJS-ng (`yt-dlp\yt-dlp.exe`, `yt-dlp\qjs.exe`; unsigned,
  their official release files, fetched and SHA-256 checked by `tools/Fetch-YtDlp.ps1`).

## Privacy

Kino has no accounts, analytics or telemetry. It connects to other systems only for these purposes:

| What | Where | When |
|---|---|---|
| Theatre list | `kino.sriharan.me` (then `kino-directory.srie.workers.dev`) | At startup |
| Lobby, screens, sync and chat | The theatre you use (e.g. `kino-aurora…`, `kino-nova…`) | While you browse the lobby or are in a screen. Your display name, chat messages and the **names and lengths** of files you add are shared with that screen. File paths and contents never leave your PC. |
| Update check and download | `api.github.com`, `github.com` release files | At start, every 6 hours and when you click "Check for updates"; files only when you choose "Update now". Turn automatic checks off with `"checkForUpdates": false` in `settings.json`. |
| GIF search | `api.giphy.com` | Only when you search for GIFs, with your own API key |
| YouTube items and links you add | YouTube (yt-dlp asks YouTube for the video's streams and captions, which then come from YouTube's servers; in YouTube's own player, through the player page on `kino.sriharan.me/yt`), or the site of the link | Only when such an item plays |
| yt-dlp update check | `github.com` (yt-dlp's releases) | At most once a day, a minute after Kino starts |

Theatres see your IP address, as any website does. To recognise you when you reconnect, they store a hash of a random
per-screen token, never the token itself. Screens and their data are deleted when they close.

## Licence

Kino is free software: you can redistribute it and/or modify it under the terms of the
[GNU General Public License](LICENSE), version 3 or (at your option) any later version. It comes with no warranty.
Bundled third-party components keep their own licences: libmpv (GPL v2 or later), Microsoft's .NET and Windows
App SDK (MIT), yt-dlp (the Unlicense) and QuickJS-ng (MIT) with their notices in `yt-dlp\THIRD-PARTY-NOTICES.txt`
(from `third-party/`), and the [Fluent System Icons](https://github.com/microsoft/fluentui-system-icons) used on the player
bars (MIT; generated into `src/Kino.App/Icons.g.cs` by `tools/make-icons.mjs`).
