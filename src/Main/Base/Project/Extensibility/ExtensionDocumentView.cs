using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// An extension tool window placed in the document area (<c>ToolWindowPlacement.DocumentWell</c>): a view content beside
	/// the open files whose content is rendered exactly as an extension pad's (<see cref="ExtensionToolWindowPad"/>,
	/// which it owns), including the restart after the add-in host process ends. The manifest lists such windows as
	/// <c>DocumentWindow</c> codons under <see cref="DocumentWindowsPath"/>; the IDE opens one when it is shown.
	/// </summary>
	public sealed class ExtensionDocumentView : AbstractViewContent
	{
		/// <summary>Where generated manifests list document windows (OpenDevelop.Extensibility.Build writes the same path).</summary>
		public const string DocumentWindowsPath = "/OpenDevelop/Extensibility/DocumentWindows";

		/// <summary>Creates a tool window's session; installed at startup next to <see cref="PadDescriptor.AddInTypePadCreator"/>.</summary>
		public static Func<Type, CancellationToken, Task<ToolWindowSession>> SessionFactory { get; set; }

		public ExtensionDocumentView(Type toolWindowType, string title)
		{
			if (toolWindowType == null)
				throw new ArgumentNullException(nameof(toolWindowType));
			var factory = SessionFactory ?? throw new InvalidOperationException("No extension tool window session factory is installed.");
			Content = new ExtensionToolWindowPad(toolWindowType, cancellationToken => factory(toolWindowType, cancellationToken));
			SetLocalizedTitle(title ?? toolWindowType.Name);
			// A title the extension sets replaces the registered one.
			Content.TitleChanged += (sender, e) => SetLocalizedTitle(Content.Title);
		}

		/// <summary>The renderer of the content.</summary>
		public ExtensionToolWindowPad Content { get; }

		public Type ToolWindowType => Content.ToolWindowType;

		public override object Control => Content.Control;

		/// <summary>Shows the document window of this tool window type: selects the open one, or opens it.</summary>
		/// <returns>False when the AddInTree lists no such document window.</returns>
		public static bool Show(string toolWindowType)
		{
			ExtensionDocumentView open = Find(toolWindowType);
			if (open != null) {
				open.WorkbenchWindow?.SelectWindow();
				return true;
			}
			Codon codon = SD.AddInTree.GetTreeNode(DocumentWindowsPath, false)?.Codons.FirstOrDefault(c => c.Id == toolWindowType);
			if (codon == null)
				return false;
			Type type = codon.AddIn.FindType(codon.Properties["class"])
				?? throw new InvalidOperationException("Cannot find the class of document window " + toolWindowType);
			SD.Workbench.ShowView(new ExtensionDocumentView(type, codon.Properties["title"]));
			return true;
		}

		/// <summary>The open document window of this tool window type, or null.</summary>
		public static ExtensionDocumentView Find(string toolWindowType)
		{
			return SD.Workbench.ViewContentCollection.OfType<ExtensionDocumentView>()
				.FirstOrDefault(v => v.ToolWindowType.FullName == toolWindowType);
		}

		public override void Dispose()
		{
			// Closing the view closes the remote tool window, as closing a pad does.
			Content.Dispose();
			base.Dispose();
		}
	}
}
