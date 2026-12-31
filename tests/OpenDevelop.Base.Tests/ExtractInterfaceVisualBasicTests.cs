using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.VisualBasic;
using Xunit;
using DocumentId = ICSharpCode.SharpDevelop.LanguageServices.DocumentId;

namespace OpenDevelop.Base.Tests;

/// <summary>The project builds after Extract Interface: the class and its interface are compiled together.</summary>
public sealed class ExtractInterfaceVisualBasicTests : IDisposable
{
	readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("ExtractVB-");

	public void Dispose() => directory.Delete(true);

	async Task<(string Interface, string Class)> ExtractAsync(string source, string rootNamespace = "F2", bool comments = false, int members = -1)
	{
		var token = TestContext.Current.CancellationToken;
		var file = Path.Combine(directory.FullName, "Foo.vb");
		await File.WriteAllTextAsync(file, source, token);
		using var service = new CSharpVBLanguageService();
		await service.LoadProjectAsync(new LanguageServiceProjectSnapshot(Path.Combine(directory.FullName, "F2.vbproj"), "Visual Basic", [file],
			ManagedReferences.TrustedPlatform().ToArray(), [], [], null, null) {
			OutputType = "Library", VisualBasicOptions = new Dictionary<string, string> { ["RootNamespace"] = rootNamespace, ["OptionStrict"] = "On" }
		}, token);
		var id = new DocumentId(file);
		await service.UpsertDocumentAsync(id, source, token);
		var offset = source.IndexOf("Class Foo", StringComparison.Ordinal) + 6;
		var info = await service.GetExtractInterfaceInfoAsync(id, offset, token);
		if (members >= 0)
			Assert.Equal(members, info!.Members.Count);

		var result = await service.ExtractInterfaceAsync(id, offset, "IFoo", info!.Members.Select(m => m.Id).ToArray(), true, comments, token);

		var lines = source.Split('\n');
		var changed = source;
		foreach (var edit in Assert.Single(result!.Edits).Value.OrderByDescending(e => e.Span.Start.Line).ThenByDescending(e => e.Span.Start.Column)) {
			Assert.Equal(edit.Span.Start, edit.Span.End);
			changed = changed.Insert(lines.Take(edit.Span.Start.Line - 1).Sum(line => line.Length + 1) + edit.Span.Start.Column - 1, edit.NewText);
		}
		var compilation = VisualBasicCompilation.Create("F2", [VisualBasicSyntaxTree.ParseText(changed, cancellationToken: token), VisualBasicSyntaxTree.ParseText(result.InterfaceFileContent, cancellationToken: token)],
			ManagedReferences.TrustedPlatform().Select(path => MetadataReference.CreateFromFile(path)),
			new VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary, rootNamespace: rootNamespace, optionStrict: OptionStrict.On));
		var errors = compilation.GetDiagnostics(token).Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
		Assert.True(!errors.Any(), string.Join("\n", errors) + "\n" + result.InterfaceFileContent + "\n" + changed);
		return (result.InterfaceFileContent.Replace("\r\n", "\n"), changed);
	}

	[Theory]
	[InlineData("Sub M()\nEnd Sub", "Sub M()")]
	[InlineData("Function M(ByRef a As Integer, ByVal b As String) As Integer\nReturn a\nEnd Function", "Function M(ByRef a As Integer, b As String) As Integer")]
	[InlineData("Function M() As Integer(,)\nReturn Nothing\nEnd Function", "Function M() As Integer(,)")]
	[InlineData("Sub M(ParamArray a As String())\nEnd Sub", "Sub M(ParamArray a As String())")]
	[InlineData("Sub M(Optional a As Integer = -1, Optional b As String = \"x\"\"y\", Optional c As Object = Nothing, Optional d As Decimal = 1.5D, Optional e As Boolean = True)\nEnd Sub",
		"Sub M(Optional a As Integer = -1, Optional b As String = \"x\"\"y\", Optional c As Object = Nothing, Optional d As Decimal = 1.5D, Optional e As Boolean = True)")]
	[InlineData("Sub M(Optional a As System.DayOfWeek = System.DayOfWeek.Friday, Optional b As System.DayOfWeek? = Nothing, Optional c As Integer? = 5, Optional d As Char = \"c\"c, Optional e As Double = 0.5, Optional f As System.Guid = Nothing, Optional g As Integer = Integer.MaxValue, Optional h As Date = #1/2/2026#, Optional i As Long = 7)\nEnd Sub", null)]
	[InlineData("Function M(Of T As {Class, System.IDisposable, New}, U As Structure)(a As T, b As U) As System.Collections.Generic.List(Of T)\nReturn Nothing\nEnd Function",
		"Function M(Of T As {Class, System.IDisposable, New}, U As Structure)(a As T, b As U) As System.Collections.Generic.List(Of T)")]
	[InlineData("Property P As Integer = 5", "Property P As Integer")]
	[InlineData("ReadOnly Property P As Integer", "ReadOnly Property P As Integer")]
	[InlineData("WriteOnly Property P As Integer\nSet(value As Integer)\nEnd Set\nEnd Property", "WriteOnly Property P As Integer")]
	[InlineData("Property P As Integer\nGet\nReturn 1\nEnd Get\nPrivate Set(value As Integer)\nEnd Set\nEnd Property", "ReadOnly Property P As Integer")]
	[InlineData("Default Property Item(i As Integer) As String\nGet\nReturn Nothing\nEnd Get\nSet(value As String)\nEnd Set\nEnd Property", "Default Property Item(i As Integer) As String")]
	[InlineData("Event E(a As Integer)", "Event E(a As Integer)")]
	[InlineData("Event E As System.EventHandler", "Event E As System.EventHandler")]
	[InlineData("Custom Event E As System.EventHandler\nAddHandler(value As System.EventHandler)\nEnd AddHandler\nRemoveHandler(value As System.EventHandler)\nEnd RemoveHandler\nRaiseEvent(sender As Object, e As System.EventArgs)\nEnd RaiseEvent\nEnd Event", "Event E As System.EventHandler")]
	[InlineData("Sub [Stop]([End] As Integer) ' why\nEnd Sub", "Sub [Stop]([End] As Integer)")]
	[InlineData("Overrides Function ToString() As String\nReturn \"\"\nEnd Function", "Function ToString() As String")]
	public async Task AMemberIsWrittenAndImplemented(string member, string? expected)
	{
		var (text, _) = await ExtractAsync("Public Class Foo\nPublic " + member + "\nEnd Class\n");

		if (expected is not null)
			Assert.Equal("Public Interface IFoo\n\t" + expected + "\nEnd Interface\n", text);
	}

	[Theory]
	[InlineData("F2", "", null)]
	[InlineData("", "", null)]
	[InlineData("F2", "Inner.Deep", "Inner.Deep")]
	[InlineData("", "Inner", "Inner")]
	[InlineData("F2.Sub", "Inner", "Inner")]
	[InlineData("F2", "Global.Other", "Global.Other")]
	[InlineData("F2", "Global", "Global")]
	public async Task TheRootNamespaceIsNotWritten(string root, string written, string? expected)
	{
		var body = "Public Class Foo\nPublic Function M() As Foo\nReturn Me\nEnd Function\nEnd Class\n";

		var (text, _) = await ExtractAsync(written.Length == 0 ? body : "Namespace " + written + "\n" + body + "End Namespace\n", root);

		Assert.Equal(expected, text.Split('\n')[0] is var first && first.StartsWith("Namespace ") ? first["Namespace ".Length..] : null);
		Assert.Equal(expected is not null, text.EndsWith("\nEnd Namespace\n"));
	}

	[Fact]
	public async Task TheClassKeepsWhatItImplementsAndItsComments()
	{
		var (_, text) = await ExtractAsync("Class Foo ' first\n  Implements System.IDisposable\n  Public  Sub F() Implements System.IDisposable.Dispose ' why\n  End Sub\nEnd Class\n");

		Assert.Equal("Class Foo ' first\n  Implements System.IDisposable, IFoo\n  Public  Sub F() Implements System.IDisposable.Dispose, IFoo.F ' why\n  End Sub\nEnd Class\n", text);

		(_, text) = await ExtractAsync("Class Foo\n    Inherits System.Exception\n    Public  Sub F() ' why\n    End Sub\nEnd Class\n");

		Assert.Equal("Class Foo\n    Inherits System.Exception\n    Implements IFoo\n    Public  Sub F() Implements IFoo.F ' why\n    End Sub\nEnd Class\n", text);
	}

	[Fact]
	public async Task TheTypeParametersOfTheClassGoWithTheirMembers()
	{
		var (text, changed) = await ExtractAsync("Public Class Foo(Of T As Class)\n  Public Function M(a As T()) As System.Collections.Generic.List(Of T)\n    Return Nothing\n  End Function\nEnd Class\n");
		Assert.StartsWith("Public Interface IFoo(Of T As Class)\n", text);
		Assert.Contains("Implements IFoo(Of T).M\n", changed);

		(text, _) = await ExtractAsync("Public Class Foo(Of T)\n  Public Sub M()\n  End Sub\nEnd Class\n");
		Assert.StartsWith("Public Interface IFoo\n", text);
	}

	[Fact]
	public async Task AGenericInterfaceTakesTheNameOfAGenericClass()
	{
		var token = TestContext.Current.CancellationToken;
		using var service = new CSharpVBLanguageService();
		var id = new DocumentId(Path.Combine(directory.FullName, "Foo.vb"));
		const string source = "Namespace N\nClass Foo(Of T)\nPublic Sub M(a As T)\nEnd Sub\nEnd Class\nInterface IFoo(Of T)\nEnd Interface\nInterface IOther(Of T, U)\nEnd Interface\nEnd Namespace\n";
		await service.UpsertDocumentAsync(id, source, token);

		var info = await service.GetExtractInterfaceInfoAsync(id, source.IndexOf("Foo", StringComparison.Ordinal), token);

		Assert.Equal(["Foo", "IFoo"], info!.TakenNames.Order());
	}

	[Fact]
	public async Task WhatCannotImplementIsNotOffered()
		=> await ExtractAsync("Class Other\nPublic Event E()\nEnd Class\nClass Foo\nPublic WithEvents O As Other\nPublic Sub H() Handles O.E\nEnd Sub\nPublic Sub M(a As Other)\nEnd Sub\nEnd Class\n", members: 1);

	[Fact]
	public async Task TheCommentOfAMemberIsWrittenBeforeIt()
	{
		var (text, _) = await ExtractAsync("Public Class Foo\n    ''' <summary>One.\n    ''' Two.</summary>\n    Public Sub M()\n    End Sub\nEnd Class\n", comments: true);

		Assert.Equal("Public Interface IFoo\n\t''' <summary>One.\n\t''' Two.</summary>\n\tSub M()\nEnd Interface\n", text);
	}
}
