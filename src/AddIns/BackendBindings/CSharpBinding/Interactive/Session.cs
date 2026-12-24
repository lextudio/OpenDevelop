using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.CSharp.Scripting.Hosting;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Scripting;

namespace OpenDevelop.CSharpInteractive;

/// <summary>Reads entries, runs them and shows their values.</summary>
sealed class Session
{
	/// <summary>Before the path of a file whose text is the entry: how the IDE sends code of several lines. The file is deleted.</summary>
	const char FileEntry = '\u2028';

	/// <summary>The usings of a new console project.</summary>
	static readonly string[] usings = ["System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks"];
	static readonly CSharpParseOptions parseOptions = new(LanguageVersion.Latest, kind: SourceCodeKind.Script);
	static readonly TimeSpan timeToStop = TimeSpan.FromSeconds(2);

	readonly LineEditor editor;
	readonly ScriptOptions options;
	ScriptState<object>? state;
	volatile CancellationTokenSource? running;

	Session(bool withUsings)
	{
		string folder = Environment.CurrentDirectory;
		string[] assemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
		// Not from typeof(object).Assembly.Location: with a link in the path of the SDK the two name the same folder differently.
		string framework = Path.GetDirectoryName(assemblies.First(file => Path.GetFileName(file) == "System.Private.CoreLib.dll"))!;
		options = ScriptOptions.Default
			.WithImports(withUsings ? usings : [])
			.WithReferences(assemblies.Where(file => Path.GetDirectoryName(file) == framework)
				.Select(file => MetadataReference.CreateFromFile(file)))
			.WithMetadataResolver(ScriptMetadataResolver.Default.WithBaseDirectory(folder))
			.WithSourceResolver(new SourceFileResolver(ImmutableArray<string>.Empty, folder))
			.WithLanguageVersion(LanguageVersion.Latest)
			.WithAllowUnsafe(true);
		editor = new(IsComplete, Complete);
	}

	public static int Run(bool greets, bool withUsings)
	{
		ConsoleScreen.Prepare();
		if (greets)
			Console.WriteLine($"C# Interactive ({RuntimeInformation.FrameworkDescription}). #help lists the commands.");
		var session = new Session(withUsings);
		Console.CancelKeyPress += session.Cancel;
		while (session.editor.Read() is { } entry) {
			if (entry.StartsWith(FileEntry)) {
				string file = entry[1..].Trim();
				try {
					entry = File.ReadAllText(file).ReplaceLineEndings("\n");
					File.Delete(file);
				} catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
					ConsoleScreen.WriteError(e.Message);
					continue;
				}
				session.editor.ShowAsTyped(entry);
			}
			switch (entry.Trim()) {
				case "":
					break;
				case "#exit":
					return 0;
				case "#reset":
					return Program.StartAgain;
				case "#reset noconfig":
					return Program.StartEmpty;
				case "#clear" or "#cls":
					ConsoleScreen.Clear();
					break;
				case "#help":
					ShowHelp();
					break;
				default:
					session.Execute(entry);
					break;
			}
		}
		return 0;
	}

	static void ShowHelp() => Console.WriteLine($"""
		#help              this list
		#reset             forget everything and start again
		#reset noconfig    the same, without the usings of a new console project
		#clear, #cls       empty the screen
		#r "path.dll"      add a reference
		#load "file.csx"   run a file in this session
		#exit              end the session
		Enter runs a complete entry, Ctrl+Enter runs any, Shift+Enter begins a new line, Escape empties the entry.
		Alt+Up and Alt+Down go through the entries, with Ctrl through those that begin like this one. Tab or Ctrl+Space completes.
		Ctrl+C stops the running code.
		Folder: {Environment.CurrentDirectory}
		.NET:   {Environment.Version}
		""");

	static bool IsComplete(string entry) => SyntaxFactory.IsCompleteSubmission(SyntaxFactory.ParseSyntaxTree(entry, parseOptions));

	Script<object> ScriptFor(string entry) => state == null ? CSharpScript.Create(entry, options) : state.Script.ContinueWith(entry, state.Script.Options);

	void Execute(string entry)
	{
		using var cancellation = running = new CancellationTokenSource();
		try {
			var script = ScriptFor(entry);
			var diagnostics = script.Compile(cancellation.Token);
			foreach (var diagnostic in diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning))
				ConsoleScreen.Write(CSharpDiagnosticFormatter.Instance.Format(diagnostic), diagnostic.Severity == DiagnosticSeverity.Error);
			if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
				return;
			state = (state == null ? script.RunAsync(null, _ => true, cancellation.Token) : script.RunFromAsync(state, _ => true, cancellation.Token)).GetAwaiter().GetResult();
			if (state.Exception != null)
				ConsoleScreen.WriteError(CSharpObjectFormatter.Instance.FormatException(state.Exception));
			else if (HasValue(script.GetCompilation()))
				Console.WriteLine(CSharpObjectFormatter.Instance.FormatObject(state.ReturnValue));
		} catch (CompilationErrorException e) {
			ConsoleScreen.WriteError(string.Join(Environment.NewLine, e.Diagnostics));
		} catch (OperationCanceledException) {
			ConsoleScreen.WriteError("Stopped.");
		} finally {
			running = null;
		}
	}

	/// <summary>Whether the entry ends with an expression that has a value and no semicolon.</summary>
	static bool HasValue(Compilation compilation)
	{
		var tree = compilation.SyntaxTrees.Last();
		return ((CompilationUnitSyntax)tree.GetRoot()).Members.LastOrDefault() is GlobalStatementSyntax { Statement: ExpressionStatementSyntax { SemicolonToken.IsMissing: true } last }
			&& compilation.GetSemanticModel(tree).GetTypeInfo(last.Expression).Type is { SpecialType: not SpecialType.System_Void };
	}

	void Cancel(object? sender, ConsoleCancelEventArgs e)
	{
		e.Cancel = true;
		if (running is not { } code)
			return;
		code.Cancel();
		new Timer(_ => {
			if (running != code)
				return;
			ConsoleScreen.WriteError("The code does not stop. The session starts again, its variables are lost.");
			Environment.Exit(Program.StartAgain);
		}).Change(timeToStop, Timeout.InfiniteTimeSpan);
	}

	/// <summary>The names that fit at the end of <paramref name="text"/>, and where the word to replace starts.</summary>
	(int Start, IReadOnlyList<string> Names) Complete(string text)
	{
		int start = text.Length;
		while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_'))
			start--;
		var compilation = ScriptFor(text).GetCompilation();
		var tree = compilation.SyntaxTrees.Last();
		var model = compilation.GetSemanticModel(tree);
		INamespaceOrTypeSymbol? container = null;
		bool ofValue = false;
		int dot = start - 1;
		while (dot >= 0 && char.IsWhiteSpace(text[dot]))
			dot--;
		if (dot > 0 && text[dot] == '.') {
			SyntaxNode? owner = tree.GetRoot().FindToken(dot).Parent;
			SyntaxNode? left = owner switch {
				MemberAccessExpressionSyntax access => access.Expression,
				QualifiedNameSyntax name => name.Left,
				_ => null,
			};
			if (left == null)
				return (start, []);
			var symbol = model.GetSymbolInfo(left).Symbol;
			container = symbol as INamespaceOrTypeSymbol ?? model.GetTypeInfo(left).Type;
			ofValue = symbol is not INamespaceOrTypeSymbol;
			if (container == null)
				return (start, []);
		}
		string word = text[start..];
		var names = model.LookupSymbols(start, container, includeReducedExtensionMethods: ofValue)
			.Where(symbol => symbol.CanBeReferencedByName && (container is null or INamespaceSymbol || symbol is ITypeSymbol || symbol.IsStatic != ofValue || symbol is IMethodSymbol { ReducedFrom: not null }))
			.Select(symbol => symbol.Name)
			.Concat(container == null ? SyntaxFacts.GetKeywordKinds().Select(SyntaxFacts.GetText) : [])
			.Where(name => name.StartsWith(word, StringComparison.OrdinalIgnoreCase))
			.Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
		return (start, names);
	}
}
