# The decompiler

`src/AddIns/DisplayBindings/AssemblyProjects` opens an assembly as a project to read, one C# file per type, beside the open solution or without
one. It is to replace ILSpyAddIn, the hosted interface of ILSpy ([ilspy.md](ilspy.md)), once it has all functions of that one. Of ILSpy it uses the
engine only, `ICSharpCode.Decompiler`. The product OpenDecompile is the host with this add-in ([keystone-shell.md](keystone-shell.md)).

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
- **ILSpy's tree.** The IDE has no Assemblies pane: the open assemblies are in the Projects pad, with ILSpy's nodes (metadata, references,
  resources) below them (`DecompilerNodeProvider`). ILSpy's `AssemblyTreeModel` stays as the model behind those nodes, the search and the
  analyzers. `OpenAssembliesInILSpy` keeps its list together with the pad: choosing another assembly list closes the open assemblies and opens
  those of the list. A `.pdb` or `.wasm` file is a project without C# files. Search and Analyze come when a command asks for them, or with the layout
  ILSpy. Only the standalone decompiler (`IlSpyMainMenus.Shown`) still has the pane.
- **Marking.** The host marks the tab of a decompiled file (`DecompiledDocument`) and refuses to change it. The file itself starts with a header
  (`FileHeader`).

## Rules

- An assembly or package is untrusted input. Names of files and folders made from it go through `SafePaths`.
- The core files (cache, decompiling, positions) know no solution and no user interface; the debugger's symbols (`Debugging`) are made with them.
- Local variables have their names from the PDB in or beside the assembly, or from the one selected in its menu (`AssemblySymbols`). Other symbols give
  another folder, whose `.in-use` names a selected PDB, so that the debugger decompiles with the same one.
- The host's process must not load Roslyn for it, or OpenDecompile, which does not ship it there, breaks.

## Not there yet, or left out

Every function of ILSpyAddIn is to be kept. Its files stay in their folder, are linked into `AssemblyProjects.csproj` and are
connected step by step, as they are; improvements come after
that. Missing in the IDE, though ILSpy's code for it is here:

- Copying the full name of a symbol, and searching Microsoft's documentation for it, from a decompiled file. ILSpy's nodes have both entries.
- Extracting the entries of a single-file bundle, which has no node in the Projects pad.
- Saving several assemblies as one solution, and decompiling several members into one document.
- Setting the target framework an assembly's references are searched for.
- Most switches of the engine and ILSpy's display settings. Tools > Options > Decompiler has the C# version and the switches in
  `DecompilerOptions.Switches`, which hold for ILSpy's documents too; the rest keeps the values in `ILSpy.xml`.
- Opening from the global assembly cache (Windows) and from a running process.

CodeLens shows no counts in decompiled files: `OpenLensRenderer` asks for them only in projects of the solution. ILAst and the pane Debug Steps
exist in Debug builds only, as in ILSpy.

## Tests

`OpenDevelop.Base.Tests` (`AssemblyProjectsTests`, `ProjectExportTests`, `DecompilerChoicesTests`, `FileHeaderTests` and others),
`AddInTests.OpenAssembly_ShowsItAsAProjectWhoseCodeCanBeRead` and `DebuggerFeatureIntegrationTests` in the IDE, and the packaged-app checks.
Actions for DevFlow: `od.assembly-project.*`.
