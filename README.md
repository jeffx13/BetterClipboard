# BetterClipboard

A clipboard history for Windows that opens with <kbd>Win</kbd>+<kbd>V</kbd>, next to where you type. It keeps what you
copy for good, encrypted on your PC, and finds it again in an instant.

<img src="docs/images/panel.png" width="315" alt="The panel: search, tabs, and the last things copied"> <img src="docs/images/panel-search.png" width="315" alt="The panel while searching: the found words are marked">

## What it does

- **Keeps everything you copy:** text, pictures, files, links, formatting. Also after a restart, up to the space you
  give it (16 GB unless you change it). Pinned and grouped items always stay.
- **Searches as you type,** also inside pictures. Match case, whole words, regular expressions, a search that forgives
  typos, and Chinese by pinyin are one button away.
- **Pastes where you were typing,** as it was or as plain text, tidied up, several items at once, or a picture as a file.
- **Views and edits.** Code in color, Markdown laid out, pictures to zoom into, a search inside the text, and the next
  item one key away; any item can float above other windows.
- **Lists from other programs,** each with its own switch: screenshots by Windows and ShareX, what you ran with
  <kbd>Win</kbd>+<kbd>R</kbd>, files opened from Everything, commands typed in PowerShell and Command Prompt, prompts sent
  to Claude Code and Codex, Notepad++'s files and unsaved tabs.
- **Speaks** English, Español, עברית, Русский and 简体中文.

## Install

Windows 10 (2004) or later, x64 or ARM64. Unpack the zip of the
[latest release](https://github.com/jeffx13/BetterClipboard/releases/latest) anywhere and start `BetterClipboard.exe`, or
use [Scoop](https://scoop.sh) with the bucket in [jeffx13/pc-setup](https://github.com/jeffx13/pc-setup):
`scoop install betterclipboard`.

It needs no administrator rights and takes <kbd>Win</kbd>+<kbd>V</kbd> only while it runs. *Settings › General* has the
switch that starts it with Windows.

## Keys

| Key | Does |
|---|---|
| <kbd>Enter</kbd>, <kbd>Shift</kbd>+<kbd>Enter</kbd> | paste, paste as plain text |
| <kbd>Ctrl</kbd>+<kbd>1</kbd> … <kbd>9</kbd> | paste one of the first nine items; while you hold <kbd>Ctrl</kbd>, they show their numbers |
| <kbd>Ctrl</kbd>+<kbd>C</kbd>, <kbd>Ctrl</kbd>+<kbd>T</kbd> | copy only, tidy up and paste (a picture: the text in it) |
| <kbd>F2</kbd>, <kbd>F3</kbd>, <kbd>F4</kbd> | edit, view, float on screen |
| <kbd>Ctrl</kbd>+<kbd>P</kbd>, <kbd>Ctrl</kbd>+<kbd>G</kbd> | pin, groups |
| <kbd>Delete</kbd>, <kbd>Ctrl</kbd>+<kbd>Z</kbd> | delete, undo |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>Delete</kbd> | clear the history (pinned and grouped items stay) |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>R</kbd> | pause recording, go on |
| <kbd>Shift</kbd>+<kbd>↓</kbd> | select several |
| <kbd>Tab</kbd>, <kbd>/</kbd>, <kbd>F10</kbd> | next tab, search box, the … menu |
| <kbd>Ctrl</kbd>+<kbd>F</kbd>, <kbd>Ctrl</kbd>+<kbd>PageDown</kbd> | in the view window: find, next item |

The other keys are in *Settings › Shortcuts*, where every one of them can be changed.

<img src="docs/images/settings.png" width="600" alt="Settings, the page History">

## Privacy

- BetterClipboard never connects to the internet: no account, no telemetry, no update check.
- The history is encrypted. Only your Windows account on this PC can open it; to move your pinned and grouped items to
  another PC, export them to a file with a password.
- What programs mark as private is not recorded, and neither is anything copied in a known password manager or in the
  programs you add. *Forget forever* keeps a text out for good.
- Everything it stores is in `%LOCALAPPDATA%\BetterClipboard`, or in the folder `data` beside the program if you make one.

## From scripts and AI assistants

`bclip` lists, searches, prints and changes the history from a terminal, as text or with `--json`. It is off until you
switch it on in *Settings › Privacy*; any program you run can then read your history with it. `bclip help` has the rest.

## Development

With the .NET 10 SDK, on Windows: `pwsh dev/check.ps1` builds and tests everything, and `pwsh dev/ui.ps1` takes pictures of
every screen without showing one. [CLAUDE.md](CLAUDE.md) says how the code is laid out.

## License

[MIT](LICENSE). BetterClipboard was made by [Eli Belash](https://github.com/Nucs/BetterClipboard); this is a version of it
that goes its own way. [Third-party notices](THIRD-PARTY-NOTICES.md)
