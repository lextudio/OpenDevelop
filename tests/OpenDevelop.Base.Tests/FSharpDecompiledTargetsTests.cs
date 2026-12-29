using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>From the code fsautocomplete decompiles to the own source of a C# or VB project.</summary>
public sealed class FSharpDecompiledTargetsTests
{
	const string Decompiled = """
		namespace My.Lib;

		public class Greeter
		{
			public string Name { get; set; }
			public Greeter() { throw null; }
			public Greeter(string name) { throw null; }
			public string Hello(int times) { throw null; }
			public string Hello(string text) { throw null; }
			public int first;
			public class Inner { }
			public void Made() { }
		}
		""";

	static readonly (string, string)[] Files = [
		("Other.cs", "namespace Other { class Greeter { public string Name; } }"),
		("Generic.cs", "namespace My.Lib;\nclass Greeter<T> { }"),
		("Greeter.cs", "namespace My {\nnamespace Lib {\npublic partial class Greeter {\npublic Greeter(string name) { }\npublic string Name { get; set; }\n}}}"),
		("Greeter.Hello.cs", "namespace My.Lib;\npartial class Greeter {\npublic string Hello(string text) => text;\npublic string Hello(int times) => \"\";\npublic int zero, first;\npublic class Inner { }\n}"),
	];

	[Theory]
	[InlineData(3, "Greeter.cs", 3, 22)] // the type
	[InlineData(5, "Greeter.cs", 5, 15)] // a property
	[InlineData(7, "Greeter.cs", 4, 8)] // the constructor
	[InlineData(8, "Greeter.Hello.cs", 4, 15)] // the overload with the same parameter
	[InlineData(9, "Greeter.Hello.cs", 3, 15)]
	[InlineData(10, "Greeter.Hello.cs", 5, 18)] // the second field of a declaration
	[InlineData(11, "Greeter.Hello.cs", 6, 14)] // a nested type
	[InlineData(12, "Greeter.cs", 3, 22)] // not written in the source: its type
	public void FindsTheDeclaration(int line, string file, int expectedLine, int expectedColumn)
	{
		var target = FSharpDecompiledTargets.Find(Decompiled, line, Files, "", TestContext.Current.CancellationToken);

		Assert.NotNull(target);
		Assert.Equal((file, new TextPosition(expectedLine, expectedColumn)), (target.FileName, target.Position));
	}

	[Theory]
	[InlineData(3, 2, 14)] // the type
	[InlineData(5, 3, 17)] // a property
	[InlineData(7, 4, 12)] // the constructor
	[InlineData(8, 8, 17)] // the overload with the same parameter
	[InlineData(9, 6, 17)]
	[InlineData(10, 10, 14)] // the second field of a declaration
	[InlineData(11, 11, 14)] // a nested type
	[InlineData(12, 2, 14)] // not written in the source: its type
	public void FindsTheDeclarationInVisualBasic(int line, int expectedLine, int expectedColumn)
	{
		const string source = """
			Namespace Lib
			Public Class Greeter
			Public Property Name As String
			Public Sub New(name As String)
			End Sub
			Public Function Hello(text As String) As String
			End Function
			Public Function Hello(times As Integer) As String
			End Function
			Public zero, first As Integer
			Public Class Inner
			End Class
			End Class
			End Namespace
			""";

		// The project has the root namespace My, which its files do not write.
		var target = FSharpDecompiledTargets.Find(Decompiled, line, [("Other.vb", "Class Greeter\nEnd Class"), ("Greeter.vb", source)], "My", TestContext.Current.CancellationToken);

		Assert.NotNull(target);
		Assert.Equal(("Greeter.vb", new TextPosition(expectedLine, expectedColumn)), (target.FileName, target.Position));
	}

	[Fact]
	public void ATypeThatNoFileDeclares_HasNoSource()
		=> Assert.Null(FSharpDecompiledTargets.Find(Decompiled, 3, Files[..2], "", TestContext.Current.CancellationToken));

	[Theory]
	[InlineData("/tmp/CsLib.Greeter CsLib_ Version_1.0.0.0_ Culture_neutral_ PublicKeyToken_null.cs", "CsLib")]
	[InlineData("/tmp/My.Lib.A My_Lib.Core_ Version_2.1.0.0_ Culture_neutral_ PublicKeyToken_b77a5c561934e089.cs", "My_Lib.Core")]
	[InlineData("/tmp/System.Environment.SpecialFolder System.Private.CoreLib_ Version_11.0.0.0_ Culture_neutral_ PublicKeyToken_7cec85d7bea7798e.cs", "System.Private.CoreLib")]
	[InlineData("/src/Greeter.cs", null)]
	[InlineData("", null)]
	public void KnowsTheServersFilesByTheirNames(string fileName, string? assembly)
	{
		Assert.Equal(assembly, FSharpDecompiledTargets.AssemblyOf(fileName));
		Assert.Equal(assembly != null, FSharpDecompiledTargets.IsDecompiled(fileName));
	}
}
