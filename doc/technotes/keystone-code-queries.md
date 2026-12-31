# Code queries in Keystone, and Keystone in T4 templates (draft for 6.1)

Status: draft for discussion, 2026-12-31. Nothing here is built, and no name is final. New public API needs a decision first.

## Why

A T4 template in Visual Studio can reach the IDE through `EnvDTE`. OpenDevelop has only a part of `EnvDTE`: a compatibility layer
from SharpDevelop inside the NuGet add-in, for the scripts of the Package Manager Console (see [nuget.md](nuget.md)). Templates run in
another process and cannot reach it. Keystone (`OpenDevelop.Extensibility`) covers most of the same ground, but two things are missing:

1. A template cannot reach it, although it already runs in the add-in host process, where the T4 extension has a connection.
2. Keystone has no way to read the code of a project. `EnvDTE`'s `CodeModel` gives a tree of types, members and attributes, and
   "read every class with this attribute, write code for it" is a typical use of such templates.

| | EnvDTE | Keystone today |
|---|---|---|
| Solution, projects, files, properties, configurations | yes | yes (`QueryProjectsAsync`, `GetProjectConfigurationAsync`, ...) |
| Change a project, build | yes | yes (`UpdateAsync`, `BuildAsync`) |
| Types, members, attributes | yes (`CodeModel`) | no |
| Operating systems | Windows | all three |

## Step 1: templates reach Keystone

The T4 host answers `IServiceProvider.GetService(typeof(OpenDevelopExtensibility))` with the extension's own entry object. This
is the way templates get `DTE` in Visual Studio, so it is familiar:

```
<#@ template language="C#" hostspecific="true" #>
<#@ assembly name="OpenDevelop.Extensibility" #>
<# var ide = (OpenDevelopExtensibility)((IServiceProvider)Host).GetService(typeof(OpenDevelopExtensibility)); #>
```

- No new public API: only the T4 extension changes.
- A template is synchronous and Keystone is async only. The template runs on a background thread, so blocking on a call does not
  block the IDE's main thread. A small helper in the T4 extension would hide `GetAwaiter().GetResult()`.
- Such a template works only in OpenDevelop, not in Visual Studio or on a command line. The manual has to say so.
- To check first: the template's code must get the same loaded `OpenDevelop.Extensibility` as the extension, or the cast fails.

## Step 2: code queries

### What is not proposed

- **Extending the `EnvDTE` layer.** It lives in the IDE process, wraps the old type system (`ICSharpCode.TypeSystem`) instead of
  Roslyn, and its shape is Visual Studio's of 2010. It stays for package scripts and gets no new uses.
- **Handing out Roslyn objects.** `Compilation` and `ISymbol` cannot cross a process boundary, and Roslyn, the IDE and the
  extensions are separate processes. It would also tie every extension to one Roslyn version.
- **Passing LSP requests on.** Standard document symbols carry a name, a kind and a position, but no attributes, base types or
  resolved types. That is too little to generate code from.

### Proposal

Keystone's own read-only snapshots, asked for with a filter. The IDE's Roslyn host runs the query and only the result crosses.

```csharp
var types = await Extensibility.Workspaces().QueryTypesAsync(new CodeQuery(projectPath) {
    WithAttribute = "System.ComponentModel.DataAnnotations.Schema.TableAttribute",
    Kinds = [CodeTypeKind.Class, CodeTypeKind.Record],
    Include = CodeDetails.Members | CodeDetails.Attributes,
}, cancellationToken);
```

| Snapshot | Holds |
|---|---|
| Type | name, namespace, full name, kind, access, modifiers, type parameters, base type, interfaces, attributes, members, containing type, locations |
| Member | name, kind, access, modifiers, type, parameters, attributes, locations |
| Type reference | full name, display text in the project's language, nullability, type arguments, array rank |
| Attribute | full name of its class, constructor arguments, named arguments |

Rules:

- **A filter is data, not a lambda.** Project queries send a small snapshot and filter in the extension. The types of a large
  project are too many for that, so the filter has to run beside Roslyn.
- **Names are full metadata names**, so a query does not depend on the `using` lines of a file.
- **Constants only.** Attribute arguments are the values C# and VB allow there; a `typeof` becomes a type reference.
- **Locations are workspace paths** ([keystone-remoting.md](keystone-remoting.md)), so nothing changes when the workspace is on
  another machine.
- **Read only.** Changing code goes through `EditorExtensibility.EditAsync`, as today.
- **One target framework per query**, the active one unless the query names another.

### Languages

C# and VB first; both come from Roslyn. F# and other languages could later answer with names, kinds and positions from their
language server. A result must then say which details are missing, so that "no attributes" is not confused with "unknown".

### Who else gains

Documentation generators, rule checkers and code generators written as extensions. None of them can read types today without
bringing their own Roslyn and loading the project a second time.

## Open questions

1. **A template's own output.** The query sees the file the template wrote last time, so a template could feed on itself.
   Proposal: leave out files generated from the template that asks, and mark other generated code.
2. **Unsaved text.** Answer from the editor's text, or from the saved files? Proposal: the editor's text, as completion does.
3. **A project still loading.** Wait, with the caller's cancellation, or answer at once that it is not ready? Proposal: wait.
4. **Code that does not compile.** Often the generated file is what is missing. Return what is known and mark unresolved types.
5. **Referenced assemblies.** Source types only at first, or types from metadata too? Proposal: source types only.
6. **Restricted Mode.** What a template and a query may do in a folder the user does not trust must be settled before step 1.
7. **Size.** A limit or pages for a query that matches thousands of types.
8. **Stability.** VisualStudio.Extensibility has no counterpart we know of, so it would start experimental (`ODEXT003`).

## Order of work

1. Check the open point of step 1, then build step 1.
2. Agree on the snapshots and the answers to the questions above.
3. Build the C# and VB query with tests for attributes, generics, nested and partial types, records and broken code.
4. Use it in one sample template and write the manual page.

Also on the T4 list for 6.1, independent of the above: transforming templates in a command line build, and passing parameters to a
template. Mono.TextTemplating has MSBuild targets and a command line tool for both.
