// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using Debugger.AddIn.Pads.Controls;
using Debugger.AddIn.TreeModel;
using ICSharpCode.Core.Presentation;
using ICSharpCode.ILSpy.Controls.TreeView;
using ICSharpCode.ILSpyX.TreeView;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>The variables used by the current statement and the one before it, as Visual Studio's Autos window.</summary>
	[Contribution]
	public sealed class AutosPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.Autos}", "PadIcons.LocalVariables");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => AutosPadViewModel.Instance.Control, cancellationToken);
	}

	/// <summary>What the <see cref="AutosPad"/> tool window shows. There is one, created on the UI thread when it is first needed.</summary>
	sealed class AutosPadViewModel
	{
		static AutosPadViewModel instance;

		public static AutosPadViewModel Instance => instance ??= new AutosPadViewModel();

		readonly SharpTreeView tree;

		/// <summary>The content of the tool window.</summary>
		public FrameworkElement Control { get; }

		/// <summary>The search box over the rows.</summary>
		internal VariableSearchBar SearchBar { get; }

		AutosPadViewModel()
		{
			var res = new CommonResources();
			res.InitializeComponent();

			tree = new SharpTreeView {
				Root = new SharpTreeNode(),
				ShowRoot = false,
				View = (GridView)res["variableGridView"],
				ItemContainerStyle = (Style)res["itemContainerStyle"],
			};
			tree.SetValue(GridViewColumnAutoSize.AutoWidthProperty, "50%;25%;25%");
			Control = VariableSearchBar.Wrap(tree, out var searchBar);
			SearchBar = searchBar;

			WindowsDebugger.RefreshingPads += RefreshPad;
			RefreshPad();
		}

		int refreshVersion;
		Task refresh = Task.CompletedTask;

		void RefreshPad() => _ = PadRefresh.LogFailureAsync(refresh = RefreshPadAsync(), "Autos");

		async Task RefreshPadAsync()
		{
			int version = ++refreshVersion;
			var nodes = FindExpressions().Select(expression => new ValueNode(null, expression, expression)).ToList();
			await Task.WhenAll(nodes.Select(node => node.Evaluated)).ConfigureAwait(true);
			if (version != refreshVersion)
				return;
			tree.Root.Children.Clear();
			// A name that is no variable here (a type, a namespace, a method group) is left out.
			foreach (var node in nodes.Where(node => node.ErrorMessage == null && !node.EvaluationFailed))
				tree.Root.Children.Add(node.ToSharpTreeNode());
		}

		/// <summary>The expressions of the statement the program stopped at and of the one before.</summary>
		static IReadOnlyList<string> FindExpressions()
		{
			var session = WindowsDebugger.CurrentSession;
			var frame = WindowsDebugger.CurrentStackFrame;
			if (session == null || !session.IsPaused || frame == null || frame.Line <= 0 || !WindowsDebugger.HasSourceFile(frame))
				return Array.Empty<string>();
			var lines = ReadLines(frame.FilePath);
			if (lines == null || frame.Line > lines.Count)
				return Array.Empty<string>();
			return FindExpressions(PreviousStatementLine(lines, frame.Line - 1), lines[frame.Line - 1]);
		}

		/// <summary>The text of the file, as its open editor has it when it is open.</summary>
		static IReadOnlyList<string> ReadLines(string fileName)
		{
			var document = SD.FileService.GetOpenFile(ICSharpCode.Core.FileName.Create(fileName))?.GetService(typeof(ICSharpCode.SharpDevelop.Editor.ITextEditor)) as ICSharpCode.SharpDevelop.Editor.ITextEditor;
			if (document != null)
				return document.Document.Text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
			try {
				return File.Exists(fileName) ? File.ReadAllLines(fileName) : null;
			} catch (IOException) {
				return null;
			}
		}

		/// <summary>
		/// The statement above the 0-based line <paramref name="index"/>, or null: the nearest line holding code, with the lines
		/// above it that its closing brackets belong to, so <c>}).ToArray();</c> brings back <c>var doubled = numbers.Select(n =&gt;</c>.
		/// </summary>
		internal static string PreviousStatementLine(IReadOnlyList<string> lines, int index)
		{
			int i = index - 1;
			while (i >= 0 && (lines[i].Trim().Length == 0 || lines[i].Trim().StartsWith("//", StringComparison.Ordinal) || lines[i].Trim() is "{" or "}"))
				i--;
			if (i < 0)
				return null;
			var statement = new List<string>();
			int open = 0;
			for (; i >= 0; i--) {
				string code = Strings.Replace(lines[i], m => new string(' ', m.Length));
				open += code.Count(c => c is ')' or '}' or ']') - code.Count(c => c is '(' or '{' or '[');
				statement.Insert(0, lines[i]);
				if (open <= 0)
					break;
			}
			return string.Join("\n", statement);
		}

		static readonly HashSet<string> Keywords = new(StringComparer.Ordinal) {
			"abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
			"decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
			"fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
			"long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected",
			"public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
			"struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
			"using", "virtual", "void", "volatile", "while", "var", "await", "async", "yield", "when", "where", "select",
			"from", "let", "nameof", "and", "or", "not", "with", "record", "init", "get", "set", "value", "dynamic", "global",
		};

		static readonly Regex Strings = new(@"@""(?:[^""]|"""")*""|""(?:[^""\\]|\\.)*""|'(?:[^'\\]|\\.)*'", RegexOptions.Compiled);
		static readonly Regex Names = new(@"(?<![\w.])@?[A-Za-z_]\w*(?:\s*\.\s*[A-Za-z_]\w*)*", RegexOptions.Compiled);

		/// <summary>
		/// The names the two lines use, in order and once each: identifiers and member chains such as <c>person.Name</c>,
		/// without keywords and without the method a chain ends in (<c>numbers.Select(</c> gives <c>numbers</c>).
		/// </summary>
		internal static IReadOnlyList<string> FindExpressions(string previousLine, string currentLine)
		{
			var result = new List<string>();
			foreach (string line in (previousLine ?? string.Empty).Split('\n').Append(currentLine)) {
				if (string.IsNullOrEmpty(line))
					continue;
				string code = Strings.Replace(line, m => new string(' ', m.Length));
				int comment = code.IndexOf("//", StringComparison.Ordinal);
				if (comment >= 0)
					code = code.Substring(0, comment);
				foreach (Match match in Names.Matches(code)) {
					var parts = Regex.Replace(match.Value, @"\s+", "").TrimStart('@').Split('.').ToList();
					bool isCall = code.Substring(match.Index + match.Length).TrimStart().StartsWith("(", StringComparison.Ordinal);
					if (isCall)
						parts.RemoveAt(parts.Count - 1);
					// "new Widget()" and "string x" name types, not values.
					string before = code.Substring(0, match.Index).TrimEnd();
					if (before.EndsWith("new", StringComparison.Ordinal) && (before.Length == 3 || !char.IsLetterOrDigit(before[before.Length - 4])))
						continue;
					if (parts.Count == 0 || Keywords.Contains(parts[0]))
						continue;
					string expression = string.Join(".", parts);
					if (!result.Contains(expression))
						result.Add(expression);
				}
			}
			return result;
		}

		/// <summary>What "od.debug.pad-snapshot" reports.</summary>
		public async Task<IEnumerable<object>> GetSnapshotAsync()
		{
			RefreshPad();
			await PadRefresh.LatestAsync(() => refresh).ConfigureAwait(true);
			return tree.Root.Children.OfType<SharpTreeNodeAdapter>()
				.Select(n => (object)new { n.Node.Name, n.Node.Value, n.Node.Type }).ToArray();
		}
	}
}
