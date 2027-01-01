using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.SharpDevelop.Templates;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The official WinUI templates add Microsoft.WindowsAppSDK by a post action; without it the new project cannot build.</summary>
public sealed class TemplatePostActionsTests
{
	static (Guid, IReadOnlyDictionary<string, string>) Add(string type, string reference, string? version = null, string? extensions = ".csproj")
	{
		var args = new Dictionary<string, string> { ["referenceType"] = type, ["reference"] = reference };
		if (version != null) args["version"] = version;
		if (extensions != null) args["projectFileExtensions"] = extensions;
		return (TemplatePostActions.AddReferenceActionId, args);
	}

	[Fact]
	public void PackageReferences_AreReadFromAddReferenceActions()
	{
		var parsed = TemplatePostActions.ParsePackageReferences(new[] {
			Add("package", "Microsoft.WindowsAppSDK"),
			Add("package", "Microsoft.Windows.SDK.BuildTools", "1.2.3"),
		});

		Assert.Equal(new[] { new PackageReferenceRequest("Microsoft.WindowsAppSDK", null, ".csproj"),
			new PackageReferenceRequest("Microsoft.Windows.SDK.BuildTools", "1.2.3", ".csproj") }, parsed);
	}

	[Fact]
	public void BuildAction_IsReadFromItsOwnAction()
	{
		var action = (TemplatePostActions.SetBuildActionId, (IReadOnlyDictionary<string, string>)new Dictionary<string, string> { ["itemType"] = "EmbeddedResource" });

		Assert.Equal("EmbeddedResource", TemplatePostActions.ParseBuildAction(new[] { Add("package", "X"), action }));
		Assert.Null(TemplatePostActions.ParseBuildAction(new[] { Add("package", "X") }));
	}

	[Fact]
	public void TheCommand_IsReadFromItsOwnAction()
	{
		static (Guid, IReadOnlyDictionary<string, string>) Run(params string[] names) => (TemplatePostActions.RunCommandId, names.ToDictionary(name => name, name => " My." + name));

		Assert.Equal(new ExtensionCommandRequest("My.addIn", "My.command"), TemplatePostActions.ParseCommand(new[] { Add("package", "X"), Run("addIn", "command") }));
		Assert.Null(TemplatePostActions.ParseCommand(new[] { Add("package", "X"), Run("command") }));
	}

	[Theory]
	[InlineData("opens", "folder", true)]
	[InlineData("opens", "solution", false)]
	[InlineData("type", "project", false)]
	public void OnlyATemplateThatSaysSo_OpensAsAFolder(string tag, string value, bool expected) =>
		Assert.Equal(expected, new TemplateSummary("id", "short", "Name", null, new Dictionary<string, string> { [tag] = value }).OpensFolder);

	[Fact]
	public void StarMeansLatestStable_SoNoVersionIsPassed() =>
		Assert.Null(Assert.Single(TemplatePostActions.ParsePackageReferences(new[] { Add("package", "X", "*") })).Version);

	[Fact]
	public void OtherActionsAndReferenceTypes_AreIgnored()
	{
		var parsed = TemplatePostActions.ParsePackageReferences(new[] {
			Add("project", "..\\Other\\Other.csproj"),
			(Guid.NewGuid(), (IReadOnlyDictionary<string, string>)new Dictionary<string, string> { ["referenceType"] = "package", ["reference"] = "X" }),
			Add("package", " "),
		});
		Assert.Empty(parsed);
	}

	[Fact]
	public void TheExtensionListTakesItsFirstEntry() =>
		Assert.Equal(".fsproj", Assert.Single(TemplatePostActions.ParsePackageReferences(new[] { Add("package", "X", null, ".fsproj;.vbproj") })).Extension);

	[Fact]
	public void AddPackageArguments_NameTheProjectPackageAndVersion()
	{
		Assert.Equal(new[] { "add", @"C:\p\A.csproj", "package", "X" },
			TemplatePostActions.BuildAddPackageArguments(@"C:\p\A.csproj", new PackageReferenceRequest("X", null, ".csproj")));
		Assert.Equal(new[] { "add", @"C:\p\A.csproj", "package", "X", "--version", "1.0.0" },
			TemplatePostActions.BuildAddPackageArguments(@"C:\p\A.csproj", new PackageReferenceRequest("X", "1.0.0", ".csproj")));
	}
}
