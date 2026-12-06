using System;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.XmlEditor
{
	/// <summary>
	/// The XML editor, written against OpenDevelop.Extensibility: completion, formatting and validation of XML files, the
	/// XML tree view, XSLT and XPath. It runs in the IDE's process. Its default schema associations are listed in code
	/// (<see cref="DefaultXmlSchemaFileAssociations"/>); the commands of its tree view check the selected node themselves.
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
		static ActivationConstraint XmlActive { get; } =
			ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorContentType, "^XML$")
			| ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveViewType, @"^ICSharpCode\.XmlEditor\.XmlTreeView$");

		/// <summary>The XML menu, shown while an XML document is active.</summary>
		static CommandPlacement XmlMenu { get; } = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.MainMenu, "Xml", "&XML",
			insertBefore: "Tools", insertAfter: "View", visibleWhen: XmlActive);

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

		// The XML menu.
		[Contribution]
		public static HostContribution CreateSchema { get; } = HostContribution.MenuCommand(typeof(CreateSchemaCommand),
			"${res:ICSharpCode.XmlEditor.CreateSchemaMenuLabel}", XmlMenu, order: 10);
		[Contribution]
		public static HostContribution ValidateXml { get; } = HostContribution.MenuCommand(typeof(ValidateXmlCommand),
			"${res:ICSharpCode.XmlEditor.ValidateXmlMenuLabel}", XmlMenu, order: 20);
		[Contribution]
		public static HostContribution GoToDefinition { get; } = HostContribution.MenuCommand(typeof(GoToSchemaDefinitionCommand),
			"${res:ICSharpCode.NAntAddIn.GotoDefinitionMenuLabel}", XmlMenu, order: 30);
		[Contribution]
		public static HostContribution AssignStylesheet { get; } = HostContribution.MenuCommand(typeof(AssignStylesheetCommand),
			"${res:ICSharpCode.XmlEditor.AssignXSLT}", XmlMenu, separatorBefore: true, order: 40);
		[Contribution]
		public static HostContribution OpenStylesheet { get; } = HostContribution.MenuCommand(typeof(OpenStylesheetCommand),
			"${res:ICSharpCode.XmlEditor.OpenXSLT}", XmlMenu, order: 50);
		[Contribution]
		public static HostContribution RunTransform { get; } = HostContribution.MenuCommand(typeof(RunXslTransformCommand),
			"${res:ICSharpCode.XmlEditor.RunXSLT}", XmlMenu, order: 60, shortcut: new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "T"));
		[Contribution]
		public static HostContribution HideXPathResults { get; } = HostContribution.MenuCommand(typeof(RemoveXPathHighlightingCommand),
			"${res:ICSharpCode.XmlEditor.HideXPathResults}", XmlMenu, separatorBefore: true, order: 70);
		[Contribution]
		public static HostContribution Format { get; } = HostContribution.MenuCommand(typeof(FormatXmlCommand),
			"${res:XML.MainMenu.EditMenu.FormatMenu}", XmlMenu, order: 80);

		// Edit > Format.
		[Contribution]
		public static HostContribution FormatMenuHideXPathResults { get; } = HostContribution.MenuCommand(typeof(RemoveXPathHighlightingCommand),
			"${res:ICSharpCode.XmlEditor.HideXPathResults}", CommandPlacement.KnownPlacements.EditFormatMenu, visibleWhen: XmlActive);

		// The tree view's attributes grid.
		[Contribution]
		public static HostContribution AddAttribute { get; } = HostContribution.MenuCommand(typeof(AddAttributeCommand),
			"${res:ICSharpCode.XmlEditor.XmlTreeView.AddAttributeMenuLabel}", AttributesMenu, order: 10);
		[Contribution]
		public static HostContribution RemoveAttribute { get; } = HostContribution.MenuCommand(typeof(RemoveAttributeCommand),
			"${res:ICSharpCode.XmlEditor.XmlTreeView.RemoveAttributeMenuLabel}", AttributesMenu, "Icons.16x16.DeleteIcon", order: 20);

		// The tree view.
		[Contribution]
		public static HostContribution TreeCut { get; } = HostContribution.MenuCommand(typeof(CutXmlTreeNode), "${res:XML.TextAreaContextMenu.Cut}",
			TreeMenu, "Icons.16x16.CutIcon", order: 10, shortcut: new CommandShortcut(ModifierKey.Control, "X"));
		[Contribution]
		public static HostContribution TreeCopy { get; } = HostContribution.MenuCommand(typeof(CopyXmlTreeNode), "${res:XML.TextAreaContextMenu.Copy}",
			TreeMenu, "Icons.16x16.CopyIcon", order: 20, shortcut: new CommandShortcut(ModifierKey.Control, "C"));
		[Contribution]
		public static HostContribution TreePaste { get; } = HostContribution.MenuCommand(typeof(PasteXmlTreeNode), "${res:XML.TextAreaContextMenu.Paste}",
			TreeMenu, "Icons.16x16.PasteIcon", order: 30, shortcut: new CommandShortcut(ModifierKey.Control, "V"));
		[Contribution]
		public static HostContribution TreeDelete { get; } = HostContribution.MenuCommand(typeof(DeleteXmlTreeNode), "${res:XML.MainMenu.EditMenu.Delete}",
			TreeMenu, "Icons.16x16.DeleteIcon", order: 40);
		[Contribution]
		public static HostContribution TreeExpandAll { get; } = HostContribution.MenuCommand(typeof(ExpandAllCommand),
			"${res:MainWindow.Windows.SearchResultPanel.ExpandAll.ToolTip}", TreeMenu, separatorBefore: true, order: 50);
		[Contribution]
		public static HostContribution TreeCollapseAll { get; } = HostContribution.MenuCommand(typeof(CollapseAllCommand),
			"${res:MainWindow.Windows.SearchResultPanel.CollapseAll.ToolTip}", TreeMenu, order: 60);
		[Contribution]
		public static HostContribution InsertElementBefore { get; } = HostContribution.MenuCommand(typeof(InsertElementBeforeCommand),
			"${res:ICSharpCode.XmlEditor.XmlTreeView.InsertElementBeforeMenuLabel}", TreeMenu, separatorBefore: true, order: 70);
		[Contribution]
		public static HostContribution InsertElementAfter { get; } = HostContribution.MenuCommand(typeof(InsertElementAfterCommand),
			"${res:ICSharpCode.XmlEditor.XmlTreeView.InsertElementAfterMenuLabel}", TreeMenu, order: 80);
		[Contribution]
		public static HostContribution AddChildElement { get; } = HostContribution.MenuCommand(typeof(AddChildElementCommand),
			"${res:ICSharpCode.XmlEditor.XmlTreeView.AddChildElementMenuLabel}", TreeMenu, order: 90);
		[Contribution]
		public static HostContribution InsertTextNodeBefore { get; } = HostContribution.MenuCommand(typeof(InsertTextNodeBeforeCommand),
			"${res:ICSharpCode.XmlEditor.XmlTreeView.InsertTextNodeBeforeMenuLabel}", TreeMenu, separatorBefore: true, order: 100);
		[Contribution]
		public static HostContribution InsertTextNodeAfter { get; } = HostContribution.MenuCommand(typeof(InsertTextNodeAfterCommand),
			"${res:ICSharpCode.XmlEditor.XmlTreeView.InsertTextNodeAfterMenuLabel}", TreeMenu, order: 110);
		[Contribution]
		public static HostContribution AddChildTextNode { get; } = HostContribution.MenuCommand(typeof(AddChildTextNodeCommand),
			"${res:ICSharpCode.XmlEditor.XmlTreeView.AddChildTextNodeAfterMenuLabel}", TreeMenu, order: 120);
		[Contribution]
		public static HostContribution InsertCommentBefore { get; } = HostContribution.MenuCommand(typeof(InsertCommentBeforeCommand),
			"${res:ICSharpCode.XmlEditor.XmlTreeView.InsertCommentBeforeMenuLabel}", TreeMenu, separatorBefore: true, order: 130);
		[Contribution]
		public static HostContribution InsertCommentAfter { get; } = HostContribution.MenuCommand(typeof(InsertCommentAfterCommand),
			"${res:ICSharpCode.XmlEditor.XmlTreeView.InsertCommentAfterMenuLabel}", TreeMenu, order: 140);
		[Contribution]
		public static HostContribution AddChildComment { get; } = HostContribution.MenuCommand(typeof(AddChildCommentCommand),
			"${res:ICSharpCode.XmlEditor.XmlTreeView.AddChildCommentMenuLabel}", TreeMenu, order: 150);
	}
}
