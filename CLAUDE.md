# BetterClipboard

A clipboard history for Windows (.NET 10, WinUI 3, encrypted SQLite) that takes over Win+V. It began as a fork of
`Nucs/BetterClipboard` and goes its own way: `/upstream` goes through what is new there, fixes the bugs that this app shares and
proposes features. It is installed only through Scoop, from the zip of a GitHub release.

## Layout

- `src/BetterClipboard.Core`: everything that needs no Windows call, so that it can be tested without one: the history and
  its store (`Services`, `Storage`, `Security`), search, settings, the texts and rules of what is shown (`Presentation`),
  what each other program's files say, `bclip`'s protocol.
- `src/BetterClipboard.Windows`: every Windows call: clipboard, shortcuts, pasting, tray, pictures, other programs' files.
- `src/BetterClipboard.App`: the program. `AppController` ties the parts together; `Panel`, `Viewer` (also the floats) and
  `Settings` are its windows.
- `src/BetterClipboard.Cli`: `bclip`, which asks the running app through a pipe.
- `tests`: one project each for Core and Windows. `dev`: scripts; `dev/ui` drives the app unseen.
- `dev/lessons.md`: what Windows, WinUI and SQLite do that nobody expects. Read it before working on one of them.

Related code lies together: a list's reader, watcher and rules share a folder, a window's parts are partial classes.

## Commands

- `pwsh dev/check.ps1`: build and test everything. `pwsh dev/check.ps1 search,markdown`: only the tests with one of these
  words in their names, in a few seconds. `-Full`: also the analyzers, the translations and all screens.
- `pwsh dev/ui.ps1 panel,settings`: the scenarios of `dev/ui/Scenarios.cs`, on a desktop that is never shown. Look at the pictures
  in `artifacts/ui` that it names as new or different.
- `python dev/catalog.py missing`: texts without a translation; `add` takes them.
- `pwsh dev/package.ps1 0.2.17`: what a release holds. Pushing an annotated tag `v0.2.17` publishes one; its message is the
  release's notes.

## Never touch the owner's data

- A run gets its own `BETTERCLIPBOARD_DATA_DIR`: it then has its own history, pipe and shortcuts, and `--exit` ends only it.
  `BETTERCLIPBOARD_HEADLESS` (debug builds, only through `dev/ui.ps1`) also keeps it off the clipboard and the keys.
- `BETTERCLIPBOARD_SHAREX_DIR`, `_SCREENSHOTS_DIR`, `_NOTEPADPP_DIR`, `_PSREADLINE_DIR`, `_CLAUDE_DIR`, `_CODEX_DIR`,
  `_EVERYTHING_INSTANCE` and `_RUNMRU_KEY` point it at stand-ins for the other programs.
- Tests use the clipboard only through `IsolatedClipboard`: a copy on the real one pushes an entry out of Windows' own history
  for good.
- Tests of the real key hooks run on CI, or here with `BETTERCLIPBOARD_HOOK_TESTS=1`.

## Threads

- The UI thread has the windows and `AppController`. Others reach it through `TryEnqueueGuarded`; timers and window events
  start with `UiCallbacks.Run`: an exception that leaves such a callback ends the program (`SourceTests` checks both).
- One worker makes every change to the history, in the order asked for; reading happens anywhere.
- The clipboard, the key hooks and some watchers have a window on a thread of their own (`MessageWindowThread`). A hook only
  notes what happened and returns: Windows drops a slow one without a word.

## What has to hold

- What is stored must stay readable: settings and table columns are only added, names of stored enum values stay, and
  `ForgetFingerprint`, the prompts' keys and `MachineBinding` keep giving the same results. A history that cannot be read is
  set aside, never deleted.
- Nothing automatic undoes what the user did: imports and catch-ups bring back nothing deleted, forgotten or never recorded.
- Copied content, commands and paths of the user stay out of the log.
- Every text of the interface goes through `UiText` (in markup `{l:Tr Text='…'}`) with its English as the key, as a whole
  sentence, and gets its four translations. The log and `bclip` are English.
- The panel is cloaked, not hidden, and usually has no keyboard focus: the hook hands it the keys. Whatever it does with a key
  goes through `PanelView.OnKey`, which serves both cases.
- Comments give a reason the code cannot show.
