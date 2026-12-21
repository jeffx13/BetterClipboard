# Development notes for this fork

This is [BetterClipboard](https://github.com/Nucs/BetterClipboard) plus pinyin search, floating clips, *Paste as* text
transforms, text from pictures, *Always trim*, buttons on the selected card, selecting several cards, a page for the
panel's keys, and export and import of pinned cards. Upstream's README and `docs\` describe the rest.

- **Build and test** with the .NET 10 SDK: `dotnet build BetterClipboard.sln`, `dotnet test --solution BetterClipboard.sln`.
- **Upstream's rules** are in `CLAUDE.md` (2 MB), which agent sessions here don't load (`claudeMdExcludes` in the user's
  Claude settings). Search it for the section a code comment cites, `rg -n "§2.60" CLAUDE.md`, or for the area you change.
- **Run the app on throwaway data:** set `BETTERCLIPBOARD_DATA_DIR` to a scratch folder first; never use the real history.
- **Branches:** work lands on `main` as one commit, and its branch is deleted. `ci.yml` builds, tests and packages every
  push to `main`.
- **Versions** are upstream's, unchanged: its 0.2.15 with this fork's changes is `v0.2.15` here too. To release, delete
  `docs/release-notes/<version>` (translations of upstream's notes; the release stops when they don't match its own),
  tag `main` with `git tag -a -f v0.2.15 -F notes.md` and push the tag. The Store and Chocolatey steps need keys this
  repository doesn't have, so they only warn.
- **Updates** of the installed copy come from Scoop (pc-setup's `bucket\betterclipboard.json`), with the app's own update
  check off. A new build of the same version needs its hash updated there and `scoop update -f betterclipboard`.
  `UpdateSource.Repository` stays `Nucs/BetterClipboard`: upstream's tests build their URLs from it.
- **Merging upstream** happens when the user asks: `pwsh dev/merge-upstream.ps1` merges upstream's newest release into the
  current branch, then builds and runs the tests.
