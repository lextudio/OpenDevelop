#nullable enable
using System.ComponentModel.Design;
using System.Windows.Controls;

using ICSharpCode.ILSpy.ViewModels;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.ILSpyAddIn
{
	/// <summary>The document for a node that shows itself (<c>ILSpyTreeNode.View</c>), such as a metadata table or an image. One for all, as ILSpy has it.</summary>
	sealed class NodeViewContent : AbstractViewContentWithoutFile
	{
		readonly ContentControl host = new() { Focusable = false };

		public NodeViewContent() => Services = new ServiceContainer();

		public override object? Control => host;
		public override bool IsReadOnly => true;

		public void Show(TabPageModel page)
		{
			host.Content = page.Content;
			TitleName = page.Title;
		}

		public override void Load() { }
		public override void Save() { }
	}
}
