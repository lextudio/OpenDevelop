using ICSharpCode.Core;
using ICSharpCode.PackageManagement;
using ICSharpCode.SharpDevelop.NuGet;
using ICSharpCode.SharpDevelop.Project.Sdk;
using System.ComponentModel.Design;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class NuGetSignatureCheckTests
{
	[Fact]
	public void SkippingTheCheckReachesARestoreAndCanBeTakenBack()
	{
		var provider = ServiceSingleton.ServiceProvider;
		string? before = Environment.GetEnvironmentVariable(NuGetSignatureCheck.VariableName);
		try {
			var services = new ServiceContainer(provider);
			var settings = new PropertyServiceImpl();
			services.AddService(typeof(ICSharpCode.Core.IPropertyService), settings);
			ServiceSingleton.ServiceProvider = services;

			// The IDE starts with the choice of an earlier session.
			settings.Set("PackageManagement.SkipSignatureCheck", true);
			NuGetSignatureCheck.Apply();
			Assert.Equal("false", Restore());

			NuGetSignatureCheck.IsSkipped = false;
			Assert.Equal(before, Restore());

			NuGetSignatureCheck.IsSkipped = true;
			Assert.Equal("false", Restore());
		} finally {
			ServiceSingleton.ServiceProvider = provider;
			Environment.SetEnvironmentVariable(NuGetSignatureCheck.VariableName, before);
		}
	}

	static string? Restore()
	{
		string root = Path.Combine(Path.GetTempPath(), "od-selected-sdk");
		var choice = new DotNetSdkService.SdkChoice {
			Sdk = new DotNetSdkInfo { Label = root, RootPath = root, DotnetExecutablePath = Path.Combine(root, "dotnet"), HighestSdkVersion = "11.0.100" },
			Version = "11.0.100",
		};
		return RestoreStartInfo.Create(choice, Path.Combine(root, "App.csproj")).Environment.TryGetValue(NuGetSignatureCheck.VariableName, out string? value) ? value : null;
	}
}
