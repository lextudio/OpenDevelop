# The decompiler

`src/AddIns/DisplayBindings/AssemblyProjects` opens an assembly as a project to read, one C# file per type, beside the open solution or without
one. It replaced ILSpyAddIn, the hosted interface of ILSpy, on 2026-12-24 ([ilspy.md](ilspy.md) describes that one). Of ILSpy it uses the engine
only, `ICSharpCode.Decompiler`. The product OpenDecompile is the host with this add-in ([keystone-shell.md](keystone-shell.md)).

## How it works

- **Files on disk.** `DecompiledCache` keeps one folder per content of an assembly and per decompiler option, in the user's cache folder
  (`OpenDevelop/Decompiled`), and trims the folders that nobody uses. `DecompiledAssembly` writes the files in parallel; a file that is opened
  comes first. The debugger's symbols ([decompiled-debugging.md](decompiled-debugging.md)) point at the same files, so a stop, a breakpoint and
  the reader share one document.
- **A project for the language service.** `OpenAssemblies` puts each assembly into the Projects pad as a read-only project
  (`ReadOnlyProjects` in Base) with a snapshot of its files and references. Go To Definition, Find References, symbol search and completion are
  the ordinary ones of the C# language service, also between the user's code and an opened assembly.
- **Where it is entered.** File > Open > Assembly, a package (`OpenPackage`), the Modules window, a stack frame without source and Go To Definition
  on a symbol without source (`DecompiledCodeNavigator`). `RememberedAssemblies` opens those of the last session again.
- **Marking.** The host marks the tab of a decompiled file (`DecompiledDocument`) and refuses to change it. The file itself starts with a header
  (`FileHeader`).

## Rules

- An assembly or package is untrusted input. Names of files and folders made from it go through `SafePaths`.
- The core files (cache, decompiling, positions) know no solution and no user interface: `DecompiledSymbols.csproj` compiles them too. A new core
  file has to be added there.
- The host's process must not load Roslyn for it, or OpenDecompile, which does not ship it there, breaks.

## Not there yet, or left out

Of ILSpy's interface these are planned: opening the assemblies of a running process, metadata tables, resources and BAML, packages from a feed,
comparing assemblies, writing a PDB, derived types and overrides. The old code is in the history, last in `af5859ac12`. Named lists of
assemblies, ILSpy's panes and its window layout are left out.

## Tests

`OpenDevelop.Base.Tests` (`AssemblyProjectsTests`, `ProjectExportTests`, `DecompilerChoicesTests`, `FileHeaderTests` and others),
`AddInTests.OpenAssembly_ShowsItAsAProjectWhoseCodeCanBeRead` and `DebuggerFeatureIntegrationTests` in the IDE, and the packaged-app checks.
Actions for DevFlow: `od.assembly-project.*`.
