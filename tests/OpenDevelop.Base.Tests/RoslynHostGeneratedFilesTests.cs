using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The real Roslyn host process analyses a window together with the code the build generates from its XAML, reads that
/// code again after each build, and never treats it as the user's own source.
/// </summary>
public sealed class RoslynHostGeneratedFilesTests : IDisposable
{
	const string Window = "public partial class MainWindow { public MainWindow() { InitializeComponent(); } public string Text() => \"v1\"; }";
	const string Generated = "public partial class MainWindow { void InitializeComponent() { Text(); } }";

	readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("RoslynGenerated-");
	readonly RoslynHostProcessTransport transport;
	readonly RemoteRoslynLanguageProtocol protocol;
	readonly CancellationToken token = TestContext.Current.CancellationToken;
	readonly string project, source, generated;

	public RoslynHostGeneratedFilesTests()
	{
		var host = Path.Combine(AppContext.BaseDirectory, "RoslynHost", "ICSharpCode.Roslyn.Host.dll");
		Assert.True(File.Exists(host), "The test build did not prepare its RoslynHost dependency: " + host);
		transport = new RoslynHostProcessTransport(host, TimeSpan.FromSeconds(60));
		protocol = new RemoteRoslynLanguageProtocol(transport);
		project = Path.Combine(directory.FullName, "App.csproj");
		source = Path.Combine(directory.FullName, "MainWindow.xaml.cs");
		generated = Path.Combine(directory.FullName, "obj", "MainWindow.g.cs");
		Directory.CreateDirectory(Path.GetDirectoryName(generated)!);
		File.WriteAllText(source, Window);
	}

	public void Dispose()
	{
		transport.Dispose();
		directory.Delete(true);
	}

	[Fact]
	public async Task EachLoad_ReadsWhatTheLastBuildGenerated()
	{
		await LoadAsync();
		Assert.Equal(["CS0103"], await DiagnosticsAsync()); // not built yet

		File.WriteAllText(generated, Generated);
		await LoadAsync();
		Assert.Empty(await DiagnosticsAsync());

		// A named element appears under the same path after the next build.
		File.WriteAllText(source, Window.Replace("\"v1\"", "button"));
		await protocol.TextDocumentDidChangeAsync(new TextDocumentIdentifier(source), File.ReadAllText(source), token);
		Assert.Equal(["CS0103"], await DiagnosticsAsync());
		File.WriteAllText(generated, Generated.Replace("{ void", "{ string button = \"\"; void"));
		await LoadAsync();
		Assert.Empty(await DiagnosticsAsync());

		File.Delete(generated); // a clean
		await LoadAsync();
		Assert.Contains("CS0103", await DiagnosticsAsync());
	}

	[Fact]
	public async Task RenameAndGoToDefinition_LeaveTheGeneratedFileAlone()
	{
		File.WriteAllText(generated, Generated);
		await LoadAsync();

		var edits = (await protocol.TextDocumentRenameAsync(new TextDocumentIdentifier(source), Window.IndexOf("Text()", StringComparison.Ordinal), "Caption", token)).Value;
		Assert.Equal([source], edits.Keys);

		var type = (await protocol.TextDocumentDefinitionAsync(new TextDocumentIdentifier(source), Window.IndexOf("MainWindow", StringComparison.Ordinal), token)).Value;
		Assert.Equal([source], type.Select(target => target.FileName));
		var method = (await protocol.TextDocumentDefinitionAsync(new TextDocumentIdentifier(source), Window.IndexOf("InitializeComponent", StringComparison.Ordinal), token)).Value;
		Assert.Equal([generated], method.Select(target => target.FileName));
	}

	/// <summary>A launch captures its baseline right after the build, possibly before the push that follows the build.</summary>
	[Fact]
	public async Task HotReloadBaseline_UsesTheCodeOfTheBuildThatJustEnded()
	{
		File.WriteAllText(generated, Generated);
		await LoadAsync();
		var rebuilt = Generated.Replace("{ void", "{ string button = \"\"; void");
		File.WriteAllText(generated, rebuilt);

		var compilation = CSharpCompilation.Create("App", [Parse(Window), Parse(rebuilt)], ManagedReferences.TrustedPlatform().Select(path => MetadataReference.CreateFromFile(path)),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
		using var image = new MemoryStream();
		using var symbols = new MemoryStream();
		Assert.True(compilation.Emit(image, symbols, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb), cancellationToken: token).Success);
		var id = new HotReloadProjectId(project, null);
		var captured = await protocol.RoslynHotReloadCaptureBaselineAsync(new HotReloadBaselineRequest(id, image.ToArray(), symbols.ToArray()), token);
		Assert.True(captured.Status == HotReloadDeltaStatus.Applied, captured.Status + ": " + captured.Diagnostic);

		await LoadAsync();
		var unchanged = await protocol.RoslynHotReloadProduceDeltaAsync(new HotReloadDeltaRequest(id), token);
		Assert.Equal(HotReloadDeltaStatus.NoChanges, unchanged.Status);
		await protocol.TextDocumentDidChangeAsync(new TextDocumentIdentifier(source), Window.Replace("v1", "v2"), token);
		var delta = await protocol.RoslynHotReloadProduceDeltaAsync(new HotReloadDeltaRequest(id), token);
		Assert.True(delta.Status == HotReloadDeltaStatus.Applied, delta.Status + ": " + delta.Diagnostic);

		static SyntaxTree Parse(string code) => CSharpSyntaxTree.ParseText(SourceText.From(code, System.Text.Encoding.UTF8));
	}

	[Theory]
	[InlineData("C#", ".g.cs")]
	[InlineData("Visual Basic", ".g.vb")]
	public void XamlGeneratedFileNames_FollowTheMarkupCompiler(string language, string extension)
	{
		var root = directory.FullName;
		var names = LanguageServiceProjectSnapshotFactory.XamlGeneratedFileNames(root, "obj\\Debug/net10.0-windows/", language,
			["App.xaml", "Views\\Pane.View.xaml", Path.Combine("..", "Shared", "Linked.xaml")]);
		var output = Path.Combine(root, "obj", "Debug", "net10.0-windows");
		Assert.Equal([Path.Combine(output, "App" + extension), Path.Combine(output, "Views", "Pane.View" + extension), Path.Combine(output, "Linked" + extension)], names);
		Assert.Empty(LanguageServiceProjectSnapshotFactory.XamlGeneratedFileNames(root, "", language, ["App.xaml"]));
	}

	[Fact]
	public void WithSolutionDirectory_KeepsTheGeneratedFiles() =>
		Assert.Equal([generated], Snapshot().WithSolutionDirectory("folder").GeneratedFileNames);

	LanguageServiceProjectSnapshot Snapshot() => new(project, "C#", [source], ManagedReferences.TrustedPlatform().ToArray(), [], [], null, null) {
		GeneratedFileNames = [generated]
	};

	Task LoadAsync() => protocol.RoslynProjectLoadAsync(Snapshot(), token);

	async Task<string[]> DiagnosticsAsync()
	{
		var result = await protocol.TextDocumentDiagnosticsAsync(new TextDocumentIdentifier(source), token);
		return result.Value.Where(diagnostic => diagnostic.Severity == ICSharpCode.SharpDevelop.LanguageServices.DiagnosticSeverity.Error)
			.Select(diagnostic => diagnostic.Id).ToArray();
	}
}
