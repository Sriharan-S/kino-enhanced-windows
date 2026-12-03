# Release test checklist (Windows)

The manual part of a release (C-21.6): what the automated tests can't see. Run it on a real PC with the installer
from `dist` (or the release page) before tagging, then add a row to the record at the end. A second device in the same
screen is needed for the sync and chat checks: the web client (<https://kino-web.srie.workers.dev>) is enough.

Use test media, not personal files. Tick a box only after seeing it work; write what failed in the record.

## 1. Install and open

- [ ] `Kino-Setup-<arch>.exe` installs (unsigned builds: SmartScreen, "More info", "Run anyway"); Kino opens from the
      Start menu.
- [ ] The portable zip runs from a folder of its own.
- [ ] About shows the version you're releasing.
- [ ] The window can't be made smaller than 720 × 480; resizing and moving between displays keep the video in place.

## 2. Screens

- [ ] Create a public screen; the lobby lists it with its theatre.
- [ ] Join it from another device with the invite link, and with the code typed in.
- [ ] A private screen asks for the password; a wrong one is refused with a reason; rejoining later doesn't ask again.
- [ ] Leave: back to the lobby; the other device sees you go.

## 3. Playback and sync

- [ ] Add a file (button, and dragged from Explorer onto the video: the hint says what will happen); it plays on both.
- [ ] Play, pause, seek on the bar and with the arrow keys: the other device follows within a second.
- [ ] Media keys and Windows' media overlay (volume flyout) show the item and pause/play the screen.
- [ ] **5-minute sync check:** both devices playing, side by side; no jumps, no audible echo, the overlay stays "In
      sync". Lock the PC for a minute, unlock: it catches up on its own.
- [ ] Fullscreen (F, double-click): the controls fade after 3 s and the pointer hides; Esc leaves.
- [ ] A viewer without the file sees "Pick your file"; dropping the file on the video makes it their copy.

## 4. Chat and reactions

- [ ] Messages and a GIF both ways; with the chat closed or in fullscreen they pop up bottom right.
- [ ] A reaction floats up from the bottom on both devices.
- [ ] Mute someone's pop-ups, then hide them, from the viewers list; show them again.

## 5. Subtitles and YouTube

- [ ] A same-named `.srt` next to the video is offered; sharing it reaches the other device; style and offset apply.
- [ ] A YouTube link plays on both, in step; pause and seek follow.

## 6. Leave and uninstall

- [ ] Close Kino while in a screen: the other device sees you leave.
- [ ] Uninstall from Settings, Apps: Kino is gone from the Start menu. (Your settings stay in
      `%LOCALAPPDATA%\Kino` unless you remove them.)

## Record

| Date | Version | Arch | Tester | Other device | Result | Notes |
|---|---|---|---|---|---|---|
| | | | | | | |
