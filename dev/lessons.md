# Lessons

What cost time once, with the reason.

- A rewrite brings old bugs back, because nothing in the new code tells of them. Before it is released, go through the bug fixes
  in all the release notes, one by one.
- `git apply --cached --unidiff-zero` puts added lines where the new file has them. With an earlier block left out they land too
  low, and nothing says so. Build a commit made of single blocks on its own (`git worktree add`) before the next one.

## Windows

- Nobody can replace a file while any program has it open, `FileShare.Delete` or not. Read other programs' files in one go and
  close them before storing anything: Claude Code could not rewrite its history while BetterClipboard waited for its own
  database with that file open.
- A folder watch ends silently when its folder is deleted, and `EnableRaisingEvents` can stay true. Every error but a full
  buffer means it is over (`FolderWatchErrors`).
- A file that its program keeps open for appending (Codex's sessions) raises no change, and its folder shows the old size. Ask
  the opened file.
- A registry watch also signals when the watched key is closed or the thread that asked for it ends. Windows writes the Win+R
  list in two steps, so it is read only after it has rested.
- A tool that copies and ends is gone a moment later, so the copying program is looked up before the content is read. That can
  take Windows 50 ms, in which the next copy replaces the first one unread. Hence the last program is remembered.
- An injected Ctrl stays down until the other window has taken the V, and the user's own keys wait meanwhile. Released
  earlier, the window reads a plain "v".
- Every window station has its own clipboard and its own numbers for registered formats. A program started in a new one shows
  nothing and reaches no key, tray or Explorer, so even a release build can be tried there unseen. Without Explorer,
  `AppWindow.IsShownInSwitchers` throws `NotImplementedException`.
- A program started without the shell inherits its starter's handles: `bclip status | grep …` then waits for the app to end.
- `THREAD_MODE_BACKGROUND_BEGIN` makes work about five times slower on a busy PC.
- A sent message overtakes the posted ones. To wait until a window has handled what was posted to it, post one more.
- A window owned by a cloaked window is cloaked too. `PrintWindow` draws cloaked windows.
- A cloaked window still gets its taskbar button, and every started window program the busy pointer. Only a desktop of its own
  (`dev/unseen.cs`) keeps a program out of the user's sight; WinUI draws there, and `PrintWindow` takes pictures of it.
- While the monitor is off, Windows draws no window at all. `dev/ui.ps1` then lets the app draw its content into pictures, in
  which menus, boxes, tips and title bars are missing.

## WinUI

- `TextBox.TextChanged` comes some time after `Text` has changed. What acts on the list right after typing (Enter, Delete)
  waits for `PanelView.SettleAsync`, or it hits an item of the old list.
- `Application.Current.Resources["…Brush"]` in code is the brush of Windows' theme, not of the app's. Use a style whose
  setter has `{ThemeResource}`.
- A row that is not laid out cannot be scrolled to: `UpdateLayout()` first.
- `AppWindow.ResizeClient` adds the height of a title bar, also to a window that has none.
- A row whose content is collapsed still takes its `RowSpacing`. What adds up heights itself has to count every row
  (`ViewerView.Measure`).
- `ContentDialog.ShowAsync` never ends when its window is closed: whatever it holds stays (`SettingsPage.ShowAsync`).
- A `DispatcherQueueTimer` whose `Tick` reaches back to its owner keeps a closed window or a left page in memory for good. What
  comes and goes waits with `Task.Delay` and a counter instead (`FloatWindow.TellAsync`).
- No `x:Bind` in a `Window`: it starts at the window's first activation, and the panel is shown without one.
- Behind a cloaked window lies nothing: in the pictures of `dev/ui.ps1` the translucent panel is mixed with black, so that the
  light theme looks grayer there than on a screen.
- One C# error makes the markup compiler report every type of the app as unknown. Look for `error CS`.

## SQLite

- `auto_vacuum` counts only when set before the first table; `journal_mode` and `incremental_vacuum` only outside a
  transaction.
- An exception inside a registered SQL function arrives as a mere message: `ClipStore.Search` keeps it aside and throws it again.
- Pooled connections keep the file open. After a failed opening the pool has to be cleared, or the folder cannot be renamed.

## Everything

- Until its index is loaded it answers only that question. It takes one query per reply window; a second one silently
  cancels the first. It writes its run history to disk only when it closes or is asked to.

## .NET and tests

- `dotnet test -v q` reports zero tests.
- A build without analyzers counts as up to date for one with them, hence `check.ps1 -Full` builds the other configuration.
- Built by its project alone, the app compiles its libraries again for x64, and the next build of the solution compiles all of
  it once more.
- Two `Uri`s that differ only behind the `#` are equal. Compare their `OriginalString`.
- Code runs a hundred times slower the first time in a test build (.NET compiles it then): let it run once before a test that
  depends on time.
- Two runs of the Windows tests at once fight for the same shortcuts, and one fails.
