using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.Extensibility.Editor;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>Shows the text of an extension's <see cref="QuickInfoSource"/>, which may run in the extension's own process, as the editor's tooltip.</summary>
	public sealed class ExtensionQuickInfoProvider : ITextAreaToolTipProvider
	{
		/// <summary>Asks a source; installed at startup next to the tagger factories.</summary>
		public static Func<Type, TextDocumentSnapshot, int, CancellationToken, Task<string>> QuickInfoFactory { get; set; }

		readonly Func<Type> findType;
		readonly string[] extensions;
		readonly string fileNamePattern;

		public ExtensionQuickInfoProvider(Func<Type> findType, string extensions, string fileNamePattern)
		{
			this.findType = findType ?? throw new ArgumentNullException(nameof(findType));
			this.extensions = (extensions ?? string.Empty).Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
			this.fileNamePattern = fileNamePattern;
		}

		public void HandleToolTipRequest(ToolTipRequestEventArgs e)
		{
			string fileName = e.Editor.FileName;
			if (!e.InDocument || !SDExtensibilityHost.IsDocumentFile(fileName) || !TextEditorExtensionDoozer.CanAttach(extensions, fileNamePattern, fileName))
				return;
			e.AddAsyncContent(async cancellationToken => {
				string text = await QuickInfoFactory(findType(), new TextDocumentSnapshot(fileName, e.Editor.Document.Text),
					e.Editor.Document.GetOffset(e.LogicalPosition), cancellationToken);
				return string.IsNullOrEmpty(text) ? null : text;
			});
		}
	}

	/// <summary>Creates the tooltip providers of extensions' quick info sources.</summary>
	/// <attribute name="class" use="required">Name of the QuickInfoSource class.</attribute>
	/// <attribute name="extensions" use="required">Semicolon-separated file extensions; empty for every file.</attribute>
	/// <attribute name="fileNamePattern" use="optional">A regular expression for more files, matched against the path.</attribute>
	/// <usage>Only in /SharpDevelop/ViewContent/TextEditor/ToolTips</usage>
	/// <returns>An ITextAreaToolTipProvider.</returns>
#pragma warning disable OD0001 // The IDE's own codon, written by the manifest generator.
	public sealed class QuickInfoSourceDoozer : IDoozer
#pragma warning restore OD0001
	{
		public bool HandleConditions => false;

		public object BuildItem(BuildItemArgs args)
		{
			Codon codon = args.Codon;
			return new ExtensionQuickInfoProvider(
				() => codon.AddIn.FindType(codon["class"]) ?? throw new InvalidOperationException("Cannot find the class of quick info source " + codon.Id),
				codon.Properties["extensions"], codon.Properties["fileNamePattern"]);
		}
	}
}
