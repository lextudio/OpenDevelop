using System.IO;
using System.Linq;

using ICSharpCode.Core;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Keystone Shell products: what product.json may say, and what of the host a product shows and loads.</summary>
public class ShellProductTests
{
	const string Menu = "/SharpDevelop/Workbench/MainMenu";

	static string Json(string extra = "", string id = "com.example.tool", int schema = 1)
		=> $$"""
			{ "schema": {{schema}}, "id": "{{id}}", "name": "Tool", "version": "1.2.0", "publisher": "Example", "icon": "tool.png",
			  "extensions": [ "Example.Tool" ] {{extra}} }
			""";

	static ShellProduct Product(string extra = "") => ShellProduct.Parse(Json(extra), "/app");

	static AddIn AddInNamed(string identity)
	{
		using var reader = new StringReader($"<AddIn name='x' author='x'><Manifest><Identity name='{identity}' version='1.0'/></Manifest></AddIn>");
		return AddIn.Load(new AddInTreeImpl(null), reader);
	}

	[Fact]
	public void MinimalProduct_HasSafeDefaults()
	{
		ShellProduct product = Product();

		Assert.Equal("Tool", product.Name);
		Assert.Equal(Path.Combine("/app", "tool.png"), product.Icon);
		Assert.Empty(product.Parts);
		Assert.False(product.UserExtensions);
		Assert.Null(product.Updates);
	}

	[Theory]
	[InlineData("../OpenDevelop")]
	[InlineData("tool")]
	[InlineData("com.example/tool")]
	public void Id_ThatCouldLeaveTheSettingsFolder_IsRefused(string id)
		=> Assert.Throws<InvalidDataException>(() => ShellProduct.Parse(Json(id: id), "/app"));

	[Theory]
	[InlineData(""", "parts": [ "telepathy" ]""")]
	[InlineData(""", "workspace": "solution" """)]
	[InlineData(""", "workspace": "folder", "parts": [ "folders" ]""")]
	[InlineData(""", "parts": [ "editor", "folders" ]""")]
	[InlineData(""", "updates": "http://example.com/latest" """)]
	[InlineData(""", "parts": "terminal" """)]
	[InlineData(""", "parts": [ "decompiler" ]""")]
	public void WhatTheHostCannotDo_IsRefused(string extra)
		=> Assert.Throws<InvalidDataException>(() => Product(extra));

	[Fact]
	public void UnknownSchemaAndBrokenJson_AreRefused()
	{
		Assert.Throws<InvalidDataException>(() => ShellProduct.Parse(Json(schema: 2), "/app"));
		Assert.Throws<InvalidDataException>(() => ShellProduct.Parse(Json().Replace("\"schema\": 1", "\"schema\": \"1\""), "/app"));
		Assert.Throws<InvalidDataException>(() => ShellProduct.Parse("{", "/app"));
		Assert.Throws<InvalidDataException>(() => ShellProduct.Parse("[]", "/app"));
	}

	[Fact]
	public void HostUI_IsHiddenUnlessAPartShowsIt()
	{
		AddIn host = AddInNamed("SharpDevelop");
		ShellProduct bare = Product();
		ShellProduct options = Product(""", "parts": [ "options" ]""");

		Assert.True(bare.Shows(host, Menu, "File"));
		Assert.True(bare.Shows(host, Menu + "/File", "Exit"));
		Assert.False(bare.Shows(host, Menu, "Build"));
		Assert.False(bare.Shows(host, Menu + "/File", "SaveAll"));
		Assert.False(bare.Shows(host, "/SharpDevelop/Workbench/Pads", "ErrorList"));
		Assert.False(bare.Shows(host, Menu, "Tools"));
		Assert.True(options.Shows(host, Menu, "Tools"));
		// A command a later host adds is off in existing products.
		Assert.False(options.Shows(host, Menu + "/Tools", "SomethingNew"));
		// Services are not UI.
		Assert.True(bare.Shows(host, "/SharpDevelop/Services", "ICSharpCode.SharpDevelop.Workbench.IFileService"));
	}

	[Fact]
	public void FoldersPart_ShowsFoldersAndNothingOfSolutions()
	{
		AddIn host = AddInNamed("SharpDevelop");
		ShellProduct editor = Product(""", "parts": [ "editor" ]""");
		ShellProduct folders = Product(""", "workspace": "folder", "parts": [ "editor", "folders" ]""");

		Assert.True(editor.Shows(host, Menu + "/File", "Save"));
		Assert.False(editor.Shows(host, Menu + "/File/Open", "FolderWorkspace"));
		Assert.False(editor.Shows(host, "/SharpDevelop/Workbench/Pads", "ProjectBrowser"));
		Assert.True(folders.Shows(host, Menu + "/File/Open", "FolderWorkspace"));
		Assert.True(folders.Shows(host, "/SharpDevelop/Workbench/Pads", "ProjectBrowser"));
		Assert.False(folders.Shows(host, Menu + "/File/Open", "Project"));
		Assert.False(folders.Shows(host, "/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ProjectNode", "UnloadProject"));
		AddIn editorAddIn = AddInNamed("ICSharpCode.AvalonEdit");
		Assert.False(folders.Shows(editorAddIn, Menu + "/Search", "ICSharpCode.AvalonEdit.AddIn.ContextActions.FindDerivedClassesOrOverrides"));
		Assert.True(folders.Shows(editorAddIn, Menu + "/Search", "Find"));
	}

	[Fact]
	public void ExtensionsOwnUI_IsAlwaysShown()
		=> Assert.True(Product().Shows(AddInNamed("Example.Tool"), Menu + "/Build", "MyCommand"));

	[Fact]
	public void HostMenu_ShowsWhenAListedExtensionPutsItemsInIt()
	{
		ShellProduct product = Product();
		AddIn host = AddInNamed("SharpDevelop");
		Assert.False(product.Shows(host, Menu, "Analysis"));

		using var reader = new StringReader($"<AddIn name='x' author='x'><Manifest><Identity name='Example.Tool' version='1.0'/></Manifest>"
			+ $"<Path name='{Menu}/Analysis/Profiler'><MenuItem id='Run' label='Run' class='X'/></Path></AddIn>");
		AddIn extension = AddIn.Load(new AddInTreeImpl(null), reader);
		product.ShowMenusOf(new[] { extension, AddInNamed("Example.Other") });

		Assert.True(product.Shows(host, Menu, "Analysis"));
		// The host's own items in it stay hidden, and so do the menus nobody uses.
		Assert.False(product.Shows(host, Menu + "/Analysis", "Separator1"));
		Assert.False(product.Shows(host, Menu, "Build"));
	}

	[Fact]
	public void AbsentParts_AreTheStandardsPartsTheProductLeavesOut()
	{
		var absent = Product(""", "parts": [ "editor", "options" ]""").AbsentParts;

		Assert.Contains("projects", absent);
		Assert.Contains("debugger", absent);
		Assert.DoesNotContain("editor", absent);
		Assert.DoesNotContain("options", absent);
	}

#pragma warning disable ODEXT003 // the part constraint is OpenDevelop's own
	[Theory]
	[InlineData("", true)]
	[InlineData("projects", false)]
	[InlineData("folders projects debugger", false)]
	[InlineData("subprojects debugger", true)]
	public void ShellPartConstraint_HoldsUnlessThePartIsAbsent(string absent, bool holds)
	{
		var constraint = OpenDevelop.Extensibility.ActivationConstraint.ShellPart("projects");
		var key = Assert.Single(constraint.Operands);

		Assert.Equal("Shell.AbsentParts", key.Key);
		Assert.Equal(holds, !System.Text.RegularExpressions.Regex.IsMatch(absent, key.Pattern!));
	}
#pragma warning restore ODEXT003

	[Fact]
	public void ListedExtension_LoadsWithoutAnAddInTheProductDoesNotHave()
	{
		ShellProduct product = Product(""", "parts": [ "editor" ]""");

		Assert.True(product.Waives(AddInNamed("Example.Tool"), "ICSharpCode.UnitTesting"));
		// Only a listed extension, and never for what the product has: a part's add-in or a listed extension.
		Assert.False(product.Waives(AddInNamed("Example.Other"), "ICSharpCode.UnitTesting"));
		Assert.False(product.Waives(AddInNamed("Example.Tool"), "ICSharpCode.AvalonEdit"));
		Assert.False(ShellProduct.Parse(Json().Replace("\"Example.Tool\" ]", "\"Example.Tool\", \"Example.Base\" ]"), "/app")
			.Waives(AddInNamed("Example.Tool"), "Example.Base"));
	}

	[Fact]
	public void OnlyHostPartsAndListedExtensions_Load()
	{
		ShellProduct bare = Product();

		Assert.True(bare.Loads(AddInNamed("SharpDevelop")));
		Assert.True(bare.Loads(AddInNamed("Example.Tool")));
		Assert.False(bare.Loads(AddInNamed("Example.Other")));
		Assert.False(bare.Loads(AddInNamed("OpenDevelop.Terminal")));
		Assert.True(Product(""", "parts": [ "terminal" ]""").Loads(AddInNamed("OpenDevelop.Terminal")));
		Assert.False(bare.Loads(AddInNamed("ICSharpCode.AvalonEdit")));
		Assert.True(Product(""", "parts": [ "editor" ]""").Loads(AddInNamed("ICSharpCode.AvalonEdit")));
	}

	[Fact]
	public void DecompilerPart_LoadsTheDecompilerAndNeedsNoExtension()
	{
		string json = """
			{ "schema": 1, "id": "com.example.decompile", "name": "Decompile", "version": "1.0.0", "publisher": "Example", "icon": "d.png",
			  "parts": [ "editor", "decompiler" ] }
			""";
		ShellProduct decompiler = ShellProduct.Parse(json, "/app");

		Assert.Empty(decompiler.Extensions);
		Assert.True(decompiler.Loads(AddInNamed("OpenDevelop.AssemblyProjects")));
		Assert.False(Product(""", "parts": [ "editor" ]""").Loads(AddInNamed("OpenDevelop.AssemblyProjects")));
		// The host shows the assemblies in its tree and navigates in their code; nothing builds or renames them.
		AddIn host = AddInNamed("SharpDevelop");
		Assert.True(decompiler.Shows(host, "/SharpDevelop/Workbench/Pads", "ProjectBrowser"));
		Assert.True(decompiler.Shows(host, Menu + "/Search", "GotoDefinition"));
		Assert.True(decompiler.Shows(host, Menu + "/Search", "FindReferences"));
		Assert.False(decompiler.Shows(host, Menu + "/Search", "Rename"));
		Assert.False(decompiler.Shows(host, Menu + "/File/Open", "FolderWorkspace"));
		// Without the decompiler, a product still needs an extension.
		Assert.Throws<InvalidDataException>(() => ShellProduct.Parse(json.Replace(", \"decompiler\"", ""), "/app"));
	}
}
