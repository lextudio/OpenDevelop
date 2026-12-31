# Git Workbench

`src/AddIns/VersionControl/GitAddIn` has two views of one Git repository: **Git Workbench**, a document tab with the commit
graph and the work one does from there (branches, tags, stashes, merges), and **Git Changes**, a tool window that stages and
commits. VS Code's Git Graph is the model for the graph; its code is not used here.

The graph opens with View > Git Workbench, or from an item in the Solution Explorer. Git Changes docks on the right by default
and works without the graph; it is in the View menu too. The Git menu of the Solution Explorer leads to them: Commit opens Git
Changes, Diff the side-by-side changes of a file. Log still writes to the output.

**A host that cannot start processes**, such as the web version and the one for the iPad, brings a git of its own and says with
`GitStatusService.IsGitComplete` that it has the commands of the two views. Where it does not, `Git.IsComplete` is false: Commit, Diff
and Log write to the output as they always did, and the two views say that they do not work.

## What it does

- **Graph**: branches, remote branches, tags, stash entries and the uncommitted changes, a number of commits at a time;
  one branch or all, with or without the remote ones; find by message, author, branch, tag or hash among the loaded commits.
- **Details**: a selected commit with its files; two selected commits are compared. A double-click shows a file's changes.
- **One badge for a branch and its remotes**: a remote branch on the same commit as the local branch that follows it, or that
  has its name, is a part of that badge ("main | origin"), with a menu of its own. Once they differ, each has its badge.
- **Tags tell whether they are pushed**: "v1.0 | origin" is on origin, "v1.0 | ↑" on no remote, "v1.0 | origin ≠" on another
  commit there, and "v1.0" alone is not known. The tooltip and the details of the commit say it in words.
- **Tags on a remote**: pushing a branch offers the tags on its commits that the remote lacks, by name and not by default, since
  a tag may start a release. A tag can be pushed alone, replace one that is on another commit there, and be deleted here, on
  the remote or both.
- **Changes of a file**, in a tab: the whole file before and after, side by side, with the language's colors, what differs inside
  a line, and previous and next change. Changes that are not committed can be staged, unstaged and discarded by the block, with
  the buttons between the sides, or by the selected lines, with the menu. The tab follows the file.
- **Merging a file in conflict**, in a tab: the two sides at the top, compared with each other, and the result below, which is
  the file itself with the markers that git wrote. Each conflict has Left, Right and Both beside it, and the text can be
  edited. Rows that git merged by itself are gray in the sides. Mark as Resolved, possible when no conflict is left, saves and
  stages the file. "Use One Side…" takes a whole file or several; that is also the way for a file that one side deleted, for a
  picture and for text that is not UTF-8. The sides have their names, since git's "ours" and "theirs" are swapped in a rebase.
- **Commit menu**: create a branch or tag, check out, cherry-pick, revert, merge, rebase, reset, copy.
- **Branch, tag and stash menus**: check out, merge, rebase, push, rename, delete; apply, pop, drop.
- **Git Changes**: the commit message, amend, and the staged and unstaged files, each to stage, unstage or discard; fetch,
  pull, push and stash. The graph lists the uncommitted files too, but only to look at.
- **Create Git Repository**, a button in Git Changes when the open solution is in no repository: `git init` in its folder, with
  the branch name git is configured for, and a .gitignore if there is none: that of `dotnet new gitignore`, run with the SDK chosen in the
  options (`SdkIgnoreFile`). New Item's template engine is not used, since it takes the templates of .NET 10 where it can. When
  the SDK cannot give the file, the repository is made without one and the pad says why. Nothing is committed, and when
  git fails, nothing is left behind.
- **After a commit** Git Changes shows its short hash and subject until the next command.
- **Without a remote** fetch, pull and push are gray, and their tooltip says why.
- **Tool bar**: fetch, pull and push (with the number of commits that wait), new branch, stash, refresh, the branch filter
  and the remote branches; find is on its right. The most used come first, since what does not fit goes into the overflow.
- **Buttons in place**: a selected commit has copy, new branch, cherry-pick and revert beside its title; the lists in Git
  Changes have stage, unstage and discard in their headers and in the row under the pointer.
- **Narrow windows** hide the hash, then the author, then the date, before the description gets too short.
- A merge, rebase, cherry-pick or revert that stopped at a conflict opens Git Changes, which has a bar with Continue and Abort.
- **Submodules** are in the list of repositories, which shows only when there is more than one.

Whatever loses work, or changes a remote, asks first.

## Structure

| Part | Role |
|---|---|
| `Src/Repositories/` | Independent of the IDE's windows and of WPF, and compiled into the unit tests: `GitExecutable` finds git, `GitRunner` starts it, `GitParser` reads its output, `GitRepository` has one method per operation, `GraphLayout` gives the commits their columns, `RefGroup` puts branches, tags and remotes into badges, `FileDiff` reads a diff and writes the patch for a part of it, `MarkedConflict` finds and resolves the conflicts in a text. |
| `Src/Workbench/RepositoryWatcher.cs` | Watches HEAD, the index and the refs, so a change made in a terminal appears by itself. |
| `Src/Workbench/RepositorySession.cs` | The one repository both views show: finds, loads and follows it, and runs one command at a time. `RepositorySession.Actions.cs` has the commands and what they ask, `RepositorySession.Tags.cs` asks the remotes for their tags. |
| `Src/Workbench/ChangesToolWindow.cs` | The Git Changes tool window; its content is `Views/ChangesView`. |
| `Src/Workbench/Views/` | The WPF views. `WorkbenchView` is the graph, `ChangesView` the changes, `DiffView` a file's changes and `MergeView` a file in conflict, both with a pair of `DiffPane`s, `SessionBars` the messages in both. |
| `Src/Commands.cs`, `Src/AddInOptions.cs` | The commands, and the settings (path to git, commits to load at a time, asking for tags) under Tools > Options > Git. |
| `Src/OverlayIconManager.cs` | The marks on the files in the Solution Explorer; the session asks it to look again after a change. |

The extension runs in the IDE's process because the graph is a WPF control in a document tab.

## Decisions

- **The user's git, not a library.** Credentials, hooks, signing, filters and configuration then work as in a terminal.
  Output is read only in formats made for programs, separated by NUL.
- **Looking is safe, changing needs trust.** A repository's configuration can name programs that git runs. Commands that only
  read switch off the file system monitor, external diff tools, text converters and signature checks. Commands that change
  something run hooks and filters, so they need a trusted folder (Tools > Workspace Trust).
- **git never waits for an answer** that nobody can see: terminal prompts are off, and the editor is a command that accepts
  the proposed message. A credential helper with its own window works.
- **git's words are shown** when it refuses; the add-in does not guess what went wrong.
- **The remotes are asked for their tags** (`git ls-remote --tags`), because git keeps no record of which are pushed. That is
  done when a repository is opened (a setting turns it off), after fetch, pull, push and a new tag, and with Refresh; only in a
  trusted folder, in the background, and without ever asking for a password. A remote that does not answer leaves what it said
  before, or "not known", which is never shown as "not pushed".
- **A part of a file is staged with a patch** (`git apply --cached`), which git refuses if the file is no longer as shown. The
  patch is made from the rows, so one line of a block goes where it is shown. A file that is not UTF-8 is shown, but staged only
  as a whole: the patch would not have the same bytes.
- **The text with the markers is the state of a merge.** The conflicts are found in it again after each edit. So a half-merged file
  can be saved, undone, edited elsewhere and opened again, and what the user did before opening it stays. The tab is a view
  of the file like an editor, so the IDE saves it and asks before it is closed.
- **Staging a file that still has markers asks first**, since git takes any staged file for resolved.
- **Both sides have a line for each row**, empty where the other side has more. So they scroll by the row; copying leaves the
  empty lines out.
- **One session, two views.** A choice of repository, a commit or a refresh in one view shows in the other. The session
  works only while one of them is visible.
- **A message is in one place**: an error in the view where the user caused it, a stopped merge in Git Changes, or in the graph
  while that window is hidden.
- **One change at a time.** Fetch, pull and push can be cancelled, as can everything else that takes long.
- **The graph is laid out in one pass** from the newest commit down. A commit's first parent keeps its column and color, so a
  branch stays a straight line.
- **Icons are the IDE's own** (`KnownMonikers.*`), which follow the theme. In a `DataTemplate` they are bound, not written
  down: WPF freezes what a template holds, and the icon is shared with the whole IDE.
- **A refresh that finds nothing new leaves the view alone**, so the list does not jump.

## Large repositories

Measured on an Apple M1 Pro with a Debug build, in a repository of 77,000 commits, 16,000 files and 1,600 refs:

- **Loading** takes about 0.4 s, for 300 commits or for 10,000. git does nearly all of it; laying out 10,000 commits takes
  15 ms. `git status` is the slowest part (0.7 s in this repository, which has submodules), so the commits are read beside it.
  Without a commit graph file `git log` alone takes 0.6 s; `git maintenance` or `git commit-graph write` makes one.
- **Scrolling** a few rows at a time takes 3 to 4 ms per frame, whole pages 14 to 28 ms, whatever the number of commits loaded.
- **The lists must recycle their rows** (`VirtualizingPanel.VirtualizationMode="Recycling"`). In the standard mode the rows that
  scrolled away stay until the IDE is idle: hundreds pile up, frames take over 100 ms, and once the renderer waited forever for
  a Metal command buffer (`ExecuteMaskRenderPasses`), which stops the IDE.

## Limits

- Files of the working tree are not watched: an edit appears when a view is shown again, after an action, or with Refresh.
- Find looks only at the loaded commits.
- No interactive rebase, no avatars. The common ancestor of a conflict is not shown, unless git is set to write it (`merge.conflictStyle`).
- A tag that someone pushes or deletes elsewhere, or from a terminal, shows after Refresh or the next fetch. A tag that is only
  on a remote is not shown until it is fetched.
- Remotes are not added or edited here.
- Verified on macOS ARM64 only.

## Tests

- `tests/OpenDevelop.Base.Tests/Git`: the graph layout, the diffs, the conflicts, and every git operation on temporary repositories.
- `tests/OpenDevelop.IntegrationTests/GitWorkbenchTests.cs`: the views in the IDE. Graph, details, changes, comparison, a commit
  in Git Changes, a conflict made outside the IDE, the merge editor, pushed and unpushed tags, the commands of the Solution Explorer, and the
  refusal in a folder that is not trusted.

## Texts

Every text a user sees comes from the entries `AddIns.Git.*` of `data/resources/StringResources.resx`, through `Texts.L` in code
and `core:Localize` in XAML. A new one goes into that file and `translations/xliff` (see `translations.md`). Without the IDE, as in the unit tests, `Texts.L` returns the key and
its values.
