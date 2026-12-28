using System.IO;

using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class StandaloneProjectFileTests
{
	/// <summary>Only such a project opens with a .slnx instead of a .sln, and without a restore.</summary>
	[Theory]
	[InlineData("<Project><ItemGroup><TranslationSource Include='a.resx' /></ItemGroup><Target Name='Build' /></Project>", true)]
	[InlineData("<Project Sdk='Microsoft.NET.Sdk' />", false)]
	[InlineData("<Project><Sdk Name='Microsoft.NET.Sdk' /></Project>", false)]
	[InlineData("<Project><Import Project='Sdk.props' Sdk='Microsoft.NET.Sdk' /></Project>", false)]
	[InlineData("<Project xmlns='http://schemas.microsoft.com/developer/msbuild/2003'><ImportGroup><Import Project='$(MSBuildToolsPath)/Microsoft.CSharp.targets' /></ImportGroup></Project>", false)]
	[InlineData("<Project>", false)]
	public void HasNoSdkAndNoImport(string xml, bool standalone)
	{
		var file = Path.GetTempFileName();
		try {
			File.WriteAllText(file, xml);
			Assert.Equal(standalone, StandaloneProjectFile.Is(file));
		} finally {
			File.Delete(file);
		}
		Assert.False(StandaloneProjectFile.Is(file));
	}
}
