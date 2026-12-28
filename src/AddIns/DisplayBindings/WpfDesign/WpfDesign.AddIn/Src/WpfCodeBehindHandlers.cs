#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using OpenDevelop.Extensibility;
using VisualBasicSyntaxTree = Microsoft.CodeAnalysis.VisualBasic.VisualBasicSyntaxTree;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.WpfDesign.AddIn
{
	/// <summary>
	/// Creates (or finds) the code-behind method a WPF event binding names - the in-process
	/// designer's double-click behavior, done by the IDE on the IDE-owned code-behind file. The
	/// isolated design host only writes the XAML attribute and never touches project code.
	/// </summary>
	public static class WpfCodeBehindHandlers
	{
		static readonly Regex ClassDirective = new("\\bx:Class\\s*=\\s*[\"']([^\"']+)[\"']", RegexOptions.CultureInvariant);

		/// <summary>The x:Class simple name declared by <paramref name="xamlText"/>, or null.</summary>
		public static string? ClassNameOf(string? xamlText) => FullClassNameOf(xamlText)?.Split('.').Last();

		/// <summary>The x:Class name declared by <paramref name="xamlText"/>, with its namespace, or null.</summary>
		public static string? FullClassNameOf(string? xamlText)
		{
			var match = xamlText == null ? Match.Empty : ClassDirective.Match(xamlText);
			return match.Success ? match.Groups[1].Value : null;
		}

		/// <summary>
		/// Adds <c>private void handlerName(object sender, argsType e) { }</c> to the class named
		/// <paramref name="className"/> unless a method with that name
		/// already exists. Returns the new source (null when nothing was added) and the 1-based line of
		/// the handler, whether added or found; line is 0 when the file has no such class.
		/// </summary>
		public static string? AddHandler(string source, string? className, string handlerName, string argsType, out int line)
		{
			line = 0;
			var root = CSharpSyntaxTree.ParseText(source).GetCompilationUnitRoot();
			var classes = root.DescendantNodes().OfType<ClassDeclarationSyntax>().ToList();
			var target = classes.FirstOrDefault(c => c.Identifier.ValueText == className);
			if (target == null)
				return null;
			var existing = target.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.Text == handlerName);
			if (existing != null)
			{
				line = existing.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
				return null;
			}
			var method = SyntaxFactory.MethodDeclaration(
					SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.VoidKeyword)),
					SyntaxFactory.Identifier(handlerName))
				.AddModifiers(SyntaxFactory.Token(SyntaxKind.PrivateKeyword))
				.AddParameterListParameters(
					SyntaxFactory.Parameter(SyntaxFactory.Identifier("sender")).WithType(SyntaxFactory.ParseTypeName("object")),
					SyntaxFactory.Parameter(SyntaxFactory.Identifier("e")).WithType(SyntaxFactory.ParseTypeName(ShortTypeName(argsType, ImportedNamespaces(root, target)))))
				.WithBody(SyntaxFactory.Block())
				.WithAdditionalAnnotations(Formatter.Annotation);
			var updated = root.ReplaceNode(target, target.AddMembers(method));
			// Format only the inserted method, so the rest of the user's file keeps its layout.
			var newLine = NewLineBefore(source, target.CloseBraceToken.SpanStart);
			var formatted = FormatInserted(updated, newLine);
			var inserted = formatted.DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.Text == handlerName);
			line = inserted != null ? inserted.GetLocation().GetLineSpan().StartLinePosition.Line + 1 : 0;
			return WithLineToWriteOn(formatted.ToFullString(), inserted?.Body?.CloseBraceToken, newLine);
		}

		/// <summary>VB counterpart of <see cref="AddHandler"/>. The IDE owns this source edit just
		/// as it owns the C# edit; the isolated designer still only supplies the XAML attribute.</summary>
		public static string? AddVisualBasicHandler(string source, string? className, string handlerName, string argsType, out int line)
		{
			line = 0;
			var root = (VBSyntax.CompilationUnitSyntax)VisualBasicSyntaxTree.ParseText(source).GetRoot();
			var classes = root.DescendantNodes().OfType<VBSyntax.ClassBlockSyntax>().ToList();
			var target = classes.FirstOrDefault(c => IsVisualBasicName(c.ClassStatement.Identifier, className));
			if (target == null)
				return null;
			var existing = target.Members.OfType<VBSyntax.MethodBlockSyntax>().FirstOrDefault(m => IsVisualBasicName(m.SubOrFunctionStatement.Identifier, handlerName));
			if (existing != null) {
				line = existing.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
				return null;
			}
			var typeName = ToVisualBasicTypeName(ShortTypeName(argsType, root.Imports.SelectMany(import => import.ImportsClauses).OfType<VBSyntax.SimpleImportsClauseSyntax>()
				.Where(import => import.Alias == null).Select(import => import.Name.ToString()).ToList()));
			var newLine = NewLineBefore(source, target.EndClassStatement.SpanStart);
			var member = VisualBasicSyntaxTree.ParseText(string.Join(newLine, "Class Placeholder", "    Private Sub " + handlerName + "(sender As Object, e As " + typeName + ")", "    End Sub", "End Class"))
				.GetRoot().DescendantNodes().OfType<VBSyntax.ClassBlockSyntax>().Single().Members.Single()
				.WithAdditionalAnnotations(Formatter.Annotation);
			var updated = root.ReplaceNode(target, target.WithMembers(target.Members.Add(member)));
			var formatted = FormatInserted(updated, newLine);
			var inserted = formatted.DescendantNodes().OfType<VBSyntax.MethodBlockSyntax>().FirstOrDefault(m => m.SubOrFunctionStatement.Identifier.ValueText == handlerName);
			line = inserted != null ? inserted.GetLocation().GetLineSpan().StartLinePosition.Line + 1 : 0;
			return WithLineToWriteOn(formatted.ToFullString(), inserted?.EndSubOrFunctionStatement.GetFirstToken(), newLine);
		}

		/// <summary>Puts an empty line with the indentation of a statement above the end of the new method.</summary>
		static string WithLineToWriteOn(string source, SyntaxToken? end, string newLine)
		{
			if (end is not { } token)
				return source;
			var start = source.LastIndexOf('\n', token.SpanStart) + 1;
			var indent = source[start..token.SpanStart];
			return string.IsNullOrWhiteSpace(indent) ? source.Insert(start, indent + (indent.StartsWith('\t') ? "\t" : "    ") + newLine) : source;
		}

		/// <summary>
		/// The inverse of <see cref="AddHandler"/> for a handler that is still empty: removes the method
		/// and returns the new source, or null when it is missing or the user has since put anything
		/// (a statement or even a comment) in it. Code the user wrote is never deleted.
		/// </summary>
		public static string? RemoveEmptyHandler(string source, string? className, string handlerName)
		{
			var root = CSharpSyntaxTree.ParseText(source).GetCompilationUnitRoot();
			var classes = root.DescendantNodes().OfType<ClassDeclarationSyntax>().ToList();
			var target = classes.FirstOrDefault(c => c.Identifier.ValueText == className);
			var method = target?.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.Text == handlerName);
			if (method?.Body == null || method.Body.Statements.Count > 0
				|| method.Body.DescendantTrivia().Any(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia)))
				return null;
			// The generated member brought one blank separator line with it; take it back too so an
			// undo leaves the file as it was rather than a line longer.
			return root.RemoveNode(method, SyntaxRemoveOptions.KeepNoTrivia)!.ToFullString();
		}

		/// <summary>VB counterpart of <see cref="RemoveEmptyHandler"/>.</summary>
		public static string? RemoveEmptyVisualBasicHandler(string source, string? className, string handlerName)
		{
			var root = (VBSyntax.CompilationUnitSyntax)VisualBasicSyntaxTree.ParseText(source).GetRoot();
			var classes = root.DescendantNodes().OfType<VBSyntax.ClassBlockSyntax>().ToList();
			var target = classes.FirstOrDefault(c => IsVisualBasicName(c.ClassStatement.Identifier, className));
			var method = target?.Members.OfType<VBSyntax.MethodBlockSyntax>().FirstOrDefault(m => IsVisualBasicName(m.SubOrFunctionStatement.Identifier, handlerName));
			if (method == null || method.Statements.Count > 0
				|| method.DescendantTrivia().Any(t => t.IsKind(Microsoft.CodeAnalysis.VisualBasic.SyntaxKind.CommentTrivia)))
				return null;
			return root.RemoveNode(method, SyntaxRemoveOptions.KeepNoTrivia)!.ToFullString();
		}

		// Visual Basic ignores capitals: two names that differ only in them are the same.
		static bool IsVisualBasicName(SyntaxToken identifier, string? name) => string.Equals(identifier.ValueText, name, StringComparison.OrdinalIgnoreCase);

		static SyntaxNode FormatInserted(SyntaxNode root, string newLine)
		{
			using var workspace = new AdhocWorkspace();
			return Formatter.Format(root, Formatter.Annotation, workspace, workspace.Options.WithChangedOption(FormattingOptions.NewLine, root.Language, newLine));
		}

		/// <summary>The line ending in front of <paramref name="position"/>, else the first one after it.</summary>
		internal static string NewLineBefore(string source, int position)
		{
			var end = position > 0 ? source.LastIndexOf('\n', position - 1) : -1;
			if (end < 0)
				end = source.IndexOf('\n', position);
			return end < 0 ? Environment.NewLine : end > 0 && source[end - 1] == '\r' ? "\r\n" : "\n";
		}

		static IReadOnlyList<string> ImportedNamespaces(CompilationUnitSyntax root, SyntaxNode target)
			=> root.Usings.Concat(target.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().SelectMany(n => n.Usings))
				.Where(import => import.Alias == null && !import.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) && import.Name != null)
				.Select(import => import.Name!.ToString().Replace("global::", "", StringComparison.Ordinal)).ToList();

		static readonly Regex GlobalTypeName = new(@"global::(?:([\w.]+)\.)?(\w+)", RegexOptions.CultureInvariant);

		/// <summary>A type name as one would write it in the file: without the namespace when the file imports it, else with it.
		/// Windows Forms has argument types of the same names, so beside it the namespace stays.</summary>
		static string ShortTypeName(string typeName, IReadOnlyList<string> imports)
			=> GlobalTypeName.Replace(typeName, match => match.Groups[1].Value is var name && (name.Length == 0
				|| imports.Contains(name, StringComparer.Ordinal) && !imports.Contains("System.Windows.Forms", StringComparer.Ordinal))
				? match.Groups[2].Value : name + "." + match.Groups[2].Value);

		static string ToVisualBasicTypeName(string typeName)
		{
			var open = typeName.IndexOf('<');
			if (open < 0 || !typeName.EndsWith('>'))
				return typeName;
			return typeName[..open] + "(Of " + typeName[(open + 1)..^1] + ")";
		}

		/// <summary>
		/// Finds or creates the handler: in <c>xamlPath + ".cs"</c> or <c>".vb"</c>, or for an F# project in the class that inherits the
		/// page's (<see cref="FSharpCodeBehind"/>). The open editor's buffer is authoritative when the file is already open (the edit
		/// lands on its undo stack); otherwise the file is opened behind the designer. When this call created the method, the returned
		/// <see cref="GeneratedHandler"/> can take that creation back and redo it.
		/// </summary>
		/// <exception cref="InvalidOperationException">The method cannot be made; the message tells the user why.</exception>
		public static HandlerResult Ensure(string xamlPath, string? xamlText, string handlerName, string argsType)
		{
			try {
				var project = SD.ProjectService.FindProjectContainingFile(FileName.Create(xamlPath));
				var fSharp = project?.FileName.ToString().EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase) == true;
				var className = fSharp ? FullClassNameOf(xamlText) : ClassNameOf(xamlText);
				var codePaths = fSharp
					? project!.Items.OfType<FileProjectItem>().Where(item => item.ItemType == ItemType.Compile).Select(item => item.FileName.ToString()).Where(IsFSharp)
					: new[] { xamlPath + ".cs", xamlPath + ".vb" };
				if (!IsMethodName(handlerName, fSharp ? ".fs" : File.Exists(xamlPath + ".vb") ? ".vb" : ".cs"))
					throw new InvalidOperationException(string.Format(DesignerText.Get("Designer.EventHandler.InvalidName", "'{0}' cannot be the name of a method."), handlerName));
				if (!fSharp && project != null && FindInOtherPart(project, xamlPath, FullClassNameOf(xamlText), handlerName) is { } other)
					return other;
				foreach (var codePath in codePaths.Where(File.Exists)) {
					var before = ReadSource(codePath);
					var updated = AddHandlerTo(codePath, before, className, handlerName, argsType, out var line);
					if (line == 0)
						continue;
					if (updated == null)
						return new HandlerResult(codePath, className, SpellingOf(codePath, before, className, handlerName), line, null);
					WriteSource(codePath, updated);
					return new HandlerResult(codePath, className, handlerName, line, new GeneratedHandler(codePath, className, handlerName, argsType, before, updated));
				}
				throw new InvalidOperationException(fSharp && className != null
					? string.Format(DesignerText.Get("Designer.EventHandler.NoFSharpClass", "The method '{0}' cannot be created: no class of the project inherits '{1}'. Add one to a source file, for example: type Main() = inherit {1}()"), handlerName, className)
					: string.Format(DesignerText.Get("Designer.EventHandler.NoClass", "The method '{0}' cannot be created: '{1}' has no code-behind class."), handlerName, Path.GetFileName(xamlPath)));
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
				throw new InvalidOperationException(string.Format(DesignerText.Get("Designer.EventHandler.NotWritten", "The method '{0}' cannot be created: {1}"), handlerName, exception.Message), exception);
			}
		}

		// F# has no parser here that knows its keywords and the words it reserves.
		static readonly string[] FSharpKeywords = ("abstract and as assert atomic base begin break checked class component const constraint constructor continue default "
			+ "delegate do done downcast downto elif else end event exception extern external false finally fixed for fun function global if in include "
			+ "inherit inline interface internal lazy let match member mixin mod module mutable namespace new not null object of open or override "
			+ "parallel private process protected public pure rec return sealed select sig static struct tailcall then to trait true try type "
			+ "upcast use val virtual void when while with yield land lor lxor lsl lsr asr").Split(' ');

		/// <summary>Whether a method can have the name in the language of the files with the extension <paramref name="language"/>.</summary>
		public static bool IsMethodName(string name, string language) => language switch {
			".vb" => Microsoft.CodeAnalysis.VisualBasic.SyntaxFacts.IsValidIdentifier(name)
				&& Microsoft.CodeAnalysis.VisualBasic.SyntaxFacts.GetKeywordKind(name) == Microsoft.CodeAnalysis.VisualBasic.SyntaxKind.None,
			".fs" => SyntaxFacts.IsValidIdentifier(name) && !FSharpKeywords.Contains(name),
			_ => SyntaxFacts.IsValidIdentifier(name) && SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None
		};

		/// <summary>Whether <see cref="FindMethodsAsync"/> knows the language of the code of a page.</summary>
		public static bool FindsMethods(string xamlPath) => File.Exists(xamlPath + ".cs") || File.Exists(xamlPath + ".vb");

		/// <summary>The methods in all parts of the class of a page that can handle an event with this type of arguments, sorted.</summary>
		public static async Task<IReadOnlyList<string>> FindMethodsAsync(string xamlPath, string? xamlText, string argsType)
		{
			if (FullClassNameOf(xamlText) is not { } className)
				return Array.Empty<string>();
			var project = SD.ProjectService.FindProjectContainingFile(FileName.Create(xamlPath));
			// Only what is open in an editor needs this thread.
			var parts = new[] { xamlPath + ".cs", xamlPath + ".vb" }
				.Concat(project?.Items.OfType<FileProjectItem>().Where(item => item.ItemType == ItemType.Compile).Select(item => item.FileName.ToString()) ?? Enumerable.Empty<string>())
				.Where(EventHandlerMethods.Knows).Distinct(StringComparer.OrdinalIgnoreCase)
				.Select(path => (Path: path, Text: FindOpenEditor(path)?.Document.Text)).ToList();
			var simpleName = className.Split('.').Last();
			return await Task.Run(() => {
				var methods = new List<string>();
				foreach (var (path, text) in parts) {
					try {
						var source = text ?? (File.Exists(path) ? File.ReadAllText(path) : "");
						if (source.Contains(simpleName, StringComparison.OrdinalIgnoreCase))
							methods.AddRange(EventHandlerMethods.Find(path, source, className, argsType));
					} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
						AddInLog.Log.Debug("WPF designer: " + path + " was not searched for event handlers: " + exception.Message);
					}
				}
				return methods.Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
			});
		}

		/// <summary>The method in another file of the partial class, where a second one of its name would not compile.</summary>
		static HandlerResult? FindInOtherPart(IProject project, string xamlPath, string? fullClassName, string handlerName)
		{
			if (fullClassName == null)
				return null;
			foreach (var path in project.Items.OfType<FileProjectItem>().Where(item => item.ItemType == ItemType.Compile).Select(item => item.FileName.ToString())) {
				if (path.StartsWith(xamlPath + ".", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
					continue;
				var source = ReadSource(path);
				if (source.Contains(handlerName, StringComparison.OrdinalIgnoreCase) && FindHandler(path, source, fullClassName, handlerName) is var line and > 0)
					return new HandlerResult(path, fullClassName.Split('.').Last(), SpellingOf(path, source, fullClassName.Split('.').Last(), handlerName), line, null);
			}
			return null;
		}

		/// <summary>The 1-based line of the method in a part of the class, or 0. The namespace counts in C# only: a VB file does not
		/// say the root namespace of its project.</summary>
		public static int FindHandler(string codePath, string source, string fullClassName, string handlerName)
		{
			SyntaxNode? method = null;
			if (codePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
				method = CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.ValueText == handlerName
					&& string.Join(".", m.Ancestors().Reverse().Select(a => a switch {
						BaseNamespaceDeclarationSyntax n => n.Name.ToString(),
						TypeDeclarationSyntax t => t.Identifier.ValueText,
						_ => null
					}).Where(part => part != null)) == fullClassName);
			else if (codePath.EndsWith(".vb", StringComparison.OrdinalIgnoreCase))
				method = FindVisualBasicMethod(source, fullClassName.Split('.').Last(), handlerName);
			return method == null ? 0 : method.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
		}

		static VBSyntax.MethodBlockSyntax? FindVisualBasicMethod(string source, string? className, string handlerName)
			=> VisualBasicSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<VBSyntax.MethodBlockSyntax>().FirstOrDefault(m =>
				IsVisualBasicName(m.SubOrFunctionStatement.Identifier, handlerName)
				&& m.Parent is VBSyntax.ClassBlockSyntax c && IsVisualBasicName(c.ClassStatement.Identifier, className));

		/// <summary>The name as the existing method spells it, which can have other capitals in Visual Basic.</summary>
		static string SpellingOf(string codePath, string source, string? className, string handlerName)
			=> codePath.EndsWith(".vb", StringComparison.OrdinalIgnoreCase) && FindVisualBasicMethod(source, className, handlerName) is { } method
				? method.SubOrFunctionStatement.Identifier.ValueText : handlerName;

		static bool IsFSharp(string codePath) => codePath.EndsWith(".fs", StringComparison.OrdinalIgnoreCase);

		static string? AddHandlerTo(string codePath, string source, string? className, string handlerName, string argsType, out int line)
		{
			line = 0;
			if (IsFSharp(codePath))
				return className == null ? null : FSharpCodeBehind.AddHandler(source, className, handlerName, argsType, out line);
			return codePath.EndsWith(".vb", StringComparison.OrdinalIgnoreCase)
				? AddVisualBasicHandler(source, className, handlerName, argsType, out line)
				: AddHandler(source, className, handlerName, argsType, out line);
		}

		static ITextEditor? FindOpenEditor(string codePath)
		{
			var fileName = FileName.Create(codePath);
			return SD.FileService.IsOpen(fileName)
				? SD.FileService.GetOpenFile(fileName)?.GetService(typeof(ITextEditor)) as ITextEditor
				: null;
		}

		/// <summary>The current source: the open editor's buffer, else the file.</summary>
		static string ReadSource(string codePath)
			=> FindOpenEditor(codePath) is { } editor ? editor.Document.Text : File.ReadAllText(codePath);

		/// <summary>Changes the text in the editor, which opens the file behind the designer when it is closed: the method is an unsaved
		/// change like the binding in the XAML, and closing without saving takes back both.</summary>
		static void WriteSource(string codePath, string text)
		{
			if (SD.FileService.OpenFile(FileName.Create(codePath), switchToOpenedView: false)?.GetService(typeof(ITextEditor)) is not ITextEditor editor)
				throw new IOException("The editor could not open " + Path.GetFileName(codePath) + ".");
			using (editor.Document.OpenUndoGroup())
				editor.Document.Text = text;
		}

		/// <summary>Where the method is, and its name as the code spells it. <see cref="Generated"/> is set only when <see cref="Ensure"/> created it, not when it
		/// already existed.</summary>
		public sealed record HandlerResult(string CodePath, string? ClassName, string Name, int Line, GeneratedHandler? Generated)
		{
			/// <summary>Goes to where the user writes on in the method, as the Forms designer does.</summary>
			public void Navigate()
			{
				if (SD.FileService.OpenFile(FileName.Create(CodePath))?.GetService(typeof(ITextEditor)) is not ITextEditor editor)
					return;
				var (line, column) = IsFSharp(CodePath) ? FSharpCodeBehind.FindPlace(editor.Document.Text, Line)
					: HandlerDeclaration.FindPlace(editor.Document.Text, ClassName, Name, CodePath.EndsWith(".vb", StringComparison.OrdinalIgnoreCase));
				if (line == 0)
					(line, column) = (Line, 1);
				editor.JumpTo(line, column);
			}
		}

		/// <summary>
		/// A code-behind method this designer created, with the means to take that back and redo it
		/// together with the XAML binding that named it, so the designer's undo is one step across both
		/// files. Reversal is exact while the file is untouched since generation; otherwise it removes the
		/// method only if it is still empty. A handler the user has started to write is left alone, which
		/// leaves an unreferenced method rather than losing code.
		/// </summary>
		public sealed class GeneratedHandler
		{
			readonly string codePath;
			readonly string? className;
			readonly string argsType;
			readonly string before;
			readonly string after;

			internal GeneratedHandler(string codePath, string? className, string handlerName, string argsType, string before, string after)
			{
				this.codePath = codePath;
				this.className = className;
				HandlerName = handlerName;
				this.argsType = argsType;
				this.before = before;
				this.after = after;
			}

			public string HandlerName { get; }

			/// <summary>Removes the method; false when it was kept because the user has written in it.</summary>
			public bool Undo() => Apply(current => current == after
				? before
				: IsFSharp(codePath) ? FSharpCodeBehind.RemoveEmptyHandler(current, HandlerName, argsType)
				: codePath.EndsWith(".vb", StringComparison.OrdinalIgnoreCase)
					? RemoveEmptyVisualBasicHandler(current, className, HandlerName)
					: RemoveEmptyHandler(current, className, HandlerName));

			/// <summary>Adds the method back; a method that is already there is not duplicated.</summary>
			public bool Redo() => Apply(current => current == before
				? after
				: AddHandlerTo(codePath, current, className, HandlerName, argsType, out _));

			bool Apply(Func<string, string?> transform)
			{
				try {
					var current = ReadSource(codePath);
					var updated = transform(current);
					if (updated == null)
						return false;
					WriteSource(codePath, updated);
					return true;
				} catch (Exception exception) {
					AddInLog.Log.Warn("WPF designer: could not update event handler " + HandlerName + " in " + codePath + ": " + exception.Message);
					return false;
				}
			}
		}
	}
}
