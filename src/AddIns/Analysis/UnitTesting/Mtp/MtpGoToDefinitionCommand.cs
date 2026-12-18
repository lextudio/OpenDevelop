using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.UnitTesting.Mtp
{
	sealed class MtpGoToDefinitionCommand : ICommand
	{
		readonly MtpTestNode node;
		readonly IProject project;

		public MtpGoToDefinitionCommand(MtpTestNode node, IProject project)
		{
			this.node = node;
			this.project = project;
		}

		public event EventHandler CanExecuteChanged { add { } remove { } }

		public bool CanExecute(object parameter)
		{
			return ResolveFile() != null;
		}

		public void Execute(object parameter)
		{
			var resolved = ResolveFile();
			if (resolved == null)
				return;

			SD.FileService.PreviewFilePosition(FileName.Create(resolved.FileName), resolved.Line, 1);
		}

		FilePosition ResolveFile()
		{
			var methodName = GetMethodName();
			if (!string.IsNullOrEmpty(node.LocationFile) && File.Exists(node.LocationFile)) {
				return new FilePosition(node.LocationFile, FindLine(ReadLines(node.LocationFile), methodName, GetTypeName(), node.LocationLineStart));
			}

			return FindInProjectFiles(methodName, GetTypeName());
		}

		FilePosition FindInProjectFiles(string methodName, string typeName)
		{
			if (string.IsNullOrEmpty(methodName))
				return null;

			foreach (var fileName in GetProjectSourceFiles()) {
				var line = FindLine(ReadLines(fileName), methodName, typeName);
				if (line > 0)
					return new FilePosition(fileName, line);
			}

			return null;
		}

		IEnumerable<string> GetProjectSourceFiles()
		{
			var files = project.Items
				.OfType<FileProjectItem>()
				.Select(item => item.FileName?.ToString())
				.Where(IsSourceFile);

			var projectDirectory = project.Directory?.ToString();
			if (!string.IsNullOrEmpty(projectDirectory) && Directory.Exists(projectDirectory)) {
				files = files.Concat(Directory.EnumerateFiles(projectDirectory, "*", SearchOption.AllDirectories)
					.Where(fileName => IsSourceFile(fileName) && !IsUnderBuildOutputDirectory(projectDirectory, fileName)));
			}

			return files.Distinct(StringComparer.OrdinalIgnoreCase);
		}

		static string[] ReadLines(string fileName)
		{
			try {
				return File.ReadAllLines(fileName);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				return Array.Empty<string>();
			}
		}

		// How far below the line the test host reports the method's own line may be: the host reports the line of the test
		// attribute, and a theory's data rows sit between the two.
		const int MaxLinesFromReportedLine = 200;

		/// <summary>
		/// The 1-based line of the test method <paramref name="methodName"/> of <paramref name="typeName"/> in
		/// <paramref name="lines"/>, or 0 when the file does not mention the type. With the line the test host reported
		/// (its attribute's), the method's own declaration at or below it, else that line; without it, the first whole
		/// <paramref name="methodName"/> from the type's first mention on.
		/// </summary>
		internal static int FindLine(IReadOnlyList<string> lines, string methodName, string typeName, int? reportedLine = null)
		{
			if (reportedLine is int reported && reported >= 1 && reported <= lines.Count) {
				int declaration = FindIdentifier(lines, methodName, reported - 1, Math.Min(lines.Count, reported - 1 + MaxLinesFromReportedLine));
				return declaration > 0 ? declaration : reported;
			}

			int typeLine = 0;
			var shortTypeName = ShortTypeName(typeName);
			if (!string.IsNullOrEmpty(shortTypeName)) {
				typeLine = FindIdentifier(lines, shortTypeName, 0, lines.Count);
				if (typeLine == 0)
					return 0;
			}
			int line = FindIdentifier(lines, methodName, Math.Max(typeLine - 1, 0), lines.Count);
			return line > 0 ? line : FindIdentifier(lines, methodName, 0, lines.Count);
		}

		/// <summary>
		/// The type's own name: "Inner" of "Namespace.Outer+Inner" (a nested type, or an F# module's type), without the
		/// generic arity of "Fixture`1".
		/// </summary>
		internal static string ShortTypeName(string typeName)
		{
			if (string.IsNullOrEmpty(typeName))
				return null;
			var name = typeName.Substring(typeName.LastIndexOfAny(new[] { '.', '+' }) + 1);
			int arity = name.IndexOf('`');
			return arity >= 0 ? name.Substring(0, arity) : name;
		}

		// The 1-based line of the first whole-identifier occurrence of name in lines [from, to); 0 if none. "Works" does not
		// match "WorksToo"; an F# ``name with spaces`` matches between its backticks.
		static int FindIdentifier(IReadOnlyList<string> lines, string name, int from, int to)
		{
			if (string.IsNullOrEmpty(name))
				return 0;
			for (int i = from; i < to; i++) {
				var line = lines[i];
				for (int index = line.IndexOf(name, StringComparison.Ordinal); index >= 0; index = line.IndexOf(name, index + 1, StringComparison.Ordinal)) {
					int after = index + name.Length;
					if ((index == 0 || !IsIdentifierChar(line[index - 1])) && (after == line.Length || !IsIdentifierChar(line[after])))
						return i + 1;
				}
			}
			return 0;
		}

		static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';

		string GetMethodName()
		{
			if (!string.IsNullOrEmpty(node.LocationMethodName))
				return node.LocationMethodName;

			var displayName = WithoutArguments(node.DisplayName);
			var dotIndex = displayName.LastIndexOf('.');
			return dotIndex >= 0 ? displayName.Substring(dotIndex + 1) : displayName;
		}

		string GetTypeName()
		{
			if (!string.IsNullOrEmpty(node.LocationType))
				return node.LocationType;

			var displayName = WithoutArguments(node.DisplayName);
			var dotIndex = displayName.LastIndexOf('.');
			return dotIndex > 0 ? displayName.Substring(0, dotIndex) : null;
		}

		// "Type.Method" of a theory case's "Type.Method(a: 1.5)", whose arguments may hold dots.
		static string WithoutArguments(string displayName)
		{
			int open = displayName.IndexOf('(');
			return open >= 0 ? displayName.Substring(0, open) : displayName;
		}

		// The languages the IDE builds test projects in.
		static bool IsSourceFile(string fileName)
		{
			var extension = Path.GetExtension(fileName);
			return !string.IsNullOrEmpty(extension)
				&& (extension.Equals(".cs", StringComparison.OrdinalIgnoreCase)
					|| extension.Equals(".vb", StringComparison.OrdinalIgnoreCase)
					|| extension.Equals(".fs", StringComparison.OrdinalIgnoreCase));
		}

		static bool IsUnderBuildOutputDirectory(string projectDirectory, string fileName)
		{
			var relativePath = FileUtility.GetRelativePath(projectDirectory, fileName);
			return relativePath.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
				|| relativePath.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
		}

		sealed class FilePosition
		{
			public FilePosition(string fileName, int line)
			{
				FileName = fileName;
				Line = line > 0 ? line : 1;
			}

			public string FileName { get; }
			public int Line { get; }
		}
	}
}
