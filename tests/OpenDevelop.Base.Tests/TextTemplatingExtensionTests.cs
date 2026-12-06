using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.TextTemplating;
using OpenDevelop.Extensibility.Workspaces;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The T4 extension's custom tools: text in, text out, as they run in the add-in host process.
public sealed class TextTemplatingExtensionTests
{
	static CustomToolInput Input(string folder, string text, string ns = "P.Root") =>
		new(Path.Combine(folder, "Generated.tt"), text, ns, "C#", ".cs") {
			ProjectFilePath = Path.Combine(folder, "P.csproj"),
			SolutionFilePath = Path.Combine(folder, "P.slnx"),
		};

	[Fact]
	public async Task FileGenerator_RunsTheTemplate_WithItsOutputExtension()
	{
		string folder = Path.Combine(Path.GetTempPath(), "od-t4-" + Guid.NewGuid().ToString("N"));
		var output = await new TextTemplatingFileGenerator().GenerateAsync(Input(folder,
			"<#@ template language=\"C#\" #>\n<#@ output extension=\".txt\" #>\nanswer <#= 6 * 7 #>\n"),
			CancellationToken.None);
		Assert.Equal(".txt", output.FileNameSuffix);
		Assert.Contains("answer 42", output.Text);
		output.Validate();

		// No output directive: the project's code file extension.
		output = await new TextTemplatingFileGenerator().GenerateAsync(Input(folder, "<#@ template language=\"C#\" #>\nclass A { }\n"), CancellationToken.None);
		Assert.Equal(".cs", output.FileNameSuffix);
		Assert.Contains("class A { }", output.Text);
	}

	[Fact]
	public async Task FileGenerator_FailsWithTheTemplatesErrors()
	{
		string folder = Path.Combine(Path.GetTempPath(), "od-t4-" + Guid.NewGuid().ToString("N"));
		var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			new TextTemplatingFileGenerator().GenerateAsync(Input(folder, "<#@ template language=\"C#\" #>\n<# int x = ; #>\n"), CancellationToken.None));
		Assert.Contains("error", error.Message);
		Assert.Contains("Generated.tt", error.Message);
	}

	[Fact]
	public async Task FileGenerator_ResolvesProjectPlaceholdersInIncludes()
	{
		string folder = Path.Combine(Path.GetTempPath(), "od-t4-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(folder);
		try {
			await File.WriteAllTextAsync(Path.Combine(folder, "Shared.ttinclude"), "included text", TestContext.Current.CancellationToken);
			var output = await new TextTemplatingFileGenerator().GenerateAsync(Input(folder,
				"<#@ template language=\"C#\" #>\n<#@ include file=\"$(ProjectDir)Shared.ttinclude\" #>\n"), CancellationToken.None);
			Assert.Contains("included text", output.Text);
		} finally {
			Directory.Delete(folder, true);
		}
	}

	[Fact]
	public async Task Preprocessor_WritesAClassNamedAfterTheTemplate()
	{
		string folder = Path.Combine(Path.GetTempPath(), "od-t4-" + Guid.NewGuid().ToString("N"));
		var output = await new TextTemplatingFilePreprocessor().GenerateAsync(Input(folder, "<#@ template language=\"C#\" #>\nHello <#= 1 #>\n", "My.Ns"), CancellationToken.None);
		Assert.Equal(".cs", output.FileNameSuffix);
		Assert.Contains("namespace My.Ns", output.Text);
		Assert.Contains("class Generated", output.Text);
		Assert.Contains("TransformText", output.Text);
	}
}
