using ICSharpCode.PackageManagement;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project.Sdk;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class RestoreStartInfoTests : IDisposable
{
	public RestoreStartInfoTests() => SD.InitializeForUnitTests(); // on Windows the program that restores is a setting

	public void Dispose() => SD.TearDownForUnitTests();

	static readonly string[] Inherited = { "DOTNET_ROOT", "DOTNET_HOST_PATH", "MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBUILD_EXE_PATH", "DOTNET_ROOT_ARM64" };

	static DotNetSdkService.SdkChoice Choice(string root) => new() {
		Sdk = new DotNetSdkInfo {
			Label = root, RootPath = root,
			DotnetExecutablePath = Path.Combine(root, "dotnet"),
			HighestSdkVersion = "10.0.100",
		},
		Version = "10.0.100",
	};

	[Fact]
	public void UsesTheSelectedSdksAbsoluteDotnetAndReplacesInheritedToolsetVariables()
	{
		string selected = Path.Combine(Path.GetTempPath(), "od-selected-sdk");
		string project = Path.Combine(Path.GetTempPath(), "od-restore", "App", "App.csproj");
		var saved = Inherited.ToDictionary(name => name, Environment.GetEnvironmentVariable);
		try {
			foreach (string name in Inherited)
				Environment.SetEnvironmentVariable(name, "/opt/homebrew/inherited");

			var startInfo = RestoreStartInfo.Create(Choice(selected), project);

			Assert.Equal(Path.Combine(selected, "dotnet"), startInfo.FileName);
			Assert.True(Path.IsPathRooted(startInfo.FileName));
			Assert.Equal(new[] { "restore", project }, startInfo.ArgumentList);
			Assert.Equal(Path.GetDirectoryName(project), startInfo.WorkingDirectory);
			Assert.Equal(selected, startInfo.Environment["DOTNET_ROOT"]);
			Assert.Equal(Path.Combine(selected, "dotnet"), startInfo.Environment["DOTNET_HOST_PATH"]);
			Assert.Equal(Path.Combine(selected, "sdk", "10.0.100", "Sdks"), startInfo.Environment["MSBuildSDKsPath"]);
			// Everything else the IDE process or shell exported is dropped, not spliced into the selected host.
			Assert.False(startInfo.Environment.ContainsKey("MSBuildExtensionsPath"));
			Assert.False(startInfo.Environment.ContainsKey("MSBUILD_EXE_PATH"));
			Assert.False(startInfo.Environment.ContainsKey("DOTNET_ROOT_ARM64"));
			Assert.DoesNotContain(startInfo.Environment, pair => pair.Value == "/opt/homebrew/inherited");
		} finally {
			foreach (var pair in saved)
				Environment.SetEnvironmentVariable(pair.Key, pair.Value);
		}
	}
}
