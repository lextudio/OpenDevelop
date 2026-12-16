using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The real Roslyn host process analyses Visual Basic with the options the project's build passes.</summary>
public sealed class RoslynHostVisualBasicOptionsTests : IDisposable
{
	readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("RoslynVisualBasic-");
	readonly RoslynHostProcessTransport transport = new(Path.Combine(AppContext.BaseDirectory, "RoslynHost", "ICSharpCode.Roslyn.Host.dll"), TimeSpan.FromSeconds(60));
	readonly CancellationToken token = TestContext.Current.CancellationToken;

	public void Dispose()
	{
		transport.Dispose();
		directory.Delete(true);
	}

	// What the .NET SDK evaluates for a console project.
	static readonly Dictionary<string, string> sdk = new() {
		["RootNamespace"] = "Demo", ["OptionStrict"] = "Off", ["OptionExplicit"] = "On", ["OptionInfer"] = "On", ["OptionCompare"] = "Binary",
		["FinalDefineConstants"] = "CONFIG=\"Debug\",DEBUG=-1,TRACE=-1,_MyType=\"Empty\""
	};
	static readonly string[] imports = ["Microsoft.VisualBasic", "System", "System.Collections.Generic", "System.Linq"];

	[Theory]
	[InlineData("Console.WriteLine(\"a\")", "")]
	[InlineData("Console.WriteLine(Len(\"a\") + New List(Of Integer)().Count)", "")]
	[InlineData("Console.WriteLine(\"a\".Len)", "BC30456")]
	[InlineData("Dim kept As Demo.Program = Nothing", "")]
	[InlineData("#If DEBUG AndAlso CONFIG = \"Debug\" Then\nMissing()\n#End If", "BC30451")]
	[InlineData("Dim number As Integer = \"1\"", "")]
	[InlineData("Dim number As Integer = \"1\"", "BC30512", "OptionStrict", "On")]
	[InlineData("undeclared = 1", "BC30451")]
	[InlineData("undeclared = 1", "", "OptionExplicit", "Off")]
	public async Task TheFileIsAnalysedAsTheBuildCompilesIt(string statement, string errors, string? option = null, string? value = null)
	{
		var properties = new Dictionary<string, string>(sdk);
		if (option is not null)
			properties[option] = value!;
		string source = Path.Combine(directory.FullName, "Program.vb");
		await File.WriteAllTextAsync(source, "Class Program\nShared Sub Main()\n" + statement + "\nEnd Sub\nEnd Class\n", token);
		var protocol = new RemoteRoslynLanguageProtocol(transport);
		var snapshot = new LanguageServiceProjectSnapshot(Path.Combine(directory.FullName, "Demo.vbproj"), "Visual Basic", [source],
			ManagedReferences.TrustedPlatform().ToArray(), [], [], null, null) {
			OutputType = "Exe", VisualBasicOptions = LanguageServiceProjectSnapshotFactory.VisualBasicOptions("Visual Basic", properties.GetValueOrDefault, imports)
		};
		await protocol.RoslynProjectLoadAsync(snapshot.WithSolutionDirectory(directory.FullName), token);

		var result = await protocol.TextDocumentDiagnosticsAsync(new TextDocumentIdentifier(source), token);

		Assert.Equal(errors, string.Join(",", result.Value.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id)));
	}

	[Fact]
	public void CSharpHasNoVisualBasicOptions() =>
		Assert.Empty(LanguageServiceProjectSnapshotFactory.VisualBasicOptions("C#", sdk.GetValueOrDefault, imports));
}
