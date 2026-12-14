# Release test checklist (Windows)

The manual part of a release (C-21.6): what the automated tests can't see. Run it on a real PC with the installer
from `dist` (or the release page) before tagging, then add a row to the record at the end. A second device in the same
screen is needed for the sync and chat checks: the web client (<https://app.kino.sriharan.me>) is enough.

Use test media, not personal files. Tick a box only after seeing it work; write what failed in the record.

## 1. Install and open

- [ ] `Kino-Setup-<arch>.exe` installs (unsigned builds: SmartScreen, "More info", "Run anyway"); Kino opens from the
      Start menu.
- [ ] The portable zip runs from a folder of its own.
- [ ] About shows the version you're releasing.
- [ ] **Update pop-up only on the home page:** with `KINO_UPDATE_AS=0.0.1`, start Kino straight into a file (or join a
      screen) and wait a minute: no pop-up while watching; go back to the home page (Lobby, or Leave): it pops up then.
      Opening a file from Explorer while the pop-up shows closes it; it comes back on the home page. Check for updates
      asks at once.
- [ ] **Update from the previous release:** its lobby offers this version; Update now downloads, installs (or replaces
      the portable copy) and restarts Kino, which says "Kino updated to <version>" once. The home page's **Check for
      updates** then shows "Checking…" and "You're up to date (<version>)"; with the network off it says it couldn't
      check, in plain words.
- [ ] The window can't be made smaller than 720 × 480; resizing and moving between displays keep the video in place.
- [ ] **Log file (0.6.1):** after a run, `%LOCALAPPDATA%\Kino\Logs` (portable: `Data\Logs`) has
      `kino-<date>-<time>-<pid>.log` starting with the version, Windows, the graphics adapter and displays, and ending with
      `exit: done`; it has the buttons used, `load https://…` with any `token=`/`sig=` values as `***`, `set …→ ok` lines,
      the tracks and libmpv's messages, and no chat text, password, invite code or device key (search the file for them).
      Eleven runs later only ten files are there. Save diagnostics' message names the log. End Kino from Task Manager while
      playing: the next run's log starts with "the last run … didn't close normally" and its last lines. Kino shows no log
      anywhere.

## 2. Screens

- [ ] Create a public screen; the lobby lists it with its theatre.
- [ ] Join it from another device with the invite link, and with the code typed in.
- [ ] A private screen asks for the password; a wrong one is refused with a reason; rejoining later doesn't ask again.
- [ ] Click your own card in Viewers: the menu has "Change your name…" (no "That's you", no Change name link on the
      card); the other device sees the new name at once.
- [ ] **Home page:** logo and your name at the top (click it to change it); Create, Join and Watch alone cards side by
      side on a wide window, stacked below 900 px wide (try the 720 × 480 minimum: nothing is cut off); search,
      filters and the theatre dots work; About has the version, Check for updates, the licence, the GitHub links and
      kino.sriharan.me (they open in the browser) and the credits. No player bars on the home page.
- [ ] **In a screen there is no Lobby button,** only Leave. Opening an invite link to another screen while in one asks
      "Join another screen?"; Leave and join leaves and joins it.
- [ ] **Invite and settings** (gear, or the button under Viewers) and **Roles…** open as dialogs over the playing video,
      dimmed behind; Tab stays inside, Esc and ✕ close them, focus comes back; a refused change shows its reason inside.
      Also in fullscreen: the bars stay below the dialog.
- [ ] A viewer without "See and regenerate the invite code" sees no code, link or New code; the host's New code
      reaches only those who may invite.
- [ ] "Show what's playing in the lobby" on a public screen: the lobby card says "Now playing: …".
- [ ] Leave: back to the lobby; the other device sees you go.
- [ ] **Join buttons (0.6.1):** a screen row isn't clickable; its **Join** shows a spinner and "Joining…" while the other
      rows' Join buttons are disabled, then joins. A screen that closed meanwhile says so under its row and the button is
      back; a full one reads "Full". Create shows "Creating…", the Join card "Joining…", Check for updates "Checking…",
      Add link / Open now "Checking…" and Match my files "Matching…", each with a spinner in the button.
- [ ] **Host leaves (0.6.1):** as host with a co-host present, Leave (top bar, and "Leave the screen…" under Viewers) asks
      "Leave the screen?" with "<co-host> will take over while you're away."; Leave: the other device sees "<co-host> is
      standing in for the host" and keeps playing. Without a co-host: "It closes in 15 minutes if you don't come back."
      (alone: "… 5 minutes if no one comes back."); Cancel keeps you in. A viewer's Leave asks nothing.

## 3. Playback and sync

- [ ] Add a file (button, and dragged from Explorer onto the video: the hint says what will happen); it plays on both.
- [ ] Add a Google Drive download link (`drive.usercontent.google.com/download?…`): the item is named after the file,
      not "download", and it plays on both (or a link that doesn't play says why, never "a web page" for a video).
- [ ] **Google Drive (0.6.1):** a Drive share link (`…/file/d/…/view`) added from the web app plays on this PC (it plays the
      direct link); a large public Drive video (over 100 MB) plays; a private one's notice says it isn't public. The log
      shows the conversion, the HEAD and GET lines and "Drive answered: File".
- [ ] **Google Drive view links:** paste `drive.google.com/file/d/…/view?usp=sharing` of a public test video: the item
      is named after the file, the link the other device gets is `drive.usercontent.google.com/download?id=…`, and it
      plays on both. A private file says "This Google Drive file isn't public…"; a Drive folder link says it's a folder.
- [ ] **Your own link:** on a link item, the row's menu "Use my own link…" takes another link to the same video: only
      this PC plays it (the row says "Your link: …"), both stay in sync; "Use the shared link" goes back. A link item that
      fails to play offers "Use my own link…" in its notice.
- [ ] **Playlist rows:** name on one line (ellipsis), kind icon, length and state on the second; the current item has
      the accent bar; pointing at a row shows Play, Move up/down and Remove only as permitted (a viewer without them sees
      none); drag to reorder still works; Add (Files, A folder, A link) and Match my files at the top; Tab and Enter reach
      the row menu.
- [ ] Play, pause, seek on the bar and with the arrow keys: the other device follows within a second.
- [ ] Media keys and Windows' media overlay (volume flyout) show the item and pause/play the screen.
- [ ] **5-minute sync check:** both devices playing, side by side; no jumps, no audible echo, the overlay stays "In
      sync". Lock the PC for a minute, unlock: it catches up on its own.
- [ ] Fullscreen (F, double-click): the controls fade after 3 s and the pointer hides; Esc leaves.
- [ ] **Fullscreen hot zones:** with the bars hidden, moving the mouse over the middle of the picture shows the pointer
      but not the bars; moving it to the bottom (or top) edge band shows both bars; they stay while the pointer is on
      them and fade 3 s after it leaves. A key, a click, pausing and an open flyout still show / keep them.
- [ ] **Volume:** the slider has a tick at 100% and a caution-coloured line from 100% to 200%; dragging past 100% the
      first time after starting Kino shows "Boost the volume above 100%?" ("Boost anyway" / "Keep at 100%"); after Boost
      anyway the percentage and the speaker icon turn the caution colour; restarting Kino starts at 100% and asks again.
- [ ] **Wheel and indicator:** the mouse wheel over the video (and ↑/↓) change the volume by 5%, stopping at 100% until
      boost was accepted; "Volume 85%", "Volume 150% (boost)", "Muted" shows top left for about 1.5 s, below the sync
      details when they show, in fullscreen too.
- [ ] **Time remaining:** a click on the time left of the seek bar shows "−01:23:45"; again shows the elapsed time; it
      stays after a restart.
- [ ] **Chapters (0.6.1):** the Chapters button reads the chapter playing (e.g. "Opening titles", cut with "…" when long;
      "Chapters" before the first) and changes as it plays and after a seek; in the list a 2.35:1 film's pictures are wide
      and short (no black bars above and below), a 16:9 one's 160 × 90; the placeholders have the video's shape.
- [ ] **Chapters:** an MKV with chapters shows the Chapters button by the volume; the drop-up lists each chapter with a
      picture (placeholders first for a link), its time and name; a click seeks there (both devices in a screen). Changing
      the item mid-way stops the pictures; nothing stutters while they're made. A file without chapters has no button.
- [ ] **Buffering spinner (0.6.1):** a link (or Wi-Fi throttled): a small spinner on a dark circle in the middle of the
      video while it opens or waits, after a moment "Buffering…" ("Loading…" while it opens) under it; a quick seek in a
      local file shows nothing; it's gone as soon as it plays; in fullscreen too; not over the home page or a dialog.
- [ ] **Tracks on a link (0.6.1):** an MKV link with two audio tracks and subtitles, playing: switch the audio track and the
      subtitles several times quickly: the window never freezes, the panel says "Switching the audio track…" until it's done,
      the sound follows. Then play another file with one audio track: it has sound (0.6.0 played it silent after picking
      track 2). Pick track 2, play another item and come back: track 2 again. The log has "track change" lines with
      libmpv's verbose lines for a few seconds after each.
- [ ] **Chat open and close (0.6.1):** with a video playing (a link too), open and close the chat panel 20 times, quickly
      and slowly, windowed and in fullscreen, with GIFs in the chat: Kino never freezes or closes; the log has no "hang" or
      "crash" line.
- [ ] **Chat with GIFs and reactions (0.6.2):** with a video playing and the chat panel open, 20 times: open the GIF
      picker, wait for the GIFs, then close the panel with the picker still open (the panel's ✕, and the Chat button);
      and send bursts of 10 quick reactions from the other device (hearts, then mixed), the chat open and closed,
      windowed and in fullscreen. Kino never closes or freezes; the picker closes before the panel slides; at most six
      reactions float at once, the oldest going first; clicks on the video and the chat pop-ups still work while they
      float. The log has "flyout opens/closes: GIF picker", "reaction layer opens" once (not per reaction), "reactions
      received: N in the last second", "message received: GIF" (never the text), and no "crash" line.
- [ ] **Audio and Subtitles ticks (0.6.2):** an MKV with two audio tracks and two subtitle tracks: open Audio: the track
      playing is ticked; close and open it five times: the sound doesn't drop or restart, and the log has no "set aid"
      line for those openings. Pick the other track: it plays and is ticked; click it again: nothing happens (no new
      "set aid"). The same in Subtitles: the track showing (or Off) is ticked, opening doesn't reload it, "Your file"
      isn't added again when reopened or clicked again. With the panel open, switch the track another way (the other
      device's shared file removed, a new file loaded): the tick follows. The log names picks as "audio choice: audio
      track 2 (eng)" and "subtitle choice: in the file, sub track 1 (eng)".
- [ ] **Fullscreen bars on HDR (0.6.2):** an HDR display with Windows' HDR on and an HDR10 video, fullscreen: move the
      pointer into the bottom edge and out, and the top edge, 20 times: the bars fade in and out smoothly, with no hitch,
      flash or brightness jump in the picture; moving over the middle of the picture shows only the pointer; the bars
      fade 3 s after the pointer leaves the edge (not at once). Paused: they stay. The same on an SDR display. Toggle
      Windows' HDR while playing: the Picture panel's HDR switch follows within a few seconds (at most 30).
- [ ] **Glow (0.6.2):** in fullscreen a chat message glows the edge (3 px, pulses twice, fades); afterwards nothing stays
      over the video (no thin lines at the edges, no hitch on HDR); two messages in a row restart it; a click near the
      edge reaches the video or the bars.
- [ ] **Picture and Audio:** Picture has zoom, pan, aspect, fit, format line, per-file and reset; Audio (wave icon) has the
      audio tracks, the personal sync offset and the boost text; on a YouTube item Audio has "YouTube's own controls".
- [ ] **HDR** (an HDR display): Windows' "Use HDR" on, an HDR10 test video: Picture says "Format: HDR10" and shows the HDR
      switch, on; the picture is HDR (bright highlights). Off: SDR, tone-mapped; on again: HDR. Windows' HDR off: no
      switch, "Shown in SDR: this display isn't in HDR mode". An SDR file: "Format: SDR", no switch. Move the window to
      an SDR display: the switch goes within a few seconds. Save diagnostics: the "hdr" lines say what libmpv reported.
- [ ] **A click on the video doesn't play or pause** (native video and a YouTube item); Space, K, the play button and
      the media keys do. A double click toggles fullscreen without pausing; in fullscreen with the bars hidden a click
      only brings them back.
- [ ] **The side panel** slides open and closed in about 0.2 s and the video resizes with it smoothly, playing and
      paused, windowed and in fullscreen: no black flash, no smear, no stutter in the picture or the sound. With
      Windows' Settings, Accessibility, Visual effects, Animation effects off, it opens and closes at once, and the
      bars, pop-ups and dialogs don't animate.
- [ ] **The window title** (and the taskbar and Alt+Tab) is "<item name> – Kino" while something plays, "Kino" when
      nothing does.
- [ ] **The room pill** reads "Screen · Theatre · 42 ms" (no dot or count); its tooltip has the code only for those
      who may invite; while the connection is down "Reconnecting…" replaces the ping.
- [ ] A viewer without the file sees "Pick your file"; dropping the file on the video makes it their copy.
- [ ] A file watched before offers "Resume from m:ss" when the screen starts it; nothing moves until it's clicked.
- [ ] The display doesn't sleep while a film plays, and may again once it's paused.
- [ ] Wi-Fi off for 10 s while playing: "Reconnecting… (playback continues)", then back in step without rejoining.

## 4. Chat and reactions

- [ ] **Chat look:** several messages in a row from one person share one header (coloured initial, name, time); a join
      notice is one small centred line; reactions are a flat row. **GIF** opens a picker over the chat with search on
      top, two columns of ~160 px GIFs (three on a wide window), "Powered by GIPHY"; a click sends it and closes it.
- [ ] Messages and a GIF both ways; with the chat closed or in fullscreen they pop up at the bottom right of the
      video, newest at the bottom, with notices moving left of them; clicking one opens the chat. The pop-up has no
      outline. **In fullscreen** the edge of the whole video glows 3 px in the sender's colour, pulses twice and fades
      (about 2 s); a second message during it restarts it in the new colour; the glow is under the pop-ups (over the
      bars' outer 3 px since 0.6.2) and clicks go through it; a muted sender never glows. Animations off: shown 1.6 s, no pulse.
- [ ] A reaction floats up from the bottom on both devices.
- [ ] **Viewers cards:** name and host / co-host badge, the ping underneath, "Change your name…" in yours' menu, the device icon on
      the right; a click opens the menu; a dropped viewer is dimmed and says "reconnecting…".
- [ ] **Any emoji:** on a theatre with `react.emoji`, More… opens the picker: categories, search ("popcorn"), a click
      sends it and the other device shows it; Win + . fills the box under it. The quick bar becomes the eight you use
      most (after a few reactions the new one moves in). A theatre without it shows no More… and only the usual eight.
- [ ] Mute someone's pop-ups, then hide them, from the viewers list; show them again.

## 5. Subtitles and YouTube

- [ ] A same-named `.srt` next to the video is offered as "Next to the video" (not turned on by itself); sharing
      it reaches the other device; style, outline colour and offset apply.
- [ ] **Subtitle look** (font, colour, size, outline and its colour, background box and its opacity, position) changes
      the subtitle on screen at once, while playing and paused, for an .srt file, an .ass file and an MKV's own
      subtitle track; it stays for the next file.
- [ ] **Options that don't apply are off:** subtitles Off: timing and look greyed out with "Turn on subtitles…". A PGS
      or VobSub track: font, colour, outline and box greyed out with the reason; **Size and Position change the picture
      subtitle** (bigger, smaller, higher).
- [ ] A YouTube link plays on both, in step; pause and seek follow.
- [ ] **Native YouTube (0.7.0):** Big Buck Bunny (`https://www.youtube.com/watch?v=aqz-KE-bpKQ`) plays in Kino's own
      player within a few seconds (spinner while yt-dlp reads it), no ads, Kino's controls and picture settings work,
      boost goes past 100%, both devices stay in sync (Sync details: corrections by speed, not only seeks); seek and
      pause follow. The log has "yt-dlp: … formats" and "native, cap 1080 (Screen)" without any googlevideo query.
- [ ] **Quality:** Picture shows "Quality: 1080p (screen default)"; pick 720p: the picture reloads at the same place
      (the other device isn't disturbed) and says "(your choice)"; Screen default again. Screen settings → YouTube
      quality 480p: both reload at 480p unless one chose otherwise. Auto on a 1440p display: "Quality: Auto (1440p)".
- [ ] **Captions and audio:** Subtitles lists "From YouTube: English (auto-generated)"; picking it shows captions;
      style and offset apply. A video with dubbed audio lists its languages in Audio, and switching keeps the place. The
      "YouTube's own controls" switch isn't in Audio.
- [ ] **Fallback:** an age-restricted or members-only video (or rename `yt-dlp\qjs.exe` in a test copy) plays in
      YouTube's own player with "Playing this video in YouTube's own player: Kino couldn't open it directly (…)." and
      the switch "YouTube's own controls" is back in Audio. The item stays there until you leave the screen.
- [ ] **yt-dlp's copy:** after a minute, `%LOCALAPPDATA%\Kino\yt-dlp` has `yt-dlp.exe` and `update.json`; the log has
      "yt-dlp update check: …". The portable copy keeps it in `Data\yt-dlp`. On ARM64, a YouTube video still plays
      natively (QuickJS-ng runs as an x86 program there).
- [ ] **Tracks for everyone (0.7.0):** host and viewer with the same MKV (two audio, two subtitle tracks; the viewer's copy
      may be another release): host's Audio → For everyone → Default English → Apply to everyone: the viewer switches
      and sees "{host} chose the audio track for everyone: …"; the viewer picks Japanese; the host applies again: the
      viewer is back on English. Viewers may choose: Only these (English): the viewer's other tracks are greyed out,
      "Locked by {host}"; the host sees "Locked for viewers" and isn't held. Subtitles Off for everyone: the viewer's
      subtitles go off, Load a file… is greyed out under a subtitle lock. Let everyone choose: the viewer is free and
      keeps the track. A copy without the track says "Your copy doesn't have …".
- [ ] **Roles:** "Choose tracks for everyone" is in the role and override editors under Screen; a co-host has it.

## 5a. Open with and Make it a screen (0.7.1)

- [ ] **Open with, installed:** after installing, right-click an MKV in Explorer → Open with: Kino is listed with its
      icon; choosing it (Kino closed) plays the film alone at once, titled with its name, from where you left it, with a
      same-named `.srt` offered. The same for an MP3 (and a name with spaces and non-Latin letters, in a deep folder).
- [ ] **Default apps:** Settings → Apps → Default apps lists Kino; its page lists the video and audio types. Nothing
      became the default by itself; choosing Kino for `.mkv` there makes a double-click open Kino.
- [ ] **Kino already open:** with the home page showing, Open with on another file: the same window comes to the front
      and goes to the player. Select three files in Explorer → Open with → Kino: one window; the first plays and a
      notice says the other two were left out.
- [ ] **A second file while in a screen** (as host): it opens now for everyone (both devices switch to it). As a viewer
      without "Add to the playlist": the notice "… can't play for everyone …" with **Play alone instead**, which leaves
      the screen and plays it alone.
- [ ] **Portable register and remove:** in the portable copy, About → **Register as a video player**: Kino appears in
      Open with (pointing at the portable Kino.exe); **Undo** takes it back; **Remove registration** removes it. Move the
      portable folder: About says Open with points at a Kino that isn't there; registering again fixes it.
- [ ] **Make it a screen, paused at 10:00:** play a file alone, seek to 10:00, pause, **Make it a screen** → Create: the
      picture doesn't move or reload, the screen is paused at 10:00 (the web client joining shows 10:00, paused).
- [ ] **Make it a screen, playing:** the same while playing: no pause, no jump, no reload; Sync details settle "In sync"
      within a few seconds; the web client joins in step. Subtitles chosen alone stay on.
- [ ] **Make it a screen with a link and with YouTube:** both carry on where they were. A YouTube link opened alone plays
      in Kino's player (with `yt-dlp` renamed in a test copy: the notice offers **Make it a screen**).
- [ ] **Uninstall** removes Kino from Open with and Default apps.

## 6. Leave and uninstall

- [ ] Close Kino while in a screen: the other device sees you leave.
- [ ] Close Kino while a film plays, windowed (the X) and in fullscreen (Alt+F4): within a few seconds Kino.exe is
      gone from Task Manager, and clicking other windows works (no error sound). The same after an in-app update.
- [ ] Uninstall from Settings, Apps: Kino is gone from the Start menu. (Your settings stay in
      `%LOCALAPPDATA%\Kino` unless you remove them.)

## Record

| Date | Version | Arch | Tester | Other device | Result | Notes |
|---|---|---|---|---|---|---|
| | | | | | | |
