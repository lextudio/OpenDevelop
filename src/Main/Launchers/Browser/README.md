# The browser launcher

Runs the IDE in a web page (WebAssembly, Chrome and Edge). It comes into the repository in parts and is not complete yet; it is
not part of the solution, of `build.ps1` or of CI.

## Runtime

In a browser's .NET every member of `ProcessStartInfo`, `Process`, `FileVersionInfo` and `FileSystemWatcher` throws, also those
that only hold data, and so do the events of a watcher. The IDE and MSBuild use them before they reach a service that the launcher
replaces. `Runtime` has small sources of these three assemblies:

| Assembly | What works | What does not |
|---|---|---|
| `System.Diagnostics.Process` | `ProcessStartInfo`; the page as the current process | a start fails with "not found" (`Win32Exception` 2); there are no other processes |
| `System.Diagnostics.FileVersionInfo` | the version and texts of a managed assembly, from its attributes | other files have none |
| `System.IO.FileSystem.Watcher` | the events' data | a watcher never reports; the IDE asks the launcher's `IFileWatcherSource` |

Programs, terminals and file changes come from the launcher's services, not from here.

Build one with `dotnet build Runtime/<folder> -c Release`; all go to `Runtime/bin`. The page, a later part, uses them in place of
the files of the same name in the runtime pack. They have its assembly version but no public key;
the runtime of a browser accepted that when the page was tried.
