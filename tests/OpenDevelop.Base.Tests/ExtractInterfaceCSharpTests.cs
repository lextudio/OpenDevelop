using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using DocumentId = ICSharpCode.SharpDevelop.LanguageServices.DocumentId;

namespace OpenDevelop.Base.Tests;

/// <summary>The project builds after Extract Interface: the class and its interface are compiled together.</summary>
public sealed class ExtractInterfaceCSharpTests : IDisposable
{
	readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("ExtractCS-");

	public void Dispose() => directory.Delete(true);

	async Task<(string Interface, string Class)> ExtractAsync(string source, bool comments = false, bool nullable = true)
	{
		var token = TestContext.Current.CancellationToken;
		var file = Path.Combine(directory.FullName, "Foo.cs");
		await File.WriteAllTextAsync(file, source, token);
		using var service = new CSharpVBLanguageService();
		await service.LoadProjectAsync(new LanguageServiceProjectSnapshot(Path.Combine(directory.FullName, "F2.csproj"), "C#", [file],
			ManagedReferences.TrustedPlatform().ToArray(), [], [], null, nullable ? "enable" : null) { OutputType = "Library", AllowUnsafeBlocks = true }, token);
		var id = new DocumentId(file);
		await service.UpsertDocumentAsync(id, source, token);
		var offset = source.IndexOf(" Foo", StringComparison.Ordinal) + 1;
		var info = await service.GetExtractInterfaceInfoAsync(id, offset, token);

		var result = await service.ExtractInterfaceAsync(id, offset, "IFoo", info!.Members.Select(m => m.Id).ToArray(), true, comments, token);

		var edit = Assert.Single(Assert.Single(result!.Edits).Value);
		Assert.Equal(edit.Span.Start, edit.Span.End);
		var changed = source.Insert(source.Split('\n').Take(edit.Span.Start.Line - 1).Sum(line => line.Length + 1) + edit.Span.Start.Column - 1, edit.NewText);
		var compilation = CSharpCompilation.Create("F2", [CSharpSyntaxTree.ParseText(changed, cancellationToken: token), CSharpSyntaxTree.ParseText(result.InterfaceFileContent, cancellationToken: token)],
			ManagedReferences.TrustedPlatform().Select(path => MetadataReference.CreateFromFile(path)),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: nullable ? NullableContextOptions.Enable : NullableContextOptions.Disable));
		// The warnings CS8... say that the class and the interface differ in what can be null.
		var errors = compilation.GetDiagnostics(token).Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error
			|| d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Warning && d.Id.StartsWith("CS8", StringComparison.Ordinal));
		Assert.True(!errors.Any(), string.Join("\n", errors) + "\n" + result.InterfaceFileContent + "\n" + changed);
		return (result.InterfaceFileContent.Replace("\r\n", "\n"), changed);
	}

	[Theory]
	[InlineData("int P { get; private set; }", "int P { get; }")]
	[InlineData("int P { get; init; }", "int P { get; init; }")]
	[InlineData("int P { private get; set; }", "int P { set; }")]
	[InlineData("required string P { get; set; }", "string P { get; set; }")]
	[InlineData("string? P => null;", "string? P { get; }")]
	[InlineData("string this[int i, string? key = null] { get => \"\"; private set { } }", "string this[int i, string? key = null] { get; }")]
	[InlineData("int[,] M(string[][,] a) => null!;", "int[,] M(string[][,] a);")]
	[InlineData("void M(ref int a, out string b, in long c, ref readonly int d, params string[] e) => b = \"\";", "void M(ref int a, out string b, in long c, ref readonly int d, params string[] e);")]
	[InlineData("void M(params System.ReadOnlySpan<int> a) { }", "void M(params System.ReadOnlySpan<int> a);")]
	[InlineData("void M(int a = -1, string? b = null, string c = \"x\\\"y\", bool d = true, decimal e = 1.5m, float f = 0.5f, char g = 'c', long h = 7)\n{ }",
		"void M(int a = -1, string? b = null, string c = \"x\\\"y\", bool d = true, decimal e = 1.5M, float f = 0.5F, char g = 'c', long h = 7L);")]
	[InlineData("void M(System.DayOfWeek a = System.DayOfWeek.Friday, System.DayOfWeek? b = System.DayOfWeek.Monday, System.DayOfWeek? c = null, int? d = 5, System.Guid e = default, int f = int.MaxValue, double g = double.NaN, System.AttributeTargets h = System.AttributeTargets.Class | System.AttributeTargets.Enum, System.DayOfWeek i = (System.DayOfWeek)(-1)) { }",
		"void M(System.DayOfWeek a = System.DayOfWeek.Friday, System.DayOfWeek? b = System.DayOfWeek.Monday, System.DayOfWeek? c = null, int? d = 5, System.Guid e = default, int f = System.Int32.MaxValue, double g = System.Double.NaN, System.AttributeTargets h = System.AttributeTargets.Class | System.AttributeTargets.Enum, System.DayOfWeek i = (System.DayOfWeek)(-1));")]
	[InlineData("T M<T, U, V>(T a, U b, V? c) where T : class?, System.IDisposable?, new() where U : unmanaged where V : struct => a;",
		"T M<T, U, V>(T a, U b, V? c) where T : class?, System.IDisposable?, new() where U : unmanaged where V : struct;")]
	[InlineData("void M<T>(System.Collections.Generic.Dictionary<string, T?> a) where T : notnull { }", "void M<T>(System.Collections.Generic.Dictionary<string, T?> a) where T : notnull;")]
	[InlineData("void M<T>(T a) where T : allows ref struct { }", "void M<T>(T a) where T : allows ref struct;")]
	[InlineData("ref int M(int[] a) => ref a[0];", "ref int M(int[] a);")]
	[InlineData("ref readonly int P => ref System.Runtime.CompilerServices.Unsafe.NullRef<int>();", "ref readonly int P { get; }")]
	[InlineData("event System.EventHandler? E { add { } remove { } }", "event System.EventHandler? E;")]
	[InlineData("(int A, string? B) M() => default;", "(int A, string? B) M();")]
	[InlineData("async System.Threading.Tasks.Task<string?> M() { await System.Threading.Tasks.Task.Yield(); return null; }", "System.Threading.Tasks.Task<string?> M();")]
	[InlineData("void @lock(int @event) { }", "void @lock(int @event);")]
	[InlineData("unsafe int* M(int* a) => a;", "unsafe int* M(int* a);")]
	[InlineData("override string ToString() => \"\";", "string ToString();")]
	public async Task AMemberIsWrittenAsTheClassImplementsIt(string member, string expected)
	{
		var (text, _) = await ExtractAsync("public class Foo\n{\npublic " + member + "\n}\n");

		Assert.Equal("public interface IFoo\n{\n\t" + expected + "\n}\n", text);
	}

	[Fact]
	public async Task TheTypeParametersOfTheClassGoWithTheirMembers()
	{
		var (text, changed) = await ExtractAsync("using System;\nnamespace N;\npublic class Foo<T, U> : IDisposable where T : class, new() where U : struct\n{\n  public void Dispose() { }\n  public T[] M(U? a) => [];\n}\n");
		Assert.Contains("\tpublic interface IFoo<T, U> where T : class, new() where U : struct\n\t{\n\t\tvoid Dispose();\n\t\tT[] M(U? a);\n\t}\n", text);
		Assert.Contains(": IDisposable, IFoo<T, U> where", changed);

		(text, changed) = await ExtractAsync("public class Foo<T>\n{\n  public void M() { }\n}\n");
		Assert.StartsWith("public interface IFoo\n", text);
		Assert.Contains("class Foo<T> : IFoo\n", changed);
	}

	[Fact]
	public async Task TheInterfaceOfAnInternalClassShowsItsInternalTypes()
	{
		var (text, _) = await ExtractAsync("class Other { }\nclass Foo\n{\n  public Other? M() => null;\n}\n");

		Assert.StartsWith("internal interface IFoo\n", text);
	}

	[Theory]
	[InlineData("public record Foo(int X, string? Y)\n{\n  public void M() { }\n}\n", "void M();", "int X { get; init; }", "string? Y { get; init; }")]
	[InlineData("public record Foo(int X);\n", "int X { get; init; }")]
	public async Task ARecordGivesWhatTheUserWrote(string source, params string[] expected)
	{
		var (text, _) = await ExtractAsync(source);

		Assert.Equal(expected.Order(), text.Split('\n').Where(line => line.StartsWith('\t')).Select(line => line.Trim()).Order());
	}

	/// <summary>A file can turn the annotations on or off for itself.</summary>
	[Theory]
	[InlineData("#nullable enable\n", false)]
	[InlineData("#nullable disable\n", true)]
	public async Task TheInterfaceHasTheNullableContextOfTheClass(string directive, bool project)
	{
		var type = project ? "string" : "string?";
		var (text, _) = await ExtractAsync(directive + "public class Foo\n{\n  public " + type + " M(" + type + " a) => a;\n}\n", nullable: project);

		Assert.StartsWith(directive, text);
	}

	[Fact]
	public async Task TheCommentOfAMemberIsWrittenBeforeIt()
	{
		var (text, _) = await ExtractAsync("global using System.IO;\nnamespace N.@event\n{\n    public class Foo\n    {\n        /// <summary>One.\n        /// Two.</summary>\n        public void M() { }\n    }\n}\n", comments: true);

		Assert.Equal("namespace N.@event\n{\n\tpublic interface IFoo\n\t{\n\t\t/// <summary>One.\n\t\t/// Two.</summary>\n\t\tvoid M();\n\t}\n}\n", text);
	}
}
