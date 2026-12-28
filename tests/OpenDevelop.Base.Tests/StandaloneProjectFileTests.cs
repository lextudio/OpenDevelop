using System.IO;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Project;

using OpenDevelop.Extensibility;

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
	[InlineData("<Project Sdk='LeXtudio.Translation.Sdk/0.1.0' />", true)]
	[InlineData("<Project><Sdk Name='LeXtudio.Translation.Sdk' Version='0.1.0' /></Project>", true)]
	[InlineData("<Project><Import Project='../externals/translation-sdk/src/LeXtudio.Translation.Sdk/Sdk/Sdk.props' /><Import Project='..\\LeXtudio.Translation.Sdk\\Sdk\\Sdk.targets' /></Project>", true)]
	[InlineData("<Project><Sdk /></Project>", false)]
	[InlineData("<Project Sdk='LeXtudio.Translation.Sdk;Microsoft.NET.Sdk' />", false)]
	[InlineData("<Project Sdk='LeXtudio.Translation.Sdk'><Import Project='Other.targets' /></Project>", false)]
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

	/// <summary>The commands for packages, references and running show for every other project.</summary>
	[Theory]
	[InlineData("<Project />", "true")]
	[InlineData("<Project Sdk='Microsoft.NET.Sdk' />", "false")]
	public void ItsMenuHasNoCommandsForAProgram(string xml, string standalone)
	{
		var file = Path.GetTempFileName();
		try {
			File.WriteAllText(file, xml);
			var project = FileChangeWatcherTests.Answering<IProject>.Create((name, _) => name == "get_FileName" ? FileName.Create(file) : null);
			Assert.Equal(standalone, ShellContextKey.GetValue(ShellContextKey.IsStandaloneProject.Name, project));
		} finally {
			File.Delete(file);
		}
		var hidden = Assert.Single(ShellExtension.ProjectHasProgram.Operands);
		Assert.Equal((ActivationConstraintKind.Not, ShellContextKey.IsStandaloneProject.Name, "^true$"), (ShellExtension.ProjectHasProgram.Kind, hidden.Key, hidden.Pattern));
	}
}
