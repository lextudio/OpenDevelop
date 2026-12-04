using System.Runtime.InteropServices;
using ICSharpCode.AspNetCore.AddIn;
using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class RegisterRazorLanguageServiceCommandTests
{
	[Theory]
	[InlineData(true, false, "win-x64", Architecture.X64)]
	[InlineData(true, false, "win-arm64", Architecture.Arm64)]
	[InlineData(false, true, "osx-x64", Architecture.X64)]
	[InlineData(false, true, "osx-arm64", Architecture.Arm64)]
	[InlineData(false, false, "linux-arm64", Architecture.Arm64)]
	[InlineData(false, false, "linux-x64", Architecture.X64)]
	public void SelectsPublishedRuntimeIdentifier(bool windows, bool osx, string expected, Architecture architecture)
	{
		Assert.Equal(expected, RegisterRazorLanguageServiceCommand.GetRuntimeIdentifier(windows, osx, architecture));
	}

	[Fact]
	public void FindsNearestProjectWorkspaceRoot()
	{
		var root = Path.Combine(Path.GetTempPath(), "RazorWorkspace-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(Path.Combine(root, "Pages", "Nested"));
		File.WriteAllText(Path.Combine(root, "Demo.csproj"), "<Project />");
		try { Assert.Equal(root, RegisterRazorLanguageServiceCommand.FindWorkspaceRoot(Path.Combine(root, "Pages", "Nested", "Index.razor"))); }
		finally { Directory.Delete(root, true); }
	}

	[Fact]
	public void FindsPayloadInAncestorDeploymentRoot()
	{
		var root = Path.Combine(Path.GetTempPath(), "RazorDeploy-" + Guid.NewGuid().ToString("N"));
		var payload = Path.Combine(root, "AddIns", "LanguageServices", "RazorLanguageServer");
		var bin = Path.Combine(root, "src", "AddIns", "BackendBindings", "AspNetCore", "bin", "Debug");
		Directory.CreateDirectory(payload); Directory.CreateDirectory(bin);
		File.WriteAllText(Path.Combine(payload, RazorLanguageServerPayload.ManifestFileName), "{}");
		try { Assert.Equal(payload, RegisterRazorLanguageServiceCommand.FindDeployedPayload(bin)); }
		finally { Directory.Delete(root, true); }
	}
}
