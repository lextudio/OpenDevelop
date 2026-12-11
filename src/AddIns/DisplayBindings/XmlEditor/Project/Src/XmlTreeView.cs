using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.XmlEditor
{
	/// <summary>
	/// The XML tree view: a tab beside the text editor of an XML file. Design documents (.xaml) have none, since their
	/// element tree is the Document Outline pad's.
	/// </summary>
	[Contribution]
	public sealed class XmlTreeView : DocumentEditor
	{
		public override DocumentEditorConfiguration DocumentEditorConfiguration
			=> new("${res:ICSharpCode.XmlEditor.XmlTreeView.Title}", XmlEditorExtension.XmlFiles) {
				Secondary = true,
				UsesStreams = true,
			};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => {
				var tree = new XmlTreeViewContainerControl(XmlEditorService.RegisteredXmlSchemas.Schemas, null);
				tree.AttributesGrid.ContextMenu = MenuService.CreateContextMenu(tree, XmlEditorExtension.AttributesMenu.AddInTreePath);
				tree.TreeView.ContextMenu = MenuService.CreateContextMenu(tree, XmlEditorExtension.TreeMenu.AddInTreePath);
				return tree;
			}, cancellationToken);
	}
}
