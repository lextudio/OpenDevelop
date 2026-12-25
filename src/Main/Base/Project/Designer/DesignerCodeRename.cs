#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.Designer
{
	/// <summary>
	/// The part of a designer's rename that is in the project's code: the uses of the field that stands for the element. The
	/// designer prepares it first, which can refuse the name, then renames the element in its own document, and applies it after
	/// that. It goes with the entry of the designer's undo history, so that one step takes both back.
	/// The files it changes are open in the editor afterwards and not saved, as after a rename in the code.
	/// </summary>
	public sealed class DesignerCodeRename
	{
		/// <summary>Finds the new texts of the files that change, by path. While preparing, it is not called on the main thread.</summary>
		public delegate IReadOnlyDictionary<string, string> Renamer(IReadOnlyDictionary<string, string> sources, string oldName, string newName);

		readonly string oldName, newName;
		readonly Renamer rename;
		readonly Dictionary<string, (string Before, string After)> files;

		DesignerCodeRename(string oldName, string newName, Renamer rename, Dictionary<string, (string, string)> files)
			=> (this.oldName, this.newName, this.rename, this.files) = (oldName, newName, rename, files);

		/// <summary>Finds the uses in the project that has <paramref name="codeFile"/>, on the main thread. Null: there are none.</summary>
		/// <param name="codeFile">A file of the class, which tells the language.</param>
		/// <param name="generated">Whether the class gets the field from generated code; see <see cref="MemberRename.Rename"/>.</param>
		/// <exception cref="ArgumentException">The new name cannot be used; the message is for the user.</exception>
		public static Task<DesignerCodeRename?> PrepareAsync(string codeFile, string className, string oldName, string newName, bool generated)
		{
			var visualBasic = Path.GetExtension(codeFile).Equals(".vb", StringComparison.OrdinalIgnoreCase);
			return PrepareAsync(codeFile, oldName, newName, (sources, from, to) => MemberRename.Rename(sources, visualBasic, className, from, to, generated));
		}

		/// <summary>As above, for a designer whose code names the element in its own way.</summary>
		/// <param name="rename">Finds the changes in the sources of the project in the language of <paramref name="codeFile"/>.</param>
		public static async Task<DesignerCodeRename?> PrepareAsync(string codeFile, string oldName, string newName, Renamer rename)
		{
			var extension = Path.GetExtension(codeFile);
			var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { codeFile };
			if (SD.ProjectService.FindProjectContainingFile(FileName.Create(codeFile)) is { } project)
				paths.UnionWith(project.Items.OfType<FileProjectItem>().Where(item => item.ItemType == ItemType.Compile)
					.Select(item => item.FileName.ToString()).Where(path => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)));
			// What the editor shows can be ahead of the file.
			var texts = paths.Where(path => SD.FileService.GetOpenedFile(FileName.Create(path)) != null)
				.ToDictionary(path => path, path => SD.FileService.GetFileContent(FileName.Create(path)).Text);
			var changed = await Task.Run(() => {
				foreach (var path in paths.Where(path => !texts.ContainsKey(path) && File.Exists(path)))
					texts.Add(path, File.ReadAllText(path));
				return rename(texts, oldName, newName);
			});
			return changed.Count == 0 ? null : new DesignerCodeRename(oldName, newName, rename,
				changed.ToDictionary(file => file.Key, file => (texts[file.Key], file.Value)));
		}

		public void Apply() => Change(undo: false);
		public void Undo() => Change(undo: true);

		void Change(bool undo)
		{
			try {
				var current = files.Keys.Where(File.Exists).ToDictionary(path => path, path => SD.FileService.GetFileContent(FileName.Create(path)).Text);
				var exact = current.All(file => file.Value == (undo ? files[file.Key].After : files[file.Key].Before));
				// The user has gone on in the code: rename what is there now.
				var changed = exact ? current.Keys.ToDictionary(path => path, path => undo ? files[path].Before : files[path].After)
					: rename(current, undo ? newName : oldName, undo ? oldName : newName);
				foreach (var (path, text) in changed)
					Replace(path, text);
			} catch (Exception exception) {
				LoggingService.Warn("Could not rename " + oldName + " in the code: " + exception.Message, exception);
				SD.StatusBar.SetMessage(exception.Message, highlighted: true);
			}
		}

		static void Replace(string path, string text)
		{
			// The designer stays the active view.
			if (SD.FileService.OpenFile(FileName.Create(path), switchToOpenedView: false)?.GetService(typeof(ITextEditor)) is not ITextEditor editor)
				throw new InvalidOperationException("The editor could not open " + Path.GetFileName(path) + ".");
			using (editor.Document.OpenUndoGroup())
				editor.Document.Text = text;
		}
	}
}
