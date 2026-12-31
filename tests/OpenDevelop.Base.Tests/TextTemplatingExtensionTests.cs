using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.TextTemplating;
using OpenDevelop.Extensibility.Hosting;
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
	public async Task FileGenerator_NamesTheProjectsTemplateInItsErrors()
	{
		// A project outside the temporary folder: Mono.TextTemplating compiles from a temporary copy, and the error must
		// still name the project's file, or the Error List would open the copy.
		string folder = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "od-t4-project-" + Guid.NewGuid().ToString("N"));
		var input = Input(folder, "<#@ template language=\"C#\" #>\n<# int x = ; #>\n");
		var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			new TextTemplatingFileGenerator().GenerateAsync(input, CancellationToken.None));
		Assert.StartsWith(input.InputFilePath + "(2,", error.Message);
	}

	[Fact]
	public async Task FileGenerator_NamesTheProjectsIncludeInItsErrors()
	{
		// The include lives in the project, outside the temporary folder Mono.TextTemplating compiles in.
		string folder = Path.Combine(AppContext.BaseDirectory, "od-t4-include-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(folder);
		try {
			string include = Path.Combine(folder, "Inc.ttinclude");
			File.WriteAllText(include, "<#+ int bad = ; #>\n");
			var input = Input(folder, "<#@ template language=\"C#\" #>\n<#@ include file=\"Inc.ttinclude\" #>\nok\n");
			var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
				new TextTemplatingFileGenerator().GenerateAsync(input, CancellationToken.None));
			Assert.StartsWith(include + "(1,", error.Message);
		} finally {
			Directory.Delete(folder, recursive: true);
		}
	}

	[Fact]
	public void TemplateErrors_InATemporaryCopy_NameTheProjectsTemplate()
	{
		string input = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "project", "Broken.tt");
		string copy = Path.Combine(Path.GetTempPath(), "t4-" + Guid.NewGuid().ToString("N"), "Broken.tt");
		Assert.Equal(input + "(2,10): error: Invalid expression term ';'",
			TextTemplatingTool.Format(new System.CodeDom.Compiler.CompilerError(copy, 2, 10, "CS1525", "Invalid expression term ';'"), input));
		// An include keeps its own name.
		string include = Path.Combine(Path.GetTempPath(), "Shared.ttinclude");
		Assert.StartsWith(include + "(1,1)",
			TextTemplatingTool.Format(new System.CodeDom.Compiler.CompilerError(include, 1, 1, "CS0103", "x"), input));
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

	/// <summary>Knows what the project builds, as the IDE does; asked for the active configuration only.</summary>
	public class OutputHost : DispatchProxy
	{
		public string TargetPath = "";

		protected override object? Invoke(MethodInfo? method, object?[]? args)
		{
			if (method!.Name != nameof(IExtensibilityHost.GetProjectConfigurationAsync) || args![1] != null || args[2] != null || args[3] != null)
				throw new NotSupportedException(method.Name);
			return Task.FromResult(new ProjectConfigurationSnapshot("Debug", "AnyCPU", null) {
				OutputGroups = [new OutputGroupSnapshot("Built", [TargetPath]) { KeyOutput = TargetPath }],
			});
		}
	}

	[Theory]
	[InlineData("<#@ assembly name=\"$(TargetDir)P.dll\" #>")]
	[InlineData("<#@ assembly name=\"$(TargetPath)\" #>")]
	[InlineData("<#@ include file=\"Refs.ttinclude\" #>")] // the placeholder is in the included file
	public async Task FileGenerator_FindsTheAssemblyTheProjectBuilds(string directive)
	{
		var ct = TestContext.Current.CancellationToken;
		string folder = Path.Combine(Path.GetTempPath(), "od-t4-" + Guid.NewGuid().ToString("N"));
		string output = Path.Combine(folder, "bin", "Debug", "net11.0");
		Directory.CreateDirectory(output);
		try {
			// Any assembly the template host does not have itself stands for the project's own.
			string built = Path.Combine(output, "P.dll");
			File.Copy(typeof(TextTemplatingExtensionTests).Assembly.Location, built);
			await File.WriteAllTextAsync(Path.Combine(folder, "Refs.ttinclude"), "<#@ assembly name=\"$(TargetDir)P.dll\" #>", ct);
			var host = (OutputHost)(object)DispatchProxy.Create<IExtensibilityHost, OutputHost>();
			host.TargetPath = built;
			var tool = new TextTemplatingFileGenerator();
			ExtensibilityHosting.AttachPart(tool, ExtensibilityHosting.CreateExtensibility((IExtensibilityHost)(object)host));
			var result = await tool.GenerateAsync(Input(folder,
				"<#@ template language=\"C#\" #>\n" + directive + "\nname <#= nameof(OpenDevelop.Base.Tests.TextTemplatingExtensionTests) #>\n"), ct);
			Assert.Contains("name TextTemplatingExtensionTests", result.Text);
		} finally {
			Directory.Delete(folder, true);
		}
	}

	[Fact]
	public async Task FileGenerator_NamesThePlaceholder_WhenTheOutputIsUnknown()
	{
		string folder = Path.Combine(Path.GetTempPath(), "od-t4-" + Guid.NewGuid().ToString("N"));
		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new TextTemplatingFileGenerator().GenerateAsync(
			Input(folder, "<#@ template language=\"C#\" #>\n<#@ assembly name=\"$(TargetDir)P.dll\" #>\nx\n"), CancellationToken.None));
		Assert.Contains("$(TargetDir)P.dll", error.Message);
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
