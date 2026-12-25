#nullable enable
using System;
using System.IO;
using System.Reflection.Metadata.Ecma335;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using ICSharpCode.ILSpy;
using ICSharpCode.ILSpyX;
using ICSharpCode.ILSpyX.FileLoaders;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;

namespace ICSharpCode.ILSpyAddIn
{
	/// <summary>What the commands on decompiled files are about, as ILSpy's panes know it.</summary>
	static class DecompiledEntity
	{
		/// <summary>Calls <paramref name="use"/> on the main thread with the symbol at the caret; not at all when there is none.</summary>
		public static async Task UseAtCaretAsync(Action<LoadedAssembly, IEntity> use, CancellationToken cancellationToken)
		{
			if (await DecompiledSourceNavigation.FindSymbolAtCaretAsync(cancellationToken).ConfigureAwait(false) is not { } symbol)
				return;
			await UseAssemblyAsync(symbol.AssemblyFile, (assembly, file) => {
				// As ILSpy's own nodes resolve their members.
				if (file.GetTypeSystemWithCurrentOptionsOrNull(IlSpyWorkspaceHost.SettingsService, IlSpyWorkspaceHost.AssemblyTreeModel.CurrentLanguageVersion)?.MainModule is MetadataModule module
					&& Resolve(module, symbol.MetadataToken) is { } entity)
					use(assembly, entity);
			}).ConfigureAwait(false);
		}

		/// <summary>Calls <paramref name="use"/> on the main thread with the assembly in ILSpy's list; not at all when it cannot be read.</summary>
		public static Task UseAssemblyAsync(string assemblyFile, Action<LoadedAssembly, MetadataFile> use) => UseAsync(assemblyFile, (assembly, result) => {
			if (result.MetadataFile is { } file)
				use(assembly, file);
		});

		/// <summary>The same for a program with its assemblies in one file.</summary>
		public static Task UseBundleAsync(string file, Action<LoadedAssembly> use) => UseAsync(file, (assembly, result) => {
			if (result.Package != null)
				use(assembly);
		});

		static async Task UseAsync(string assemblyFile, Action<LoadedAssembly, LoadResult> use)
		{
			if (!File.Exists(assemblyFile))
				return;
			await SD.MainThread.InvokeAsync(async () => {
				IlSpyWorkspaceHost.EnsureInitialized();
				// Auto-loaded: ILSpy's saved list of assemblies stays as the user left it.
				var assembly = IlSpyWorkspaceHost.AssemblyTreeModel.AssemblyList.OpenAssembly(assemblyFile, isAutoLoaded: true);
				use(assembly, await assembly.GetLoadResultAsync());
			}).Unwrap().ConfigureAwait(false);
		}

		// The assembly's file may have changed since it was decompiled.
		static IEntity? Resolve(MetadataModule module, int token)
		{
			var handle = MetadataTokens.EntityHandle(token);
			return MetadataTokens.TryGetTableIndex(handle.Kind, out var table)
				&& MetadataTokens.GetRowNumber(handle) <= module.MetadataFile.Metadata.GetTableRowCount(table) ? module.ResolveEntity(handle) : null;
		}
	}
}
