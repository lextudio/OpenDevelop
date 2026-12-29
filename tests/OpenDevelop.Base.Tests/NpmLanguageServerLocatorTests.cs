using ICSharpCode.SharpDevelop.LanguageServices.Lsp;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Finding what npm installed globally, in folders laid out as npm lays them out.</summary>
public sealed class NpmLanguageServerLocatorTests : IDisposable
{
	static readonly (string, string)[] TypeScript = { ("typescript", "tsc"), ("@typescript", "tsgo"), ("@typescript", "tsc") };
	static readonly string Exe = OperatingSystem.IsWindows() ? ".exe" : "";
	readonly string root = Path.Combine(Path.GetTempPath(), "NpmLocator-" + Guid.NewGuid().ToString("N"));

	public NpmLanguageServerLocatorTests() => Directory.CreateDirectory(root);

	public void Dispose() => Directory.Delete(root, recursive: true);

	string Write(params string[] parts)
	{
		string path = Path.Combine(new[] { root }.Concat(parts).ToArray());
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, "");
		return path;
	}

	[Fact]
	public void TheReleasedTypeScript_IsFoundInItsOwnFolder()
	{
		Write("typescript", "bin", "tsc" + Exe);
		string server = Write("typescript", "node_modules", "@typescript", "typescript-here-x64", "lib", "tsc" + Exe);
		Assert.Equal(server, NpmLanguageServerLocator.TryFindNativeBinary(new[] { root }, TypeScript));
	}

	[Theory]
	[InlineData("native-preview-here-x64")]
	[InlineData("native-preview/node_modules/@typescript/native-preview-here-x64")]
	public void ThePreviewPackage_IsStillFound(string package)
	{
		string server = Write(new[] { "@typescript" }.Concat(package.Split('/')).Concat(new[] { "lib", "tsgo" + Exe }).ToArray());
		Assert.Equal(server, NpmLanguageServerLocator.TryFindNativeBinary(new[] { root }, TypeScript));
	}

	[Fact]
	public void ATypeScriptOlderThan7_HasNoServer()
	{
		Write("typescript", "bin", "tsc");
		Write("typescript", "bin", "tsserver");
		Write("typescript", "lib", "tsc.js");
		Write("typescript", "lib", "tsserver.js");
		Assert.Null(NpmLanguageServerLocator.TryFindNativeBinary(new[] { Path.Combine(root, "missing"), root }, TypeScript));
	}

	[Fact]
	public void OnWindows_TheRootsAreTheUsersNpmFolderAndTheFoldersOfNodeOnPath()
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "The Windows layout of npm.");
		string node = Path.GetDirectoryName(Write("nodejs", "node.exe"))!;
		string other = Path.GetDirectoryName(Write("other", "git.exe"))!;
		string data = Path.Combine(root, "Roaming");
		Assert.Equal(new[] { Path.Combine(data, "npm", "node_modules"), Path.Combine(node, "node_modules") },
			NpmLanguageServerLocator.WindowsGlobalRoots(data, string.Join(';', other, node, "", node.ToUpperInvariant())));
		Assert.Contains(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "node_modules"),
			NpmLanguageServerLocator.NpmGlobalRoots());
	}
}
