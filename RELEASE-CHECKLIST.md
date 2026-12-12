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
- [ ] **Update from the previous release:** its lobby offers this version; Update now downloads, installs (or replaces
      the portable copy) and restarts Kino, which says "Kino updated to <version>" once. The home page's **Check for
      updates** then shows "Checking…" and "You're up to date (<version>)"; with the network off it says it couldn't
      check, in plain words.
- [ ] The window can't be made smaller than 720 × 480; resizing and moving between displays keep the video in place.

## 2. Screens

- [ ] Create a public screen; the lobby lists it with its theatre.
- [ ] Join it from another device with the invite link, and with the code typed in.
- [ ] A private screen asks for the password; a wrong one is refused with a reason; rejoining later doesn't ask again.
- [ ] Change name on your own card in Viewers: the other device sees the new name at once.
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

## 3. Playback and sync

- [ ] Add a file (button, and dragged from Explorer onto the video: the hint says what will happen); it plays on both.
- [ ] Add a Google Drive download link (`drive.usercontent.google.com/download?…`): the item is named after the file,
      not "download", and it plays on both (or a link that doesn't play says why, never "a web page" for a video).
- [ ] Play, pause, seek on the bar and with the arrow keys: the other device follows within a second.
- [ ] Media keys and Windows' media overlay (volume flyout) show the item and pause/play the screen.
- [ ] **5-minute sync check:** both devices playing, side by side; no jumps, no audible echo, the overlay stays "In
      sync". Lock the PC for a minute, unlock: it catches up on its own.
- [ ] Fullscreen (F, double-click): the controls fade after 3 s and the pointer hides; Esc leaves.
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

- [ ] Messages and a GIF both ways; with the chat closed or in fullscreen they pop up at the bottom right of the
      video, newest at the bottom, with notices moving left of them; clicking one opens the chat. The pop-up has no
      outline. **In fullscreen** the edge of the whole video glows 3 px in the sender's colour, pulses twice and fades
      (about 2 s); a second message during it restarts it in the new colour; the glow is under the bars and the
      pop-ups and clicks go through it; a muted sender never glows. Animations off: shown 1.6 s, no pulse.
- [ ] A reaction floats up from the bottom on both devices.
- [ ] **Viewers cards:** name and host / co-host badge, the ping underneath, "Change name" on yours, the device icon on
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
      subtitle track; it stays for the next file. A PGS track (Blu-ray rip) says it can't be restyled.
- [ ] A YouTube link plays on both, in step; pause and seek follow.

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
