using System;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.XmlEditor
{
	/// <summary>
	/// The XML editor, written against OpenDevelop.Extensibility: completion, formatting and validation of XML files, the
	/// XML tree view, XSLT and XPath. It runs in the IDE's process. Its default schema associations are listed in code
	/// (<see cref="DefaultXmlSchemaFileAssociations"/>); the XML menu's items are
	/// VS-shaped commands, and the commands of its tree view check the selected node themselves.
	/// </summary>
	[Contribution]
	public sealed class XmlEditorExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.XmlEditor", new Version(1, 0), "Matt Ward", "XML Editor",
				"Adds XML completion and formatting support"),
			RequiresInProcessHosting = true,
		};

		/// <summary>The files the XML editor serves.</summary>
		static readonly string[] XmlFiles = {
			".xml", ".xsl", ".xslt", ".xsd", ".manifest", ".config", ".addin", ".xshd", ".wxs", ".wxi", ".wxl", ".proj", ".csproj",
			".vbproj", ".ilproj", ".build", ".xfrm", ".targets", ".xpt", ".xft", ".map", ".wsdl", ".disco", ".nuspec", ".booproj",
			".fsproj", ".pyproj", ".rbproj", ".vcxproj", ".wixproj", ".ps1xml",
		};

		internal static string[] XmlAndXamlFiles {
			get {
				var files = new string[XmlFiles.Length + 1];
				XmlFiles.CopyTo(files, 0);
				files[XmlFiles.Length] = ".xaml";
				return files;
			}
		}

		/// <summary>An XML document is active: in its text editor, or in its XML tree view.</summary>
		internal static ActivationConstraint XmlActive { get; } =
			ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorContentType, "^XML$")
			| ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveViewType, @"^ICSharpCode\.XmlEditor\.XmlTreeView$");

		/// <summary>The XML menu, shown while an XML document is active.</summary>
		internal static CommandPlacement XmlMenu { get; } = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.MainMenu, "Xml", "&XML",
			insertBefore: "Tools", insertAfter: "View", visibleWhen: XmlActive);

		/// <summary>Runs a command's work on the IDE's main thread, where the XML views live.</summary>
		internal static Task OnMainThread(Action action) => SD.MainThread.InvokeAsync(action);

		/// <summary>The XML tree view's context menu.</summary>
		internal static CommandPlacement TreeMenu { get; } = CommandPlacement.ContextMenu("XmlEditor.XmlTree");

		/// <summary>The context menu of the XML tree view's attributes grid.</summary>
		internal static CommandPlacement AttributesMenu { get; } = CommandPlacement.ContextMenu("XmlEditor.XmlTree.AttributesGrid");

		[Contribution]
		public static HostContribution Language { get; } = HostContribution.LanguageBinding(typeof(XmlLanguageBinding), XmlFiles);
		[Contribution]
		public static HostContribution Completion { get; } = HostContribution.CodeCompletionBinding(typeof(XmlCodeCompletionBinding), XmlAndXamlFiles);
		[Contribution]
		public static HostContribution EditorExtension { get; } = HostContribution.TextEditorExtension(typeof(XmlTextEditorExtension), XmlAndXamlFiles);
		/// <summary>The XML tree view, a second view of the files <see cref="XmlDisplayBinding"/> accepts.</summary>
		[Contribution]
		public static HostContribution TreeView { get; } = HostContribution.DisplayBinding(typeof(XmlDisplayBinding), ".*", secondary: true);

		[Contribution]
		public static FileType XmlFileType { get; } = new("XmlEditor.Xml", "XML Files", ".xml");
		[Contribution]
		public static FileType XslFileType { get; } = new("XmlEditor.Xsl", "${res:SharpDevelop.FileFilter.XslFiles}", ".xsl", ".xslt");
		/// <summary>The XML icon for the other XML files the project browser shows.</summary>
		[Contribution]
		public static FileType OtherXmlFileTypes { get; } = new("XmlEditor.OtherXml", "XML", ".manifest", ".config", ".xshd", ".wxs", ".wxi",
			".wxl", ".proj", ".csproj", ".vbproj", ".ilproj", ".xfrm", ".targets", ".xpt", ".xft", ".map", ".wsdl", ".disco", ".xaml", ".nuspec",
			".booproj", ".fsproj", ".pyproj", ".rbproj", ".vcxproj", ".wixproj", ".ps1xml") { Icon = "FileIcons.XmlIcon", InFileDialogs = false };

		[Contribution]
		public static HostContribution EditorOptions { get; } = HostContribution.OptionsPanel(typeof(XmlEditorOptionsPanel),
			"${res:ICSharpCode.XmlEditor.XmlEditorOptionsPanel.Title}", OptionsCategory.TextEditor);
		[Contribution]
		public static HostContribution SchemasOptions { get; } = HostContribution.OptionsPanel(typeof(XmlSchemasPanel),
			"${res:ICSharpCode.XmlEditor.XmlSchemasPanel.Title}", OptionsCategory.TextEditor);
		[Contribution]
		public static HostContribution XPathPad { get; } = HostContribution.Pad(typeof(XPathQueryPad), "${res:ICSharpCode.XmlEditor.XPathQueryPad.Title}",
			ToolWindowPlacement.Bottom, icon: "PadIcons.XPathQuery", category: "Tools", hidden: true);

		// The XML tree view's context-menu commands are [Contribution] Command classes (XmlTreeViewCommand).
	}
}
