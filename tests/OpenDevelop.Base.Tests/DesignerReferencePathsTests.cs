#nullable enable
using System;
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A designer needs the assemblies of all controls on the page, also those that the build did not copy beside the output.</summary>
public sealed class DesignerReferencePathsTests
{
	[Fact]
	public void The_assemblies_of_packages_and_of_references_that_are_not_copied_are_found()
	{
		var root = Directory.CreateTempSubdirectory("od-references").FullName;
		string File(string path, string text = "")
		{
			path = Path.Combine(root, path);
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			System.IO.File.WriteAllText(path, text);
			return path;
		}
		try
		{
			var project = File("App/App.csproj");
			var output = File("App/bin/App.dll");
			File("App/bin/Copied.dll");
			File("App/obj/project.assets.json", $$"""{ "packageFolders": { {{System.Text.Json.JsonSerializer.Serialize(Path.Combine(root, "packages"))}}: {} } }""");
			File("App/bin/App.deps.json", """
				{ "targets": { ".NETCoreApp,Version=v11.0": {
				    "App/1.0.0": { "runtime": { "App.dll": {} } },
				    "Fancy.Controls/2.0.0": { "runtime": { "lib/net8.0/Fancy.Controls.dll": {} } },
				    "Copied/1.0.0": { "runtime": { "lib/net8.0/Copied.dll": {} } },
				    "Gone/1.0.0": { "runtime": { "lib/net8.0/Gone.dll": {} } } } },
				  "libraries": { "App/1.0.0": { "type": "project" }, "Fancy.Controls/2.0.0": { "type": "package", "path": "fancy.controls/2.0.0" },
				    "Copied/1.0.0": { "type": "package", "path": "copied/1.0.0" }, "Gone/1.0.0": { "type": "package", "path": "gone/1.0.0" } } }
				""");
			File("packages/fancy.controls/2.0.0/lib/net8.0/Fancy.Controls.dll");
			File("packages/copied/1.0.0/lib/net8.0/Copied.dll");
			var shared = File("Shared/bin/Shared.dll");
			File("Shared/bin/SharedNeeds.dll");

			var found = DesignerReferencePaths.Find(output, project, [shared, Path.Combine(root, "NotBuilt/bin/NotBuilt.dll")]);

			Assert.Equal(["App/bin/Copied.dll", "Shared/bin/Shared.dll", "packages/fancy.controls/2.0.0/lib/net8.0/Fancy.Controls.dll", "Shared/bin/SharedNeeds.dll"],
				found.Select(path => Path.GetRelativePath(root, path).Replace('\\', '/')));

			// Half written by a build that runs just now: what is beside the output is still there.
			File("App/bin/App.deps.json", "{ \"targets\": ");
			Assert.Equal(["Copied.dll"], DesignerReferencePaths.Find(output, project, []).Select(Path.GetFileName));
			Assert.Empty(DesignerReferencePaths.Find("", "", []));
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}
}
