using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The real Roslyn host process analyses a project as what it builds: top-level statements are an error (CS8805)
/// in a library only, and an executable whose entry point the build generates reports no missing entry point.
/// </summary>
public sealed class RoslynHostOutputTypeTests : IDisposable
{
	const string TopLevelStatements = "int total = 0;\ntotal++;\n";

	readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("RoslynOutputType-");
	readonly RoslynHostProcessTransport transport;
	readonly RemoteRoslynLanguageProtocol protocol;
	readonly CancellationToken token = TestContext.Current.CancellationToken;

	public RoslynHostOutputTypeTests()
	{
		var host = Path.Combine(AppContext.BaseDirectory, "RoslynHost", "ICSharpCode.Roslyn.Host.dll");
		Assert.True(File.Exists(host), "The test build did not prepare its RoslynHost dependency: " + host);
		transport = new RoslynHostProcessTransport(host, TimeSpan.FromSeconds(60));
		protocol = new RemoteRoslynLanguageProtocol(transport);
	}

	public void Dispose()
	{
		transport.Dispose();
		directory.Delete(true);
	}

	[Theory]
	[InlineData("Exe", false)]
	[InlineData("WinExe", false)]
	[InlineData("winexe", false)]
	[InlineData("Library", true)]
	[InlineData("Module", true)]
	[InlineData("", true)]
	[InlineData(null, true)]
	public async Task TopLevelStatements_AreAnErrorOnlyOutsideAnExecutable(string? outputType, bool reported)
	{
		var source = await LoadAsync("App", outputType, TopLevelStatements);
		Assert.Equal(reported, (await DiagnosticsAsync(source)).Contains("CS8805"));
	}

	/// <summary>Changing the output type in the project options pushes a new snapshot of the same project.</summary>
	[Fact]
	public async Task ReloadingTheProject_AppliesItsNewOutputType()
	{
		var source = await LoadAsync("App", "Library", TopLevelStatements);
		Assert.Contains("CS8805", await DiagnosticsAsync(source));
		await LoadAsync("App", "Exe", TopLevelStatements);
		Assert.DoesNotContain("CS8805", await DiagnosticsAsync(source));
		await LoadAsync("App", "Library", TopLevelStatements);
		Assert.Contains("CS8805", await DiagnosticsAsync(source));
	}

	/// <summary>WPF writes Main to App.g.cs during the build, and StartupObject picks one of several.</summary>
	[Theory]
	[InlineData("C#", "class App { }")]
	[InlineData("C#", "class A { static void Main() { } } class B { static void Main() { } }")]
	[InlineData("Visual Basic", "Class App\nEnd Class")]
	public async Task AnExecutableWithoutAKnownEntryPoint_ReportsNoErrorAboutIt(string language, string text)
	{
		var executable = await LoadAsync("App", "WinExe", text, language);
		var library = await LoadAsync("Lib", "Library", text, language);
		Assert.Equal(await DiagnosticsAsync(library), await DiagnosticsAsync(executable));
	}

	[Fact]
	public async Task AnExecutableWithoutAKnownEntryPoint_StillReportsItsOtherErrors()
	{
		var source = await LoadAsync("App", "Exe", "class App { Missing value; }");
		Assert.Contains("CS0246", await DiagnosticsAsync(source));
	}

	[Fact]
	public async Task AFileWithoutAProject_IsAnalysedAsALibrary()
	{
		var source = Path.Combine(directory.FullName, "Loose.cs");
		await protocol.TextDocumentDidChangeAsync(new TextDocumentIdentifier(source), "class Loose { }", token);
		Assert.Empty(await DiagnosticsAsync(source));
	}

	/// <summary>A loose file, and a project whose references are not resolved yet, are analysed against the running .NET.</summary>
	[Theory]
	[InlineData(null, "cs", "using System; using System.Linq; class A { void M() { Console.WriteLine(new[] { 1 }.Sum() + 1.5m); } }")]
	[InlineData("C#", "cs", "using System; class A { void M() { Console.WriteLine(new System.Net.Http.HttpClient()); } }")]
	[InlineData("Visual Basic", "vb", "Class A\nSub M()\nSystem.Console.WriteLine(Microsoft.VisualBasic.Strings.Len(\"a\"))\nEnd Sub\nEnd Class\n")]
	public async Task WithoutResolvedReferences_TheFrameworkIsKnown(string? language, string extension, string text)
	{
		var source = Path.Combine(directory.FullName, "Early." + extension);
		await File.WriteAllTextAsync(source, text, token);
		if (language is null)
			await protocol.TextDocumentDidChangeAsync(new TextDocumentIdentifier(source), text, token);
		else
			await protocol.RoslynProjectLoadAsync(new LanguageServiceProjectSnapshot(ProjectPath("Early", language), language, [source], [], [], [], null, null), token);
		Assert.Empty(await DiagnosticsAsync(source));
	}

	/// <summary>Roslyn refuses a project reference to a netmodule compilation, so a module is analysed as a library.</summary>
	[Theory]
	[InlineData("Module")]
	[InlineData("Exe")]
	public async Task AProjectCanReferenceOneOfAnyOutputType(string outputType)
	{
		await LoadAsync("Target", outputType, "public class Target { public static void Execute() { } }");
		var caller = await LoadAsync("Caller", "Library", "class Caller { void Run() { Target.Execute(); } }", references: "Target");
		Assert.Empty(await DiagnosticsAsync(caller));
	}

	/// <summary>The compiler options of the project: without them the analysis reports what the build does not, or the other way round.</summary>
	[Theory]
	[InlineData(true, null, "class A { unsafe int M(int* p) => *p; }", "CS0227", false)]
	[InlineData(false, null, "class A { unsafe int M(int* p) => *p; }", "CS0227", true)]
	[InlineData(false, "enable", "class A { string M() => null; }", "CS8603", true)]
	[InlineData(false, "warnings", "class A { int M(string text) { if (text == null) { } return text.Length; } }", "CS8602", true)]
	[InlineData(false, "annotations", "class A { string? M() => null; }", "CS8632", false)]
	[InlineData(false, null, "class A { string? M() => null; }", "CS8632", true)]
	public async Task TheCompilerOptionsOfTheProjectApply(bool unsafeBlocks, string? nullable, string text, string id, bool reported)
	{
		var source = Path.Combine(directory.FullName, "Options.cs");
		await File.WriteAllTextAsync(source, text, token);
		await protocol.RoslynProjectLoadAsync(new LanguageServiceProjectSnapshot(ProjectPath("Options", "C#"), "C#", [source], References(), [], [], null, nullable) { AllowUnsafeBlocks = unsafeBlocks, TreatWarningsAsErrors = true }, token);
		Assert.Equal(reported, (await DiagnosticsAsync(source)).Contains(id));
	}

	/// <summary>Hot Reload refuses a project with errors, so a missing generated entry point must not be one.</summary>
	[Theory]
	[InlineData("public class View { public string Text() => \"v1\"; }")]
	[InlineData("new View().Text(); public class View { public string Text() => \"v1\"; }")]
	public async Task HotReload_ProducesADeltaForAnExecutable(string text)
	{
		var source = await LoadAsync("App", "Exe", text);
		// The build of the first case also compiles the generated entry point, which the host never sees.
		var trees = new List<SyntaxTree> { Parse(text) };
		if (!text.StartsWith("new", StringComparison.Ordinal))
			trees.Add(Parse("class Generated { static void Main() { } }"));
		var compilation = CSharpCompilation.Create("App", trees, References().Select(path => MetadataReference.CreateFromFile(path)),
			new CSharpCompilationOptions(OutputKind.ConsoleApplication));
		using var image = new MemoryStream();
		using var symbols = new MemoryStream();
		var emitted = compilation.Emit(image, symbols, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb), cancellationToken: token);
		Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));

		var project = new HotReloadProjectId(ProjectPath("App", "C#"), null);
		var captured = await protocol.RoslynHotReloadCaptureBaselineAsync(new HotReloadBaselineRequest(project, image.ToArray(), symbols.ToArray()), token);
		Assert.True(captured.Status == HotReloadDeltaStatus.Applied, captured.Status + ": " + captured.Diagnostic);
		await protocol.TextDocumentDidChangeAsync(new TextDocumentIdentifier(source), text.Replace("v1", "v2"), token);
		var delta = await protocol.RoslynHotReloadProduceDeltaAsync(new HotReloadDeltaRequest(project), token);
		Assert.True(delta.Status == HotReloadDeltaStatus.Applied, delta.Status + ": " + delta.Diagnostic);

		static SyntaxTree Parse(string code) => CSharpSyntaxTree.ParseText(SourceText.From(code, System.Text.Encoding.UTF8));
	}

	/// <summary>F5 right after opening a project: its references become known only after the baseline was taken.</summary>
	[Fact]
	public async Task HotReload_ProducesADelta_WhenTheReferencesWereResolvedAfterTheBaseline()
	{
		const string text = "public class View { public string Text() { return \"v1\"; } }";
		// A core library of its own, of the same name and version as the one a project for the host's .NET has.
		var coreLibrary = Path.Combine(directory.FullName, "System.Runtime.dll");
		var core = CSharpCompilation.Create("System.Runtime", [CSharpSyntaxTree.ParseText($$"""
			[assembly: System.Reflection.AssemblyVersion("{{typeof(object).Assembly.GetName().Version}}")]
			namespace System.Reflection {
				public class AssemblyVersionAttribute : Attribute { public AssemblyVersionAttribute(string version) { } }
			}
			namespace System {
				public class Object { }
				public abstract class ValueType { }
				public abstract class Enum : ValueType { }
				public class Attribute { }
				public enum AttributeTargets { All = 32767 }
				public class AttributeUsageAttribute : Attribute {
					public AttributeUsageAttribute(AttributeTargets targets) { }
					public bool AllowMultiple { get { return false; } set { } }
					public bool Inherited { get { return false; } set { } }
				}
				public class Exception { public Exception(string message) { } }
				public abstract class Delegate { }
				public abstract class MulticastDelegate : Delegate { }
				public delegate void Action<T>(T argument);
				public struct IntPtr { }
				public struct Void { }
				public struct Boolean { }
				public struct Int32 { }
				public sealed class String { }
			}
			""", cancellationToken: token)], options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(coreLibrary, cancellationToken: token);
		Assert.True(core.Success, string.Join(Environment.NewLine, core.Diagnostics));
		using var image = new MemoryStream();
		using var symbols = new MemoryStream();
		var emitted = CSharpCompilation.Create("App", [CSharpSyntaxTree.ParseText(SourceText.From(text, System.Text.Encoding.UTF8), cancellationToken: token)],
			[MetadataReference.CreateFromFile(coreLibrary)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
			.Emit(image, symbols, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb), cancellationToken: token);
		Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));

		var projectPath = ProjectPath("App", "C#");
		var source = Path.ChangeExtension(projectPath, ".cs");
		Directory.CreateDirectory(Path.GetDirectoryName(projectPath)!);
		await File.WriteAllTextAsync(source, text, token);
		Task LoadWithAsync(params string[] references) => protocol.RoslynProjectLoadAsync(
			new LanguageServiceProjectSnapshot(projectPath, "C#", [source], references, [], [], null, null) { OutputType = "Library" }, token);
		var project = new HotReloadProjectId(projectPath, null);
		await LoadWithAsync();
		var captured = await protocol.RoslynHotReloadCaptureBaselineAsync(new HotReloadBaselineRequest(project, image.ToArray(), symbols.ToArray()), token);
		Assert.True(captured.Status == HotReloadDeltaStatus.Applied, captured.Status + ": " + captured.Diagnostic);

		// Still without references: a reason to try again, not to restart the application
		await protocol.TextDocumentDidChangeAsync(new TextDocumentIdentifier(source), text.Replace("v1", "v2"), token);
		var early = await protocol.RoslynHotReloadProduceDeltaAsync(new HotReloadDeltaRequest(project, null, PreviousDeltaApplied: false), token);
		Assert.Equal(HotReloadDeltaStatus.Failed, early.Status);
		Assert.Contains("references are not loaded yet", early.Diagnostic);

		await LoadWithAsync(coreLibrary);
		foreach (var version in new[] { "v2", "v3" }) {
			await protocol.TextDocumentDidChangeAsync(new TextDocumentIdentifier(source), text.Replace("v1", version), token);
			var delta = await protocol.RoslynHotReloadProduceDeltaAsync(new HotReloadDeltaRequest(project, null, PreviousDeltaApplied: version == "v3"), token);
			Assert.True(delta.Status == HotReloadDeltaStatus.Applied, delta.Status + ": " + delta.Diagnostic);
		}
	}

	[Fact]
	public void WithSolutionDirectory_KeepsTheOutputType()
	{
		var snapshot = new LanguageServiceProjectSnapshot("App.csproj", "C#", [], [], [], [], null, null) { OutputType = "Exe" };
		Assert.Equal("Exe", snapshot.WithSolutionDirectory("folder").OutputType);
	}

	string ProjectPath(string name, string language) =>
		Path.Combine(directory.FullName, name, name + (language == "C#" ? ".csproj" : ".vbproj"));

	async Task<string> LoadAsync(string name, string? outputType, string text, string language = "C#", string? references = null)
	{
		var project = ProjectPath(name, language);
		var source = Path.ChangeExtension(project, language == "C#" ? ".cs" : ".vb");
		Directory.CreateDirectory(Path.GetDirectoryName(project)!);
		await File.WriteAllTextAsync(source, text, token);
		await protocol.RoslynProjectLoadAsync(new LanguageServiceProjectSnapshot(project, language, [source], References(),
			references is null ? [] : [ProjectPath(references, "C#")], [], null, null) { OutputType = outputType }, token);
		return source;
	}

	/// <summary>The ids of the errors the editor shows for the file.</summary>
	async Task<string[]> DiagnosticsAsync(string source)
	{
		var result = await protocol.TextDocumentDiagnosticsAsync(new TextDocumentIdentifier(source), token);
		return result.Value.Where(diagnostic => diagnostic.Severity == ICSharpCode.SharpDevelop.LanguageServices.DiagnosticSeverity.Error)
			.Select(diagnostic => diagnostic.Id).ToArray();
	}

	static string[] References() => ManagedReferences.TrustedPlatform().ToArray();
}
