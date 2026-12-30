using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using OpenDevelop.AssemblyProjects;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class ImplementationFinderTests
{
	/// <summary>The .NET that runs these tests, which has its reference assemblies beside it.</summary>
	static string Reference(string name)
	{
		string runtime = RuntimeEnvironment.GetRuntimeDirectory();
		string root = Path.GetFullPath(Path.Combine(runtime, "..", "..", ".."));
		string pack = Path.Combine(root, "packs", "Microsoft.NETCore.App.Ref");
		Assert.SkipUnless(Directory.Exists(pack), "This .NET has no reference assemblies.");
		return Directory.GetFiles(pack, name + ".dll", SearchOption.AllDirectories).First(file => file.Contains($"net{Environment.Version.Major}.0"));
	}

	static MemberInfo? Resolve(ImplementationFinder.Implementation found)
	{
		var module = AppDomain.CurrentDomain.GetAssemblies().Concat([typeof(Console).Assembly, typeof(string).Assembly, typeof(System.Collections.Generic.SortedSet<>).Assembly])
			.First(a => !a.IsDynamic && Path.GetFileName(a.Location) == Path.GetFileName(found.AssemblyFile)).ManifestModule;
		// ResolveMember does not take the token of a property (table 0x17).
		return found.MetadataToken >> 24 == 0x17
			? module.GetTypes().SelectMany(type => type.GetProperties()).First(property => property.Module == module && property.MetadataToken == found.MetadataToken)
			: module.ResolveMember(found.MetadataToken);
	}

	[Theory]
	[InlineData("System.Console", "M:System.Console.WriteLine(System.String)", "System.Console.dll", "Void WriteLine(System.String)")]
	// Forwarded to the core library
	[InlineData("System.Runtime", "M:System.String.IsNullOrEmpty(System.String)", "System.Private.CoreLib.dll", "Boolean IsNullOrEmpty(System.String)")]
	[InlineData("System.Runtime", "P:System.String.Length", "System.Private.CoreLib.dll", "Int32 Length")]
	[InlineData("System.Collections", "T:System.Collections.Generic.List`1", "System.Private.CoreLib.dll", "System.Collections.Generic.List`1[T]")]
	// Nested in a forwarded type
	[InlineData("System.Collections", "T:System.Collections.Generic.List`1.Enumerator", "System.Private.CoreLib.dll", "System.Collections.Generic.List`1+Enumerator[T]")]
	[InlineData("System.Collections", "M:System.Collections.Generic.List`1.Add(`0)", "System.Private.CoreLib.dll", "Void Add(T)")]
	// A member the runtime does not have: its type
	[InlineData("System.Console", "M:System.Console.NoSuchMethod(System.String)", "System.Console.dll", "System.Console")]
	public void ASymbolOfAReferenceAssembly_IsFoundWhereItsCodeIs(string assembly, string id, string expectedFile, string expected)
	{
		var found = ImplementationFinder.Find(Reference(assembly), id);
		Assert.NotNull(found);
		Assert.Equal(expectedFile, Path.GetFileName(found.AssemblyFile));
		Assert.DoesNotContain(Path.DirectorySeparatorChar + "ref" + Path.DirectorySeparatorChar, found.AssemblyFile);
		Assert.Equal(expected, Resolve(found)?.ToString());
	}

	/// <summary>The SDK takes the reference assemblies of an older framework from NuGet, whose folders have names in lower case and no runtime beside them.</summary>
	[Theory]
	[InlineData(0)]
	// No runtime of that version is there: the next newer one
	[InlineData(-1)]
	public void AReferenceAssemblyFromNuGet_HasItsCodeInTheRuntime(int olderBy)
	{
		var packages = Directory.CreateTempSubdirectory("opendevelop-ref-");
		try {
			int major = Environment.Version.Major + olderBy;
			string folder = Path.Combine(packages.FullName, "microsoft.netcore.app.ref", major + ".0.99", "ref", $"net{major}.0");
			Directory.CreateDirectory(folder);
			string file = Path.Combine(folder, "System.Console.dll");
			File.Copy(Reference("System.Console"), file);
			var emptyRoot = Directory.CreateDirectory(Path.Combine(packages.FullName, "empty"));
			// An installation with the runtime of this process only: the machine may have the older one too.
			string root = Path.Combine(packages.FullName, "dotnet");
			string runtime = Path.Combine(root, "shared", "Microsoft.NETCore.App", Environment.Version.ToString(3));
			Directory.CreateDirectory(runtime);
			File.Copy(typeof(Console).Assembly.Location, Path.Combine(runtime, "System.Console.dll"));

			var found = ImplementationFinder.Find(file, "M:System.Console.WriteLine(System.String)", emptyRoot.FullName, root);

			Assert.Equal("Void WriteLine(System.String)", found == null ? null : Resolve(found)?.ToString());
			Assert.StartsWith(runtime, found!.AssemblyFile);
		} finally {
			packages.Delete(recursive: true);
		}
	}

	[Fact]
	public void AnAssemblyWithCode_IsItsOwnImplementation()
	{
		string file = typeof(ImplementationFinderTests).Assembly.Location;
		var found = ImplementationFinder.Find(file, "M:OpenDevelop.Base.Tests.ImplementationFinderTests.AnAssemblyWithCode_IsItsOwnImplementation");
		Assert.NotNull(found);
		Assert.Equal(file, found.AssemblyFile);
		Assert.Equal(MethodBase.GetCurrentMethod()!.MetadataToken, found.MetadataToken);
	}

	[Theory]
	[InlineData("T:No.Such.Type")]
	[InlineData("nonsense")]
	[InlineData("M:")]
	[InlineData("")]
	public void WhatDoesNotExist_IsNotFound(string id) => Assert.Null(ImplementationFinder.Find(typeof(ImplementationFinderTests).Assembly.Location, id));

	[Fact]
	public void AFileThatIsNoAssembly_IsNotFound()
	{
		string file = Path.GetTempFileName();
		try {
			File.WriteAllText(file, "not an assembly");
			Assert.Null(ImplementationFinder.Find(file, "T:System.String"));
			Assert.Null(ImplementationFinder.Find(file + ".missing", "T:System.String"));
		} finally {
			File.Delete(file);
		}
	}
}
