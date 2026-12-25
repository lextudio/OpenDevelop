#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using ICSharpCode.ILSpy.AssemblyTree;
using ICSharpCode.ILSpyX;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

using OpenDevelop.AssemblyProjects;

namespace ICSharpCode.ILSpyAddIn
{
	/// <summary>
	/// Keeps ILSpy's assembly list, which its search, analyzers and nodes work on, together with the assemblies open in the Projects
	/// pad: what is opened or closed there is added or removed here, and another list chosen on the toolbar opens its assemblies there.
	/// Main thread only.
	/// </summary>
	static class OpenAssembliesInILSpy
	{
		static AssemblyTreeModel model = null!;
		static AssemblyList list = null!;
		static AssemblyList? closingFor;
		static readonly Dictionary<ReadOnlyProject, LoadedAssembly> loaded = new();

		internal static void Connect(AssemblyTreeModel treeModel)
		{
			model = treeModel;
			list = model.AssemblyList;
			ReadOnlyProjects.Changed += (_, _) => SD.MainThread.InvokeAsyncAndForget(Update);
			model.PropertyChanged += (_, e) => {
				if (e.PropertyName == nameof(AssemblyTreeModel.Root) && model.AssemblyList != list)
					ListShown();
			};
			Update();
		}

		static void ListShown()
		{
			bool reloaded = model.AssemblyList.ListName == list.ListName;
			list = model.AssemblyList;
			loaded.Clear(); // of the list before, which keeps its assemblies
			if (reloaded || IlSpyMainMenus.Shown) {
				Update();
				ReadOnlyProjects.NotifyNodesChanged(); // ILSpy made its tree again, for another API visibility for example
			} else
				OpenListAsync(list).FireAndForget();
		}

		static async Task OpenListAsync(AssemblyList chosen)
		{
			var files = chosen.GetAssemblies().Where(assembly => !assembly.IsAutoLoaded).Select(assembly => assembly.FileName).ToArray();
			closingFor = chosen;
			try {
				await OpenAssemblies.CloseOthersAsync(files);
			} finally {
				if (closingFor == chosen)
					closingFor = null;
			}
			if (list != chosen)
				return; // yet another one was chosen meanwhile
			Update();
			ReadOnlyProjects.NotifyNodesChanged(); // of the assemblies that are in both lists
			await OpenAssemblies.OpenListAsync(files);
		}

		/// <summary>Adds to ILSpy's list what was opened in the Projects pad since the last time, and removes what was closed.</summary>
		internal static void Update()
		{
			if (closingFor != null)
				return; // the assemblies of the list before are not for this one
			var open = ReadOnlyProjects.Items;
			foreach (var (project, assembly) in loaded.Where(pair => !open.Contains(pair.Key)).ToArray()) {
				loaded.Remove(project);
				list.Unload(assembly);
			}
			foreach (var project in open)
				if (!loaded.ContainsKey(project) && project.DecompiledFrom?.AssemblyFile is { } file) {
					// Auto-loaded: not saved with the list, as the user did not open it.
					var assembly = loaded[project] = list.OpenAssembly(file, isAutoLoaded: !OpenAssemblies.IsRemembered(project));
					// Before ILSpy looks for its references.
					assembly.TargetFrameworkIdOverride = TargetFrameworks.Selected(file);
				}
		}
	}
}
