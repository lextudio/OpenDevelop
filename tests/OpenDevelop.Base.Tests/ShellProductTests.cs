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
	[InlineData(""", "updates": "http://example.com/latest" """)]
	[InlineData(""", "parts": "terminal" """)]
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
	public void ExtensionsOwnUI_IsAlwaysShown()
		=> Assert.True(Product().Shows(AddInNamed("Example.Tool"), Menu + "/Build", "MyCommand"));

	[Fact]
	public void OnlyHostPartsAndListedExtensions_Load()
	{
		ShellProduct bare = Product();

		Assert.True(bare.Loads(AddInNamed("SharpDevelop")));
		Assert.True(bare.Loads(AddInNamed("Example.Tool")));
		Assert.False(bare.Loads(AddInNamed("Example.Other")));
		Assert.False(bare.Loads(AddInNamed("OpenDevelop.Terminal")));
		Assert.True(Product(""", "parts": [ "terminal" ]""").Loads(AddInNamed("OpenDevelop.Terminal")));
	}
}
