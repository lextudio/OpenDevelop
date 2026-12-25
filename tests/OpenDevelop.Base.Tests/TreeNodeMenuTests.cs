using System.IO;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.ILSpy;
using ICSharpCode.ILSpy.AssemblyTree;
using ICSharpCode.ILSpy.Properties;
using ICSharpCode.ILSpy.TreeNodes;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.ILSpyX;
using ICSharpCode.ILSpyX.TreeView;
using ICSharpCode.SharpDevelop;
using OpenDevelop.AssemblyProjects;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The context menus of the decompiler's tree nodes, without the IDE and without a mouse: the real entries, made as the
/// Projects pad makes them (DecompilerNodeProvider). An entry that throws here ends the IDE there.
/// </summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class TreeNodeMenuTests : IDisposable
{
	readonly Window window = new() { Content = new ContentControl() };

	public TreeNodeMenuTests() => ILSpyComposition.Start();

	public void Dispose()
	{
		window.Close();
		SD.TearDownForUnitTests();
	}

	/// <summary>One node of every kind that an assembly with a PDB, resources and references has.</summary>
	[UIFact]
	public async Task EveryKindOfNode_HasItsMenu()
	{
		var samples = new Dictionary<Type, SharpTreeNode>();
		Collect(await OpenAsync(typeof(ICSharpCode.Core.AddIn).Assembly.Location, typeof(TreeNodeMenuTests).Assembly.Location), samples, 0);
		Assert.All([typeof(AssemblyTreeNode), typeof(ReferenceFolderTreeNode), typeof(AssemblyReferenceTreeNode), typeof(ResourceListTreeNode), typeof(ResourceTreeNode),
			typeof(NamespaceTreeNode), typeof(TypeTreeNode), typeof(BaseTypesTreeNode), typeof(DerivedTypesTreeNode), typeof(MethodTreeNode), typeof(FieldTreeNode),
			typeof(PropertyTreeNode), typeof(EventTreeNode)], kind => Assert.Contains(kind, samples.Keys));

		foreach (var (kind, node) in samples) {
			string[] menu = Menu(node);
			string shown = $"{kind.Name} {node.Text}: {string.Join(", ", menu)}";
			Assert.True(menu.Contains(Resources.DecompileToNewPanel) && menu.Contains(Resources._SaveCode) && menu.Contains(Resources._OpenContainingFolder), shown);
			bool isMember = node is IMemberTreeNode, isAssembly = node is AssemblyTreeNode;
			Assert.True(isMember == menu.Contains(Resources.Analyze), shown);
			Assert.True(isMember == menu.Contains(Resources.Decompile), shown);
			Assert.True(isMember == menu.Contains(Resources.CopyName), shown);
			Assert.True((isMember || isAssembly) == menu.Contains(Resources.ScopeSearchToThisAssembly), shown);
			Assert.True((isMember || node is NamespaceTreeNode) == menu.Contains(Resources.ScopeSearchToThisNamespace), shown);
			Assert.True(isAssembly == menu.Contains(Resources._Remove), shown);
			Assert.True(isAssembly == menu.Contains(Resources._Reload), shown);
			Assert.True(isAssembly == menu.Contains(Resources._LoadDependencies), shown);
			Assert.True(isAssembly == menu.Contains(Resources.SetTargetFramework), shown);
			Assert.DoesNotContain(Compare, menu);
		}
	}

	[UIFact]
	public async Task SeveralNodes_HaveWhatAllOfThemCanDo()
	{
		string text = Path.Combine(Directory.CreateTempSubdirectory("od-menu-").FullName, "NoAssembly.dll");
		File.WriteAllText(text, "This is no assembly.");
		try {
			var root = await OpenAsync(typeof(ICSharpCode.Core.AddIn).Assembly.Location, typeof(TreeNodeMenuTests).Assembly.Location, text);
			SharpTreeNode[] assemblies = root.Children.ToArray();
			Assert.Equal(3, assemblies.Length);

			string[] two = Menu(assemblies[0], assemblies[1]);
			Assert.Contains(Compare, two);
			Assert.Contains(Resources._Remove, two);
			Assert.DoesNotContain(Resources.SetTargetFramework, two);
			Assert.DoesNotContain(Resources.ScopeSearchToThisAssembly, two);

			// A file that could not be read can be removed and read again, and nothing that needs its metadata is offered.
			foreach (string[] menu in new[] { Menu(assemblies[2]), Menu(assemblies[0], assemblies[2]) }) {
				Assert.Contains(Resources._Remove, menu);
				Assert.Contains(Resources._Reload, menu);
				Assert.DoesNotContain(Resources._LoadDependencies, menu);
				Assert.DoesNotContain(Resources.SetTargetFramework, menu);
				Assert.DoesNotContain(Compare, menu);
			}

			var samples = new Dictionary<Type, SharpTreeNode>();
			Collect(root, samples, 0);
			Assert.Contains(Resources.Analyze, Menu(samples[typeof(TypeTreeNode)], samples[typeof(MethodTreeNode)]));
			string[] mixed = Menu(assemblies[0], samples[typeof(TypeTreeNode)]);
			Assert.DoesNotContain(Resources.Analyze, mixed);
			Assert.DoesNotContain(Resources._Remove, mixed);
		} finally {
			Directory.Delete(Path.GetDirectoryName(text)!, true);
		}
	}

	/// <summary>A program published as a single file: the entries of its nodes, and what they write.</summary>
	[UIFact]
	public async Task FilesInAProgram_CanBeExtracted()
	{
		string folder = Directory.CreateTempSubdirectory("od-bundle-").FullName;
		try {
			string assembly = typeof(ICSharpCode.Core.AddIn).Assembly.Location, program = Path.Combine(folder, "Program"), output = Path.Combine(folder, "out");
			byte[] text = "{ }"u8.ToArray();
			SingleFileBundleWriter.Write(program, (File.ReadAllBytes(assembly), 1, "ICSharpCode.Core.dll"), (text, 4, "Program.runtimeconfig.json"), (text, 0, "Data/values.json"));
			Assert.True(SingleFileApp.IsBundle(program));
			Assert.False(SingleFileApp.IsBundle(assembly));

			var root = (await OpenAsync(program, assembly)).Children;
			SharpTreeNode bundle = root[0];
			Assert.Contains(Resources.ExtractAllPackageEntries, Menu(bundle));
			Assert.DoesNotContain(Resources.ExtractAllPackageEntries, Menu(root[1]));
			bundle.EnsureLazyChildren();
			Assert.Equal(3, bundle.Children.Count);
			foreach (SharpTreeNode child in bundle.Children) // the folder, the assembly and the other file
				Assert.Contains(Resources.ExtractPackageEntry, Menu(child));

			var package = (await ((AssemblyTreeNode)bundle).LoadedAssembly.GetLoadResultAsync()).Package!;
			ExtractPackageEntryContextMenuEntry.Extract(new ICSharpCode.Decompiler.PlainTextOutput(), package.Entries.Select(entry => (entry, entry.FullName)), output, isFile: false);
			Assert.Equal(File.ReadAllBytes(assembly), File.ReadAllBytes(Path.Combine(output, "ICSharpCode.Core.dll")));
			Assert.Equal(text, File.ReadAllBytes(Path.Combine(output, "Program.runtimeconfig.json")));
			Assert.Equal(text, File.ReadAllBytes(Path.Combine(output, "Data", "values.json")));
		} finally {
			Directory.Delete(folder, true);
		}
	}

	const string Compare = "Compare..."; // not in ILSpy's resources

	static async Task<SharpTreeNode> OpenAsync(params string[] files)
	{
		var list = App.ExportProvider.GetExportedValue<SettingsService>().AssemblyListManager.CreateList("node menus");
		foreach (string file in files) {
			LoadedAssembly assembly = list.OpenAssembly(file);
			try {
				await assembly.GetLoadResultAsync();
			} catch (Exception) when (!assembly.IsLoadedAsValidAssembly) {
				// the file that is no assembly
			}
		}
		var root = new AssemblyListTreeNode(list);
		root.EnsureLazyChildren();
		return root;
	}

	/// <summary>The first node of each kind. The upper levels are searched in full, and below them only what is new.</summary>
	static void Collect(SharpTreeNode node, Dictionary<Type, SharpTreeNode> samples, int depth)
	{
		foreach (SharpTreeNode child in node.Children.ToArray()) {
			bool first = samples.TryAdd(child.GetType(), child);
			if (depth < 3 || first && depth < 8) {
				child.EnsureLazyChildren();
				Collect(child, samples, depth + 1);
			}
		}
	}

	string[] Menu(params SharpTreeNode[] nodes)
		=> ContextMenuProvider.CreateMenu((ContentControl)window.Content, App.ExportProvider.GetExportedValue<AssemblyTreeModel>(), nodes)
			?.Items.OfType<MenuItem>().Select(i => (string)i.Header).ToArray() ?? [];
}
