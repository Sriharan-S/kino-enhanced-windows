# Changelog

All notable changes to Kino for Windows. Versions follow [Semantic Versioning](https://semver.org): releases are
tagged `v<version>`, and each `## <version>` section here becomes that release's notes.

## 0.7.2 — 2026-12-16

- **Fixed: tracks for everyone couldn't be set.** In the Audio and Subtitles panels, **Default for everyone** and
  **Viewers may choose** were drop-down lists, and their lists opened behind the video, so nothing could be picked and
  neither the default track nor the allowed tracks reached anyone. They are plain choices now (like the track lists
  above them): pick the default, pick **Any track** or **Only these** and tick the allowed tracks, then **Apply to
  everyone**. Checked by building and by code review, not by hand.

## 0.7.1 — 2026-12-14

- **Open with Kino:** Kino is now a video and audio player to Windows. Right-click a video or audio file (MKV, MP4,
  MOV, AVI, WebM, MP3, FLAC and more) → **Open with** → Kino, or choose Kino in Settings → Default apps. Kino never
  makes itself the default: Windows asks you. The installer sets this up and the uninstaller removes it; the portable
  copy has **Register as a video player** (and **Remove registration**, with Undo) in About on the home page.
- **A file opened with Kino plays at once,** alone, where you left it, with a subtitle file of the same name offered
  and your usual picture and sound settings; the window takes the file's name. With Kino already open, the file goes
  to that window: from the home page it goes straight to the player. In a screen it opens for everyone if you may add
  to the playlist; otherwise a notice says why and offers **Play alone instead**. Several files opened together play
  the first (in a screen, the first opens and the others are added to the playlist), and they no longer open several
  windows. A link opened in a screen now opens at once, as a file does.
- **Make it a screen:** while something plays alone, **Make it a screen** in the top bar creates a screen that starts
  with it, right where it is, playing or paused, without reloading it (your subtitles and settings stay). It uses the
  fastest theatre unless you pick another, and remembers the name and visibility of the last screen you created.
  Creating a screen from the home page while something plays alone does the same. If the screen can't be made, it
  keeps playing alone and says why.
- **YouTube alone:** a YouTube link opened outside a screen now plays in Kino's own player; if Kino can't open it
  directly, the notice offers **Make it a screen**, where YouTube's own player plays it.

## 0.7.0 — 2026-12-14

- **YouTube in Kino's own player:** YouTube videos now play like links: Kino's controls, picture settings, volume boost
  and the same gentle speed correction that keeps everyone in step, and no ads. Kino brings yt-dlp (with the small
  QuickJS-ng JavaScript engine it needs for YouTube) and keeps it up to date by itself, checking at most once a day and
  only installing an update that matches its published checksum.
- **YouTube quality:** the screen settings have **YouTube quality** (1080p unless the host picks another, or Auto), and
  everyone can choose their own in **Picture** → Quality: "Screen default", "Auto", or any height the video has
  (it says what plays, e.g. "Quality: 720p (your choice)"). Kino remembers your choice for every video until you pick
  Screen default again. Changing it reloads the video at the same place without disturbing anyone.
- **YouTube captions and languages:** the video's captions are in **Subtitles** (the uploader's first, then YouTube's
  automatic ones in the video's language, marked "auto-generated"), with your usual subtitle look and timing; videos
  with dubbed audio list their languages in **Audio**.
- **When a video can't be opened directly** (age or sign-in walls, members-only, region locks, live streams, or no
  picture within 20 seconds), it plays in YouTube's own player as before, with a notice saying why, for the rest of the
  session. The "YouTube's own controls" switch in Audio only appears there.
- **Tracks for everyone:** the host and co-hosts (and anyone given the new permission *Choose tracks for everyone*) can
  set, per video, an audio track and subtitles that everyone switches to at once, and limit which tracks viewers may pick.
  It works for files, links and YouTube; each viewer's copy is matched by language, title and the rest, so another
  release of the same film works too. Viewers see who chose what; a copy without that track says so and keeps its own.
  Setting it again puts everyone back on it.
- **Roles:** the role and override editors show *Choose tracks for everyone*, and saving a role no longer drops
  permissions that a newer theatre has and this Kino doesn't know.
- The installer and portable zip are about 23 MB bigger (x64 and ARM64; about 18 MB for x86): that is yt-dlp and QuickJS-ng.

## 0.6.2 — 2026-12-13

- **Fewer crashes with the chat open:** reactions no longer each open a small window of their own over the video (a
  burst of them opened and closed windows in the middle of their animation, which is what the two crashes in your logs
  followed); they now float in one layer that stays open. At most six show at once, the oldest going first. Closing the
  side panel now closes the GIF and emoji pickers, menus and tooltips first, and GIFs only play while you can see them
  (the chat in view, the GIF picker open). The window's layout no longer reacts to its own changes.
- **Audio and Subtitles panels:** the track playing is ticked when you open them, and opening them no longer picks that
  track again by itself (it could restart the sound or load your subtitle file again). Clicking the track already
  playing does nothing; the tick follows the track while the panel is open.
- **Smoother fullscreen, also in HDR:** the bars fade in and out without opening and closing windows over the video each
  time, the video window is only moved when it really moves, the edge glow is only there while it glows, and the check
  of whether your display is in HDR mode runs in the background and only when it can have changed (another display,
  Windows' HDR switched), not every 5 seconds. The bars still show only from the top and bottom edges and fade 3 seconds
  after you leave them.
- **Better crash evidence:** the log writes the buttons you used and what opened and closed at once, so the last moments
  before a crash are in the file; it notes chat messages and reactions arriving (only that one came, never what it says),
  menu choices and flyouts, and list rows by their place and name ("Playlist row 3: …"; a chat message only by its
  place). Some crashes inside WinUI itself end Kino before it can write anything: the README's "Crash dumps" shows
  how to have Windows keep a dump of those.
- Fixed: "Check for updates" could run two checks at once (it now shows the automatic check too); a false "JUMP" in the
  log every time you pressed Play after a pause; the picture settings were sent twice after each side panel slide; the
  log said "video reconfigured" twice per change and named the side panel's previous tab when it opened; Original aspect
  used a value libmpv no longer recommends (it warned each time).

## 0.6.1 — 2026-12-13

- **Kino now keeps a log file** at `%LOCALAPPDATA%\Kino\Logs` (the portable copy: `Data\Logs` next to Kino.exe) to help
  find problems: one file per run, `kino-<date>-<time>-<number>.log`, the last ten runs kept. It isn't shown anywhere in
  Kino. If Kino crashes or stops responding, a small `.dmp` file is written next to it. Send us the newest files from that
  folder when something goes wrong. The log holds what Kino did (buttons used, links' addresses without their secret parts,
  what the player said); never chat messages, passwords, invite codes or keys. Save diagnostics now names the log file.
- **No more freezes when switching tracks on a link:** changing the audio or subtitle track, the picture settings, the
  volume and the rest no longer make Kino wait for the player, which could freeze the whole window while a link was
  reading or the sound was starting. It also waited for the player at the end of the side panel's slide, the likely
  reason opening and closing the chat could freeze or close Kino.
- **Sound that went missing:** an audio track picked in one video stayed picked for the next one, which then played with
  no sound when it didn't have that track. Each video now starts with its own tracks, and the track you picked for an
  item comes back when that item plays again. If Windows' sound output won't start, Kino tries again two ways and then
  tells you instead of staying silent.
- **Google Drive links:** a Drive share link added from another app now plays too, Google's servers are asked as a browser
  would ask them, and a Drive link that doesn't play says Drive's reason (not public, download limit, virus scan, deleted).
- **Join buttons on the home page:** each screen in the list has its own **Join** button instead of the whole row being
  clickable. While it joins it shows a small spinner and "Joining…" (the other Join buttons wait), and if it fails the
  reason shows under that screen. Create, Join with a code, Check for updates, Add link and Match my files show a spinner
  in the button the same way.
- **Buffering:** a small spinner shows in the middle of the video while it waits for data, a seek or a link to open (after
  a moment, so quick seeks don't flash it), with "Buffering…" under it after 2 seconds; it goes as soon as the video plays
  on. Switching an audio track or loading a subtitle file says so in its panel until it's done.
- **Chapters:** the Chapters button shows the name of the chapter playing. In the list, each picture keeps its own shape
  (a wide film's pictures are wide and short), with no black bars.
- **The host can leave without closing the screen:** Leave (and "Leave the screen…" next to Close screen) asks first and
  says what happens: "Cleo will take over while you're away", or that the screen closes in 15 minutes if you don't come
  back (5 if nobody else is there).
- Fixed: a few things that could close Kino at once (a problem inside the video window's or the player's own threads,
  the side panel's slide, an unusual chat time, a GIF search result without a picture) are now caught and logged.

## 0.6.0 — 2026-12-13

- **Google Drive share links play:** paste a Drive "view" link (…/file/d/…/view, …/preview, open?id=…, uc?id=…) and
  Kino turns it into Drive's direct download link, checks it and names the item after the file. That direct link is
  what's shared, so every Kino plays it. A file that isn't shared publicly, one Drive won't serve right now (its
  download limit), or a Drive folder says so in plain words instead of adding an item that can't play.
- **Your own link for a link item:** in the playlist, a link's menu has "Use my own link…": you play another link (a
  mirror, your own copy) for the same item while everyone stays on the same item, in step. The row says "Your link: …";
  "Use the shared link" goes back. When the shared link doesn't play for you, its notice offers the same.
- **A tidier playlist:** one row per item with its number and name on one line, and its kind (file, link or YouTube),
  length and your copy's state ("Your copy", "Pick your copy", "Length differs…", "Shared link", "Your link: …") on the
  second; the current item has an accent bar. Pointing at a row shows Play, Move up, Move down and Remove (when you may);
  rows still drag to reorder, and a click opens the row's menu. Add (files, a folder or a link) and Match my files are a
  toolbar at the top.
- **Change your name from your own card:** click yourself in Viewers for "Change your name…" (where the theatre allows
  it) instead of "That's you"; the separate Change name link on the card is gone.
- **Picture and Audio are separate:** "Picture and sound" is now **Picture** (zoom, pan, aspect, fit, HDR, per-file,
  reset), and the sound options moved to **Audio** (it was "Audio track", and now has a sound-wave icon): the audio
  tracks, your personal sync offset and what volume boost means.
- **HDR:** an HDR video (HDR10, HLG or Dolby Vision) plays as HDR when Windows' HDR is on for the display Kino is on.
  Picture names the video's format, and shows an **HDR** switch when the video is HDR and the display is in HDR mode;
  off shows it in SDR (tone-mapped). The choice is kept. Moving Kino to another display, or turning Windows' HDR on or
  off, is noticed within a few seconds.
- **Volume boost, explained and asked for:** the volume slider shows 0–100% as normal and marks 100–200% as the boost
  zone (a tick at 100% and a line in the caution colour), and the percentage beside it turns that colour while boosted.
  Dragging past 100% now asks every time Kino starts ("Boost anyway" or "Keep at 100%"): it used to ask once for ever,
  so anyone who had said yes once never saw the warning again. Kino always starts at 100% or less.
- **Volume with the mouse wheel:** the wheel over the video changes the volume in 5% steps, as ↑ and ↓ do (both stop at
  100% unless you allowed boost this session), and a change shows "Volume 85%", "Volume 150% (boost)" or "Muted" at the
  top left of the video for a moment.
- **Chapters:** a video with chapters has a Chapters button by the volume. It lists every chapter with a small picture
  of it, its time and its name; click one to jump there (for everyone in a screen, if you may seek). The pictures are
  made in the background by a second, hidden player and kept for next time; for links only once you open the list.
- **Time remaining:** click the time left of the seek bar to show the time remaining ("−1:23:45"); click again for the
  time elapsed. Kino remembers which.
- **Subtitles: only what applies is on.** With no subtitles shown, the timing and look are greyed out; with a subtitle
  track made of pictures (Blu-ray and DVD rips), the font, colour, outline and box are greyed out, but **size and
  position now work** for it. A short line says why.
- **A cleaner chat:** messages from the same person in a row share one header (their initial in their colour, the same
  colours as the pop-ups, their name and the time); notices such as joins are one small line; the reactions are a flat
  row. **GIFs you can see:** the GIF button opens a larger picker over the chat, with the search on top and the GIFs in
  two (on a wide window three) columns of about 160 px.
- **Fullscreen bars only when you go for them:** moving the mouse over the picture no longer brings the bars back; move
  it to the top or bottom edge (where the bars are) and both show. They fade 3 s after the pointer leaves them. Keys, a
  click, pausing and open menus work as before, and the pointer still hides when it rests over the picture.
- **Update offers only on the home page:** an update found while you're in a screen or watching never pops up; it waits
  until you're back on the home page. Check for updates still asks at once.

## 0.5.0 — 2026-12-12

- **A proper home page:** outside a screen Kino opens on a home page laid out like the web's lobby: the logo and your
  name at the top (click your name to change it), three cards to create a screen, join one with a code or a link, or
  watch a file alone, then the screens from every theatre with search, filters and each theatre's state (a dot, its
  ping, or why it can't be used), and an About card with the version, a **Check for updates** button ("Checking…",
  "You're up to date (0.5.0)", or the update offer; a failed check says why in plain words), the licence, links to the
  source on GitHub and to kino.sriharan.me for downloads, and the credits. The cards sit side by side on a wide window
  and stack on a narrow one.
- **No player controls on the home page,** and **in a screen the only way back to it is Leave:** the Lobby button is
  gone from the top bar while you're in a screen. An invite opened from outside while you're in a screen asks first,
  then leaves and joins.
- **Invite and screen settings, and roles, open as dialogs over the video** instead of replacing it: the video keeps
  playing, dimmed, behind them. Esc or ✕ closes them, Tab stays inside them, and errors show in them as before.
- **Subtitle styling works:** the font, colour, size, outline, box and position now apply to every text subtitle,
  including .ass files and the subtitle tracks inside most MKV files, which kept their own look before. A subtitle
  track made of pictures (as on Blu-ray rips) says it can't be restyled.
- **The side panel slides open and closed** and the video resizes smoothly with it, instead of jumping. Other movements
  (the fullscreen bars, pop-ups, dialogs, the home page) are short and use the same easing, and all of them are off
  when Windows' "Animation effects" setting is off.
- **The room pill at the top right** now reads "Screen name · Theatre · 42 ms" (no dot, no viewer count; the Viewers
  button at the bottom shows the count).
- **Viewers are cards:** the name with a "host" or "co-host" badge, the ping underneath, "Change name" on your own card
  (where the theatre allows it), and the device's icon on the right. The rest (roles, sync status, what you muted) is
  in the card's tooltip.
- **Any emoji as a reaction:** where the theatre allows it, More… beside the reactions opens a searchable picker of
  every emoji, by category (or type one with Windows' emoji panel, Win + .). The quick reactions are now the eight
  you use most, counted on this PC per profile, starting with the usual eight. Reactions from others always show
  whatever emoji they sent.
- **A click on the video no longer plays or pauses** (owner request): use the play button, Space, K or the media keys.
  A double click still toggles fullscreen, and in fullscreen a click while the bars are hidden only brings them back.
- **The window is named after what's playing,** e.g. "Spider-Man 2 (2004).mkv – Kino", in the taskbar and Alt+Tab
  too; "Kino" when nothing plays.
- **The fullscreen attention outline is around the screen now:** when a chat pop-up appears in fullscreen, the edge of
  the whole video glows in the sender's colour (a 3 px line that pulses twice and fades); the pop-up itself no longer
  has an outline. Muted people never pop up, so they never glow either.

## 0.4.2 — 2026-12-12

- **Fixed for real: closing Kino froze the other apps on the PC.** The cause was a check Kino runs every 200 ms to keep
  the video player's own windows from taking the mouse. Once Kino's video area was gone during closing, that check
  looked at every window on the desktop instead and switched off the windows of every app that was open, so clicks gave
  the error sound and those apps stayed frozen until restarted. It now only ever touches the video player's own windows
  inside Kino, and nothing once that area is gone. If your apps froze after closing an older Kino, restarting the PC (or
  those apps) brings them back; it won't happen again with this version.

## 0.4.1 — 2026-12-12

- **Closing Kino no longer leaves the PC stuck:** after closing, clicks everywhere could give the error sound and the
  windows that were open before stopped responding, because Kino didn't really exit: the video player was shut down
  too late, in a way that could wait for ever, and its (invisible) video window stayed over the screen. Kino now hides
  its window and ends the player, the pop-ups, the timers and the screen connection while the window is closing, never
  waits on anything for more than a moment, and makes sure it has exited a few seconds later whatever happens. This
  also lets an update replace Kino straight away.
- **Google Drive download links get their real name, and aren't called a web page:** Drive answers a quick check
  with an empty web page, so Kino said "That link is a web page" when such a link didn't play. Kino now also asks for
  the first bytes of the file and only calls a link a web page when those are a web page too. A link you add (or
  open) is named by the file name the server gives (for Drive, e.g. "Spider-Man 2 (2004) … .mkv" instead of
  "download"), else by the end of the link, else by the site; names are tidied and kept to 200 characters, so the
  theatre never refuses a link for its name. A link longer than the theatre allows (2048 characters) says so instead
  of failing.
- **Chat pop-ups at the bottom right:** others' messages now pop up at the bottom right of the video, newest at the
  bottom (the owner's request; the same on every Kino). Notices at the bottom centre move left of them instead of
  overlapping. In fullscreen, each new pop-up has an outline in the sender's colour and a ring that pulses briefly to
  catch your eye (just shown for a moment, without the pulse, when Windows' animations are off).

## 0.4.0 — 2026-12-09

- **Change your name in a screen:** your own row in Viewers has "Change name…". The new name shows for everyone at
  once (chat says "… is now called …"), stays after a reconnect, and is kept for next time. Needs an up-to-date
  theatre; on older ones the new name applies from your next join, as before.
- **The invite code only for people who may invite:** the code, the invite link, the copy buttons, "New code" and the
  code in the screen name's tooltip show only if you have "See and regenerate the invite code" (the host, co-hosts, or
  a role that grants it). Everyone else sees "Screen settings…" with the settings only. Losing the permission hides
  the invite at once.
- **What's playing, in the lobby:** hosts (or anyone who may edit the settings) can turn on "Show what's playing in the
  lobby (public screens only)"; the lobby then shows "Now playing: …" under the screen, and the search finds it.
- **Clearer messages:** a limit now says "Slow down a little." and a missing permission names it, e.g. "You don't
  have permission to do that (Send GIFs)."
- **Device icons:** Viewers shows a small Windows, Android, Linux or web icon before each name (when the screen shows
  devices); point at it, or use a screen reader, for the name.
- **Reconnecting, everywhere:** while the connection is down, the screen pill says "Reconnecting…" with an amber dot,
  and the note over the video says "Reconnecting… (playback continues)", in fullscreen too. It no longer disappears
  after a moment.
- **Theatres that can't be used say why:** the lobby's theatre badges and the theatre list in Create follow each
  theatre's health, and one that needs a newer Kino says "needs a newer version of Kino (check for updates)". Opening
  the lobby pings the theatres again.
- **Roles:** "New role" is greyed out at 20 roles (a screen's limit), with the reason.
- **Buffering is noticed sooner:** waiting for a seek or for the player to start again now counts as buffering (not only
  a slow network), so a screen that waits for everyone waits for you too.
- **The display stays on while a film plays** (YouTube too), and may sleep again when it's paused or you leave.
- **Open a link now:** the playlist's "Add link…" has "Open now" next to "Add link", to play it straight after the
  current item.
- **Resume in a screen:** if you watched a file before and may seek, Kino offers "Resume from m:ss" when the screen
  starts it (for everyone). It's never applied by itself in a screen.
- **A link that won't play says why:** that the server refused it (with its answer, e.g. 403 or 404), that it's a web
  page rather than a video, or that it couldn't be reached.
- **Subtitles:** a subtitle file named after the video in the same folder is offered as "Next to the video: …" (it's
  no longer switched on by itself); a new "Outline colour"; the Subtitles button is off for YouTube videos (YouTube's
  own controls have captions).
- **About:** the lobby has "About" with the version, licence, source code, what stays on your PC and what is shared,
  and credits.

## 0.3.0 — 2026-12-09

- **No more rail beside the video:** Viewers, Playlist and Chat are now icons in the bottom bar, just left of audio,
  subtitles, picture and fullscreen, behind a thin divider (as on the web). Viewers and Playlist show their counts,
  Chat the unread messages; the open one is highlighted. The side panel has a close button at its top right, and the
  video takes the whole width while it's closed. The tabs work in fullscreen too: the panel opens beside the video.
- **New chat pop-ups:** messages over the video now sit at the bottom left, each with the person's initial in their
  colour and their name (in the same colour) above the message or GIF, on a flat dark bubble. The "Mute" button is now
  an icon that shows only while the pointer is near the pop-ups. Clicking a pop-up opens the chat. The colours are the
  same in every Kino app.

## 0.2.2 — 2026-12-08

- **YouTube stays closer in sync:** YouTube can't change speed, so a drift between 0.5 and 1.5 s used to stay ("catching
  up") until it grew past 1.5 s. Now a drift that stays over 0.5 s for 6 s gets one seek (as on the web and Android).

## 0.2.1 — 2026-12-08

- **GIF search without your own key:** Kino has its own GIPHY key now, built into the release. The "GIPHY API key" box
  in the GIF picker is gone, and a key you saved before is removed from `settings.json`. Pasting a GIF link still works.
- **Fixed: a connection that dropped in the second after joining** left the screen looking joined but offline, with no
  reconnect; it now reconnects (or, if the theatre ended it, the join says why).
- **Fixed:** a reconnect refused by the theatre (banned, closed, full) ended the screen twice; clock-sync rounds could
  overlap and mix their measurements (now one at a time, as on the web); leaving a screen left its sync engine on.

## 0.2.0 — 2026-12-08

- **The Kino logo** sits beside the name in the top bar, as on the web; the app icon, the installer and the taskbar
  use the original Kino logo.
- **Sync numbers off by default:** the drift and speed over the video show only after you turn on "Show sync details
  over the video" in Picture and sound. A choice you made before is kept.
- **New addresses:** invite links are now `https://kino.sriharan.me/join#…`, and the theatre list comes from
  kino.sriharan.me (then its old address, the cache and the built-in list). Links to the old addresses still work.
- **No gradients:** in fullscreen the bars sit on a flat dark scrim instead of a fade; the unused brand gradient brushes
  are gone (Kino's colours are flat primary and secondary).
- **Player polish from a design review:** Subtitles and Picture and sound open above their button, inside the window,
  with a title, and scroll when the window is short (they ran over the title bar). Zoom shows its value in its label.
  Box opacity is off while the background box is. The side panel's title carries the count, no longer repeated inside;
  a playlist row shows "✓ your copy" instead of repeating the file name. The Viewers panel's buttons are one width
  and "Close screen…" is red. "Resumed at…" goes away when a screen starts. The host is shown in the brand purple.
- **New look (Phase 23 relayout):** the original Kino logo is the app icon, and its violet is the accent. A room pill
  in the middle of the top bar shows the screen, its viewers, the ping and the theatre. A rail at the right edge
  (Viewers, Playlist, Chat) opens the side panel, and a fold button folds it; Chat and Playlist left the bottom bar.
  Clicking the open tab no longer closes the panel. Screen settings is an icon button. Controls stay native.
- **In-app updates:** Kino checks for a new version at start and every 6 hours, and offers it in a pop-up in the lobby
  (never over a film), with the release notes. "Update now" downloads it, checks it against the release's checksums,
  installs it and starts Kino again; the portable edition replaces its own files and keeps its Data folder. "Check
  for updates" sits beside the version in the lobby; "Skip this version" stops the pop-up for that version. After an
  update the lobby says "Kino updated to <version>".
- **Fixes found while writing the wiki reference:**
  - A YouTube item that can't play on this PC (an error, an invalid link, no WebView2 Runtime) now counts as finished
    here, so the screen no longer waits at its end for this PC.
  - "Pick your file", "Waiting for the others" and a length mismatch show over the video even with the sync details
    off; the overlay names the sync state in words ("In sync", "Catching up") instead of code names.
  - Private screens you have joined or created let you back in without the password, as the theatre allows (and as on
    the web); an empty password is caught before it's sent.
  - The theatre's own error words are shown, not raw JSON ("Theatre returned 400: {…}").
  - Ready checks: a finished check from before you joined no longer stays up; "Everyone is ready" counts only who's
    here; the countdown follows the theatre's clock.
  - GIFs: titles are cut to the theatre's 100 characters and only links it accepts are offered.
  - After a reconnect the clock re-syncs fully (8 samples, as the spec and the web do).
  - A malformed message from the theatre is skipped instead of quietly stopping the connection.
  - In fullscreen the bars come back when someone pauses, and stay while paused.
  - Screen settings: changes from others no longer wipe what you're typing.
  - Chat pop-ups don't show while the chat is open beside the video in fullscreen.
  - Adding files no longer skips a file just because it is about as long as an item with no copy here (another
    episode); only a file with the same name counts as already on the playlist.
  - Dropping files says how many were added and how many were already on the playlist.
  - The diagnostics log also leaves out chat text, GIF titles, ready-check names and secrets (the same list as the web).
- **Network changes:** when a clock re-sync sees the ping time jump (over 1.5 × and 20 ms more), the clock is measured
  again fully at once instead of being nudged by the slower samples.
- **Show sync details over the video** (Picture and sound) is now remembered between launches.
- **After sleep or a lock:** the clock re-syncs fully as soon as Kino notices the gap, as the web does, instead of
  waiting for the next periodic re-sync.
- **Media keys and Windows' media overlay:** they show what's playing and in which screen; play, pause, next and
  previous go through the screen like the buttons do (with the same permissions).
- **Drag files in** from Explorer: on the video, a hint says what the drop does. One file while the current item needs
  your copy becomes your copy; otherwise files (or a folder's media) are added to the playlist, or matched if you may
  not add; outside a screen the file plays here.
- **Minimum window size** (720 × 480), so the controls and the side panel no longer overlap in a tiny window.
- **No WebView2 Runtime:** a YouTube item now says what to install instead of closing Kino.
- **Chat pop-ups:** while the chat isn't in view (a closed panel, another tab, or fullscreen), others' messages and GIFs
  pop up over the bottom right of the video for a few seconds (a GIF on its own, with the sender's name on it); click
  one to open the chat.
- **Reactions as on the web:** a big emoji with the sender's name rises from a random place along the bottom of the
  video and fades out.
- **Mute or hide someone, only for you:** from the viewers list, a pop-up's Mute button, or right-clicking a message.
  Muted: no pop-ups, their messages stay in the chat. Hidden: their messages, GIFs and reactions aren't shown; the
  viewers list marks them and shows them again. Nothing is sent; others don't know.
- The codec error now suggests trying another copy of the file.
- **Save diagnostics…** (Screen settings): a text log of what this PC received, sent and did in the screen, with any
  jump the player made by itself marked JUMP. No chat and no file names; it stays on your PC until you save it.
- **YouTube quality:** "Show YouTube's controls" (the audio button during YouTube items) brings back YouTube's own
  controls, whose gear sets the quality. YouTube doesn't let other apps set it directly.
- **Fixed: jumping to 0:00 and back, and play/pause flicker.** Everyone, the host too, now follows one shared timeline:
  a small drift is eased back slowly with the speed, a big one (over 3 s) is a seek. The host no longer rewrites the
  timeline with its own position, so a glitch on one device stays on that device. After a "wait for everyone" pause
  ends, the screen doesn't pause again for 10 s. The seek bar no longer seeks when it merely loses the pointer.
- **New player layout:** what's playing, the viewer count, screen, ping and theatre on top, with Screen settings on the
  right for those who may change it; below the video, the seek bar (hh:mm:ss, chapter marks) and icon buttons:
  play/pause, 10 s back and forward, previous, next and volume on the left; audio track, subtitles, chat (with the unread
  count), playlist, picture and sound and fullscreen on the right. Your name is now entered in the lobby.
- **Fullscreen:** the controls lie over the video and fade after 3 seconds without input while playing, taking the
  pointer with them; the mouse or any key brings them back. In a window they always show.
- **Fixed:** in a window that isn't maximised, the pointer over the video showed a resize cursor.
- **Fixed:** quick presses of ←/→ or J/L in a screen didn't add up (each started from the old position).
- **Fixed:** keyboard shortcuts didn't work while a slider, a button or the YouTube video had focus, or after typing your
  name or a code; holding Space flipped between play and pause. Shortcuts now work whatever has focus, except while
  typing. A click on the video plays or pauses; a double-click toggles fullscreen.
- **Notices that stay:** rejected actions, rate limits and "Resumed at" show for 6 seconds at the bottom of the video;
  a file, codec or YouTube error stays until you dismiss it or the item changes. They used to vanish within a moment.
- **Back to the lobby with the reason** whenever a screen ends for you: kicked, banned, closed, opened again elsewhere,
  or a reconnect that gave up after a minute. Errors on the screen settings page now show on that page.
- **Your name is remembered** between launches.
- **Join a screen** accepts a pasted invite link (app, invite page or web app), and ignores spaces, dashes and case in
  typed codes.
- **Create a screen:** unavailable theatres are greyed out with the reason; with none available, Create says so.
- **Subtitles:** "Stop sharing this file" removes a file you shared (or, with the permission, someone below you shared);
  anyone showing it goes back to Off.
- **Links end and move on:** the host tells the screen a link's length once it has loaded it, so the next item starts.
- **Web viewers:** Kino recognises invite links from [Kino for the web](https://app.kino.sriharan.me)
  (`https://…/#<theatre>/<code>`) when it is started with one. Web and Windows viewers can share a screen.

## 0.1.0 — 2026-11-25

The first release: watch videos together, in sync, with everyone playing their own copy.

- **Screens on free theatres:** one lobby across every theatre (Aurora, Nova); create public or private screens, join by
  code or `kino://` invite link; automatic reconnect.
- **Smooth sync:** clock sync, scheduled starts and gentle speed correction (no jumps for small drift); late joiners and
  reconnects catch up on their own.
- **Playlists:** local files, folders, direct links and YouTube; your copies are matched by length and name, with a
  warning if a file differs; the screen moves on to the next item by itself.
- **Hosts, co-hosts and roles:** Discord-style roles and permissions, co-hosts take over while the host is away,
  moderation (mute, kick, ban), screen settings, ready checks, "wait for everyone" when someone is buffering.
- **Chat:** messages, GIFs (GIPHY), reactions over the video, history for late joiners.
- **Subtitles:** embedded, your own, or shared with the screen; timing and look stay on your PC.
- **Player:** libmpv (practically every format, hardware decoding), fullscreen, keyboard shortcuts, audio tracks, zoom,
  aspect, fit, volume boost, personal sync offset, resume position.
- **Windows:** installer (per user, no admin) and portable editions for x64, x86 and ARM64; update notice in the lobby.
