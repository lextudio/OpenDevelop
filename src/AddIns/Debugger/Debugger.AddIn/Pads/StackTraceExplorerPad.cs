using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>A line of a pasted stack trace. <see cref="Method"/> is null for a line that is no frame (the exception message).</summary>
	public sealed record StackTraceLine(string Text, string Method, string TypeName, string MethodName, string File, int Line)
	{
		public bool IsFrame => Method != null;
	}

	/// <summary>Reads a .NET stack trace, as Exception.ToString and the runtime print it, in any language.</summary>
	public static class StackTraceParser
	{
		// "   at Namespace.Type.Method(Type arg) in C:\path\File.cs:line 42": "at", "in" and "line" are translated, so
		// they are any word here. The method is what comes before the first "(" of the frame; the file is everything up to the
		// last ":" before the line number (a Windows path has one of its own).
		static readonly Regex Frame = new(
			@"^\s*\S+\s+(?<method>[^\s(][^(]*?)\((?<args>[^)]*)\)(?:\s+\S+\s+(?<file>.+):\S*?\s*(?<line>\d+))?\s*$",
			RegexOptions.Compiled);

		public static IReadOnlyList<StackTraceLine> Parse(string text)
		{
			var lines = new List<StackTraceLine>();
			foreach (var raw in (text ?? string.Empty).Replace("\r\n", "\n").Split('\n')) {
				if (raw.Trim().Length == 0)
					continue;
				var match = Frame.Match(raw);
				if (!match.Success || !match.Groups["method"].Value.Contains('.')) {
					lines.Add(new StackTraceLine(raw.TrimEnd(), null, null, null, null, 0));
					continue;
				}
				string method = match.Groups["method"].Value.Trim();
				var (typeName, methodName) = SplitMethod(method);
				string file = match.Groups["file"].Success ? match.Groups["file"].Value.Trim() : null;
				int line = match.Groups["line"].Success && int.TryParse(match.Groups["line"].Value, out int value) ? value : 0;
				lines.Add(new StackTraceLine(raw.TrimEnd(), method, typeName, methodName, file, line));
			}
			return lines;
		}

		/// <summary>
		/// The type and the method as the source names them: the compiler's names of async state machines, lambdas and local
		/// functions ("&lt;Main&gt;d__0.MoveNext", "&lt;&gt;c.&lt;Main&gt;b__0_0", "&lt;Main&gt;g__Local|0_0") are mapped back to the method.
		/// </summary>
		public static (string TypeName, string MethodName) SplitMethod(string method)
		{
			// Generic arguments of the method ("Method[T]") are not part of its name.
			int bracket = method.IndexOf('[');
			if (bracket > 0)
				method = method[..bracket];
			var segments = method.Split('.', '+').ToList();
			string name = segments[^1];
			segments.RemoveAt(segments.Count - 1);
			string fromName = CompilerName(name, out string localFunction);
			if (localFunction != null)
				name = localFunction;
			else if (fromName != null)
				name = fromName;
			// The closure or state machine type the compiler made: the method is on the type around it.
			while (segments.Count > 1 && segments[^1].StartsWith('<')) {
				string fromType = CompilerName(segments[^1], out _);
				if (name == "MoveNext" && fromType != null)
					name = fromType;
				segments.RemoveAt(segments.Count - 1);
			}
			return (string.Join(".", segments), name);
		}

		static string CompilerName(string name, out string localFunction)
		{
			localFunction = null;
			var match = Regex.Match(name, @"^<(?<outer>[^>]*)>(?:g__(?<local>[^|]+)\|)?");
			if (!match.Success)
				return null;
			if (match.Groups["local"].Success)
				localFunction = match.Groups["local"].Value;
			return match.Groups["outer"].Value.Length > 0 ? match.Groups["outer"].Value : null;
		}
	}

	/// <summary>
	/// Visual Studio's Stack Trace Explorer: a stack trace pasted from a log or a bug report, whose frames go to the code of the
	/// open solution. A frame goes to its file and line when the file is on this machine, else to a file of the solution with the
	/// same name, else to the method the language services find by its name.
	/// </summary>
	[Contribution]
	public sealed class StackTraceExplorerPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.StackTraceExplorer}", "PadIcons.CallStack");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => StackTraceExplorerViewModel.Instance.Control, cancellationToken);
	}

	/// <summary>What the <see cref="StackTraceExplorerPad"/> tool window shows. There is one, created on the UI thread.</summary>
	sealed class StackTraceExplorerViewModel
	{
		static StackTraceExplorerViewModel instance;

		public static StackTraceExplorerViewModel Instance => instance ??= new StackTraceExplorerViewModel();

		readonly TextBox input;
		readonly ListBox frames;
		readonly TextBlock status;

		/// <summary>The content of the tool window.</summary>
		public FrameworkElement Control { get; }

		StackTraceExplorerViewModel()
		{
			input = new TextBox {
				AcceptsReturn = true,
				TextWrapping = TextWrapping.NoWrap,
				Height = 90,
				VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
			}.Localized(FrameworkElement.ToolTipProperty, "${res:MainWindow.Windows.Debug.StackTraceExplorer.Input}");
			input.TextChanged += (_, _) => Refresh();
			var paste = new Button {
				Padding = new Thickness(8, 1, 8, 1),
				HorizontalAlignment = HorizontalAlignment.Left,
			}.Localized(ContentControl.ContentProperty, "${res:MainWindow.Windows.Debug.StackTraceExplorer.Paste}");
			paste.Click += (_, _) => {
				if (SD.Clipboard.GetText() is { Length: > 0 } text)
					input.Text = text;
			};
			status = new TextBlock { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
			var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2) };
			bar.Children.Add(paste);
			bar.Children.Add(status);

			frames = new ListBox { DisplayMemberPath = nameof(StackTraceLine.Text) };
			frames.MouseDoubleClick += (_, _) => OpenSelected();
			frames.KeyDown += (_, e) => {
				if (e.Key == Key.Enter) {
					OpenSelected();
					e.Handled = true;
				}
			};

			var panel = new DockPanel();
			DockPanel.SetDock(bar, Dock.Top);
			DockPanel.SetDock(input, Dock.Top);
			panel.Children.Add(bar);
			panel.Children.Add(input);
			panel.Children.Add(frames);
			Control = panel;
		}

		/// <summary>The pasted text; for tests.</summary>
		internal string Text {
			get => input.Text;
			set => input.Text = value;
		}

		internal IReadOnlyList<StackTraceLine> Lines => frames.Items.OfType<StackTraceLine>().ToList();

		/// <summary>What the window last said about a frame it could not open.</summary>
		internal string Status => status.Text;

		void Refresh()
		{
			frames.ItemsSource = StackTraceParser.Parse(input.Text);
			status.Text = string.Empty;
		}

		void OpenSelected()
		{
			if (frames.SelectedItem is StackTraceLine line)
				OpenAsync(line).FireAndForget();
		}

		/// <summary>Goes to the code of <paramref name="line"/>, as a double click does. False when none was found.</summary>
		internal async Task<bool> OpenAsync(StackTraceLine line)
		{
			status.Text = string.Empty;
			if (!line.IsFrame)
				return false;
			var target = FindFile(line) ?? await FindMethodAsync(line).ConfigureAwait(true);
			if (target is not var (file, lineNumber)) {
				status.Text = StringParser.Parse("${res:MainWindow.Windows.Debug.StackTraceExplorer.NotFound}");
				return false;
			}
			SD.FileService.JumpToFilePosition(FileName.Create(file), Math.Max(1, lineNumber), 1);
			return true;
		}

		/// <summary>The frame's own file, or a file of the solution with its name.</summary>
		static (string, int)? FindFile(StackTraceLine line)
		{
			if (string.IsNullOrEmpty(line.File))
				return null;
			if (File.Exists(line.File))
				return (line.File, line.Line);
			// A path of another machine (a build server, another OS): its file name, with as many folders as match.
			string[] wanted = line.File.Split('/', '\\');
			var best = SolutionFiles()
				.Where(file => string.Equals(Path.GetFileName(file), wanted[^1], StringComparison.OrdinalIgnoreCase))
				.Select(file => (file, score: MatchingFolders(file.Split('/', '\\'), wanted)))
				.OrderByDescending(candidate => candidate.score)
				.FirstOrDefault();
			return best.file != null ? (best.file, line.Line) : null;
		}

		static int MatchingFolders(string[] have, string[] wanted)
		{
			int count = 0;
			while (count < have.Length && count < wanted.Length
				&& string.Equals(have[^(count + 1)], wanted[^(count + 1)], StringComparison.OrdinalIgnoreCase))
				count++;
			return count;
		}

		static IEnumerable<string> SolutionFiles()
		{
			var solution = SD.ProjectService.CurrentSolution;
			if (solution == null)
				return Enumerable.Empty<string>();
			return solution.Projects
				.SelectMany(project => project.Items.OfType<FileProjectItem>())
				.Select(item => item.FileName.ToString())
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
		}

		/// <summary>The method the language services find by its name, on the frame's type.</summary>
		static async Task<(string, int)?> FindMethodAsync(StackTraceLine line)
		{
			if (string.IsNullOrEmpty(line.MethodName) || SD.ProjectService.CurrentSolution == null)
				return null;
			string typeName = line.TypeName ?? string.Empty;
			string simpleType = typeName.Split('.').LastOrDefault() ?? string.Empty;
			// A generic type is named Type`1 in a stack trace.
			int tick = simpleType.IndexOf('`');
			if (tick > 0)
				simpleType = simpleType[..tick];
			bool IsMethod(string name) => name == line.MethodName || name.StartsWith(line.MethodName + "(", StringComparison.Ordinal)
				|| name.StartsWith(line.MethodName + "<", StringComparison.Ordinal);
			bool OnType(string container) => !string.IsNullOrEmpty(container)
				&& (container == typeName || container.EndsWith("." + simpleType, StringComparison.Ordinal) || container == simpleType
					|| container.StartsWith(simpleType + "<", StringComparison.Ordinal) || typeName.EndsWith(container, StringComparison.Ordinal));
			try {
				var symbols = await FindSymbolsAsync(line.MethodName).ConfigureAwait(true);
				var found = symbols.FirstOrDefault(symbol => IsMethod(symbol.Name) && OnType(symbol.Container))
					?? (string.IsNullOrEmpty(simpleType) ? symbols.FirstOrDefault(symbol => IsMethod(symbol.Name)) : null);
				return found == null ? null : (found.Target.FileName, found.Target.Position.Line);
			} catch (Exception ex) {
				LoggingService.Warn("Stack Trace Explorer: searching symbols failed. " + ex.Message);
				return null;
			}
		}

		/// <summary>The workspace symbols the Go To dialog finds: the language servers', and the C#/Visual Basic workspace's.</summary>
		static async Task<IReadOnlyList<SymbolNavigationNode>> FindSymbolsAsync(string text)
		{
			var none = CancellationToken.None;
			var requests = new List<Task<IReadOnlyList<SymbolNavigationNode>>> {
				LanguageServices.Lsp.LspServiceManager.FindWorkspaceSymbolsAsync(text, none),
			};
			if (SD.GetService<LanguageServiceRegistry>() is { } registry) {
				var services = new[] { ".cs", ".vb" }.Select(extension => registry.TryGetService(extension, out var service) ? service : null)
					.OfType<ILanguageServerFeatures>().Distinct();
				requests.AddRange(services.Select(service => service.FindWorkspaceSymbolsAsync(text, none)));
			}
			return (await Task.WhenAll(requests).ConfigureAwait(true)).SelectMany(symbols => symbols).ToArray();
		}
	}
}
