using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using OpenDevelop.AssemblyProjects;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class IlCodeTests : IDisposable
{
	readonly string root = Path.Combine(Path.GetTempPath(), "od-il-" + Guid.NewGuid().ToString("N"));

	public void Dispose()
	{
		if (!Directory.Exists(root))
			return;
		foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
			File.SetAttributes(file, FileAttributes.Normal);
		Directory.Delete(root, true);
	}

	static int Token(string member) => member.Length == 0 ? typeof(PositionSample).MetadataToken
		: member == ".ctor" ? typeof(PositionSample).GetConstructors().Single().MetadataToken : typeof(PositionSample).GetMember(member).Single().MetadataToken;

	[Theory]
	[InlineData("", "PositionSample.il", ".class public", "::Happened")]
	[InlineData("Run", "Run.il", ".method public", "ldfld")]
	[InlineData(".ctor", "ctor.il", ".method public", "instance void .ctor")]
	[InlineData("Field", "Field.il", ".field public", "Field")]
	[InlineData("Property", "Property.il", ".property", "get_Property")]
	[InlineData("Happened", "Happened.il", ".event", "add_Happened")]
	public async Task AMemberIsWrittenWithItsCode(string member, string file, string start, string contains)
	{
		using var assembly = new DecompiledAssembly(typeof(PositionSample).Assembly.Location, new DecompiledCache(root));
		string? path = await IlCode.EnsureFileAsync(assembly, Token(member), TestContext.Current.CancellationToken);
		Assert.NotNull(path);
		Assert.Equal(file, Path.GetFileName(path));
		string text = File.ReadAllText(path);
		Assert.StartsWith(FileHeader.AsText(assembly.Header) + start, text);
		Assert.Contains(contains, text);
		// An accessor's code is there, not just its name
		if (member is "Property" or "Happened")
			Assert.Contains("ret", text);
		Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
		// It is no file of the project
		Assert.Null(assembly.FindFile(path));
		Assert.Equal(path, await IlCode.EnsureFileAsync(assembly, Token(member), TestContext.Current.CancellationToken));
	}

	[Theory]
	[InlineData(0)]
	[InlineData(0x06FFFFFF)]
	[InlineData(0x0A000001)]
	public async Task ATokenOfNothing_GivesNothing(int token)
	{
		using var assembly = new DecompiledAssembly(typeof(PositionSample).Assembly.Location, new DecompiledCache(root));
		Assert.Null(await IlCode.EnsureFileAsync(assembly, token, TestContext.Current.CancellationToken));
	}
}
