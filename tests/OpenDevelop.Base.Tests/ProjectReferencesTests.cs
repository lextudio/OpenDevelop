using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using OpenDevelop.AssemblyProjects;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What a saved project references: never a file of the .NET that happens to be on this machine.</summary>
public sealed class ProjectReferencesTests : IDisposable
{
	static readonly Dictionary<string, string> none = new();
	readonly string root = Directory.CreateTempSubdirectory("References-").FullName;

	public void Dispose() => Directory.Delete(root, true);

	/// <summary>A project as the decompiler writes it; a name with a "!" is a file of the shared .NET.</summary>
	XElement Project(string framework, params string[] references)
		=> new("Project", new XElement("PropertyGroup", new XElement("TargetFramework", framework)),
			new XElement("ItemGroup", references.Select(name => new XElement("Reference", new XAttribute("Include", name.TrimEnd('!')),
				name.EndsWith('!') ? new XElement("HintPath", $@"..\dotnet\shared\Microsoft.NETCore.App\11.0.0\{name.TrimEnd('!')}.dll") : null))));

	string[] Repair(XElement project, IReadOnlyDictionary<string, string> dependencies, params (string Name, string Version)[] versions)
	{
		ProjectReferences.Repair(project, Path.Combine(root, "project"), versions.ToDictionary(item => item.Name, item => new Version(item.Version)), dependencies);
		return project.Descendants().Where(e => e.Name.LocalName is "Reference" or "PackageReference")
			.Select(e => string.Join(" ", new[] { e.Name.LocalName, (string?)e.Attribute("Include"), (string?)e.Attribute("Version"), e.Element("HintPath")?.Value }.OfType<string>())).ToArray();
	}

	[Fact]
	public void AStandardLibrary_GetsPackages()
		=> Assert.Equal(["PackageReference Microsoft.CSharp 4.7.0", "PackageReference Microsoft.VisualBasic 10.3.0", "PackageReference System.Memory 4.5.5", "PackageReference System.Threading.Channels 8.0.0"],
			Repair(Project("netstandard2.0", "System.Memory!", "System.Threading.Channels!", "Microsoft.CSharp!", "Microsoft.VisualBasic!"), none,
				("System.Memory", "4.0.1.2"), ("System.Threading.Channels", "8.0.0.0"), ("Microsoft.CSharp", "4.0.5.0"), ("Microsoft.VisualBasic", "10.0.4.0")));

	[Theory]
	[InlineData("netstandard2.0")]
	[InlineData("net472")]
	public void AnAssemblyOfNoKnownPackage_KeepsItsName(string framework)
		=> Assert.Equal(["Reference System.Unknown"], Repair(Project(framework, "System.Unknown!"), none, ("System.Unknown", "4.0.0.0")));

	[Fact]
	public void ADependencyWithAFile_IsReferencedOnce()
	{
		var project = Project("netstandard2.0", "Other");
		project.Descendants("Reference").Single().Add(new XElement("HintPath", @"..\bin\Other.dll"));
		Assert.Equal(["PackageReference Other 1.0.0"], Repair(project, new Dictionary<string, string> { ["Other"] = "1.0.0" }));
	}

	[Fact]
	public void AFrameworkLibrary_KeepsWhatTheFrameworkHas()
		=> Assert.Equal(["Reference System.Core", "Reference System.Xml", "Reference Microsoft.VisualBasic", "PackageReference System.Memory 4.5.5"],
			Repair(Project("net472", "System.Core", "System.Xml!", "Microsoft.VisualBasic!", "System.Memory!"), none, ("System.Xml", "4.0.0.0"), ("Microsoft.VisualBasic", "10.0.0.0"), ("System.Memory", "4.0.1.2")));

	[Fact]
	public void ThePackageOfTheLibrary_SaysWhatItNeeds()
		=> Assert.Equal(["Reference Other", "PackageReference System.Threading.Channels 8.0.0"],
			Repair(Project("netstandard2.0", "Other", "System.Memory!", "System.Threading.Channels!"), new Dictionary<string, string> { ["System.Threading.Channels"] = "8.0.0" }, ("System.Memory", "4.0.1.2")));

	[Fact]
	public void AFileBesideTheLibrary_StaysReferenced()
	{
		var project = Project("netstandard2.0", "Other");
		project.Descendants("Reference").Single().Add(new XElement("HintPath", @"..\bin\Other.dll"));
		Assert.Equal([@"Reference Other ..\bin\Other.dll"], Repair(project, none));
	}

	[Fact]
	public void AProjectForDotNet_IsNotChanged()
	{
		var project = Project("net8.0", "System.Memory!", "Other");
		string before = project.ToString();
		Repair(project, new Dictionary<string, string> { ["Other"] = "1.0.0" });
		Assert.Equal(before, project.ToString());
	}

	string AssemblyOfPackage(string folder, string dependencies)
	{
		string file = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "package", "lib", folder)).FullName, "A.dll");
		File.WriteAllText(Path.Combine(root, "package", "A.nuspec"), $"<package xmlns='http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd'><metadata><id>A</id><version>1.0.0</version><dependencies>{dependencies}</dependencies></metadata></package>");
		File.WriteAllText(Path.Combine(root, "package", "A.1.0.0.nupkg.sha512"), "");
		return file;
	}

	[Theory]
	[InlineData("netstandard2.0", "1.0.0")]
	[InlineData("net462", "2.0.0")]
	[InlineData("net45", "3.0.0")]
	public void Dependencies_AreThoseOfTheFramework(string folder, string expected)
	{
		string file = AssemblyOfPackage(folder, "<group targetFramework='.NETStandard2.0'><dependency id='B' version='1.0.0' /></group>"
			+ "<group targetFramework='.NETFramework4.6.2'><dependency id='B' version='2.0.0' /></group><group><dependency id='B' version='3.0.0' /></group>");
		Assert.Equal(expected, Assert.Single(ProjectReferences.Dependencies(file)).Value);
	}

	[Fact]
	public void Dependencies_AreNoExpressionsOfMSBuild()
	{
		string file = AssemblyOfPackage("netstandard2.0", "<dependency id='$([System.IO.File]::ReadAllText(x))' version='1.0.0' /><dependency id='B' version='$(Evil)' /><dependency id='C' version='[1.0.0, 2.0.0)' />");
		Assert.Equal(new KeyValuePair<string, string>("C", "[1.0.0, 2.0.0)"), Assert.Single(ProjectReferences.Dependencies(file)));
	}

	[Fact]
	public void AnAssemblyOutsideAPackage_HasNoDependencies() => Assert.Empty(ProjectReferences.Dependencies(Path.Combine(root, "A.dll")));
}
