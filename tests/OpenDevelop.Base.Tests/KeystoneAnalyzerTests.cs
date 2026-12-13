using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using OpenDevelop.Extensibility.Analyzers;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class KeystoneAnalyzerTests
{
	const string Source = """
		using System.Threading;
		using System.Threading.Tasks;
		using ICSharpCode.SharpDevelop;
		using OpenDevelop.Extensibility;
		using OpenDevelop.Extensibility.Commands;

		class Part : Command
		{
			public override CommandConfiguration CommandConfiguration => new("%X%");
			public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			{
				SD.MessageService.ShowMessage("x");
				return Task.CompletedTask;
			}
			class Nested { void M() { var w = SD.Workbench; } }
		}

		class HostComponent
		{
			void M() { SD.MessageService.ShowMessage("x"); }
		}
		""";

	[Fact]
	public async Task AddInTreeUse_IsReported_InExtensionParts_Only()
	{
		var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
			.Select(p => MetadataReference.CreateFromFile(p))
			.Append(MetadataReference.CreateFromFile(typeof(ICSharpCode.SharpDevelop.SD).Assembly.Location))
			.Append(MetadataReference.CreateFromFile(typeof(OpenDevelop.Extensibility.ExtensionPart).Assembly.Location));
		var compilation = CSharpCompilation.Create("Probe", new[] { CSharpSyntaxTree.ParseText(Source) }, references,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
		Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));

		ImmutableArray<Diagnostic> found = await compilation
			.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new AddInTreeUseAnalyzer()))
			.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

		Assert.All(found, d => Assert.Equal(AddInTreeUseAnalyzer.DiagnosticId, d.Id));
		Assert.Equal(new[] {
			"'Part' uses SD.MessageService, AddInTree's IDE-process API; use Extensibility.Shell().ShowPromptAsync",
			"'Part' uses SD.Workbench, AddInTree's IDE-process API; use Extensibility.Documents() or Shell() (tool windows, dialogs)",
		}, found.OrderBy(d => d.Location.SourceSpan.Start).Select(d => d.GetMessage()).ToArray());
	}
}
