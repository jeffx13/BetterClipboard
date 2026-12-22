---
name: upstream
description: Goes through what the original project, Nucs/BetterClipboard, has changed since the last time. Bugs that this app shares are fixed here, features worth having are proposed. Use it when asked about upstream, its updates or a new version of it.
---

# What upstream changed

This app goes its own way. No code is merged from upstream: each change there is judged, and what is worth having is written anew
in this code. Read `CLAUDE.md` first if it is not loaded.

## 1. Find what is new

```sh
git remote add upstream https://github.com/Nucs/BetterClipboard   # only in a new clone
git fetch --no-tags --prune upstream                              # its version tags have the names of ours
git log --reverse --date=short --format='%h %ad %s' --remotes=upstream --not main
```

No line: say so and stop. Known work that was rebased or squashed shows up again; what really changed is then
`git diff SEEN upstream/BRANCH`, with SEEN from `git log -1 --merges -i --grep=upstream --format=%h^2 main`.

## 2. Judge every change

The commit's message names most corrections, its diff (`git show HASH`) the rest: they also sit inside features and inside things
this app does not have. What counts is what the code does, not what it was written for. An issue it names explains more
(`gh issue view N -R Nucs/BetterClipboard`).

For every correction, find the code that does this job here. Look for what it does: names and files differ. Then it is one of these:

- **Not here**: note what you searched for. Gone on purpose are the updater, the Microsoft Store, Chocolatey, the installer, the
  reports to the author, the website and the switches for what cards show.
- **Right already**: note the file and line that prevents the bug.
- **The same bug, or another one beside it**: first a test or a scenario (`dev/ui`) that fails, then the fix, at the cause and in
  the way this code is built. A scenario also settles what reading cannot. Where nothing can show it (real keys, sleep, other
  programs), the lines have to prove it.

For every **feature**: what would the owner gain, and what does it cost in code, settings and room in the panel? Propose it if it is
worth that; build nothing before the owner's yes. What was proposed before is in `git log --merges -i --grep=upstream main` and
is not proposed again unless it has changed.

## 3. Put the fixes into main

1. `pwsh dev/check.ps1 WORD` after each fix, `pwsh dev/check.ps1 -Full` once at the end. Look at the pictures of changed screens.
2. When everything passes, commit to `main`, one commit per bug: what went wrong for the user, and upstream's commit. Changes in
   the folder that are not yours stay out of it.
3. Mark all of it as seen, with a line for each change in the message: fixed, right already, not here or proposed. This commit
   changes no file; the next look starts after it.

```sh
git merge -s ours --no-ff -m "Upstream seen up to HASH" -m "LINES" $(git for-each-ref --format='%(refname)' refs/remotes/upstream)
```

Nothing is pushed or released.

## 4. Report

What was fixed, as the owner would have noticed it. Which features are worth having, each with a recommendation. How many changes
were right already or do not exist here. Then ask which features to build, and whether to push and release.
