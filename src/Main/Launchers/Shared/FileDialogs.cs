using System.IO;
using System.IO.Enumeration;
using System.Windows;
using System.Windows.Controls;
using ProGPU.Wpf.Interop;

namespace OpenDevelop.Launchers;

/// <summary>
/// The IDE's file dialogs where the platform's own pickers, which OpenAvalon shows, do not reach the IDE's files: they give one document
/// where a project needs its folder. A button leads to the files outside.
/// </summary>
sealed class FileDialogs
{
	/// <summary>The button to the files outside the IDE's own.</summary>
	/// <param name="Text">What the button says for a dialog, or null where it has no use.</param>
	/// <param name="Pick">Returns the chosen folder, to which the dialog goes, or files, which it accepts; or null.</param>
	/// <param name="IsOpen">Whether a path is in a folder that was picked. The dialogs do not go above it, and may start there.</param>
	public sealed record Outside(Func<PortableFileDialogRequest, string?> Text, Func<PortableFileDialogRequest, Task<string[]?>> Pick, Func<string, bool>? IsOpen = null);

	static string root = "/", lastFolder = "/";
	static Outside? outside;

	readonly PortableFileDialogRequest request;
	readonly bool isSave, picksFolder;
	string[] masks;
	readonly Window window;
	readonly TextBlock location = new() { Margin = new(0, 0, 0, 6) };
	readonly TextBlock question = new() { Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
	readonly ListBox entries = new();
	readonly ComboBox kinds = new() { MinWidth = 120, MaxWidth = 280, Margin = new(0, 0, 8, 0), HorizontalAlignment = HorizontalAlignment.Left };
	readonly TextBox name = new() { Margin = new(0, 8, 0, 8) };
	readonly Button accept = new() { IsDefault = true, MinWidth = 80, Margin = new(0, 0, 8, 0) };
	string folder = "/";
	string[] result = [];
	/// <summary>The existing file about which the user was asked.</summary>
	string? replaced;

	/// <summary>In place of OpenAvalon's.</summary>
	/// <param name="rootFolder">The highest folder that the dialogs show.</param>
	/// <param name="startFolder">The folder of the first dialog.</param>
	public static void Register(string rootFolder, string startFolder, Outside? outsideFiles)
	{
		root = Path.GetFullPath(rootFolder);
		lastFolder = startFolder;
		outside = outsideFiles;
		if (PortableWpfServiceRegistry.TryGetFileDialogService(PortableWpfServiceKey.PresentationFramework, out var service))
			service.RegisterResult(request => new FileDialogs(request).Show());
	}

	FileDialogs(PortableFileDialogRequest request)
	{
		this.request = request;
		isSave = request.Kind == "SaveFile";
		picksFolder = request.Kind == "PickFolder";
		string[] filter = request.Filter.Split('|'); // text|masks|text|masks; the index starts with 1
		int kind = Math.Clamp(request.FilterIndex - 1, 0, Math.Max(0, filter.Length / 2 - 1));
		masks = MasksOf(filter, kind);
		foreach (string[] textAndMasks in filter.Chunk(2).Where(pair => pair.Length == 2))
			kinds.Items.Add(textAndMasks[0]);
		kinds.SelectedIndex = kinds.Items.Count > 0 ? kind : -1;
		kinds.Visibility = kinds.Items.Count > 1 && !picksFolder ? Visibility.Visible : Visibility.Collapsed;
		string action = AcceptText;
		accept.Content = action;
		name.Text = Path.GetFileName(request.SuggestedItemName);
		string? outsideText = outside?.Text(request);
		var other = new Button { Content = outsideText, Padding = new(8, 1, 8, 1), Margin = new(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Left };
		other.Visibility = outsideText != null ? Visibility.Visible : Visibility.Collapsed;
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
		buttons.Children.Add(accept);
		buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 });
		var bottom = new DockPanel();
		DockPanel.SetDock(buttons, Dock.Right);
		bottom.Children.Add(buttons);
		bottom.Children.Add(kinds);
		var panel = new DockPanel { Margin = new(12) };
		foreach (var (element, dock) in new (UIElement, Dock)[] { (other, Dock.Top), (location, Dock.Top), (bottom, Dock.Bottom), (name, Dock.Bottom), (question, Dock.Bottom) }) {
			DockPanel.SetDock(element, dock);
			panel.Children.Add(element);
		}
		panel.Children.Add(entries);
		window = new Window {
			Title = request.Title.Length > 0 ? request.Title : action,
			Content = panel, Width = 520, Height = 420, ShowInTaskbar = false,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
		};
		entries.SelectionMode = request.AllowMultipleSelection && !picksFolder ? SelectionMode.Extended : SelectionMode.Single;
		entries.SelectionChanged += (_, _) => ShowSelection();
		entries.MouseDoubleClick += (_, _) => OpenSelection();
		name.TextChanged += (_, _) => HideQuestion();
		kinds.SelectionChanged += (_, _) => {
			masks = MasksOf(filter, kinds.SelectedIndex);
			string kept = name.Text;
			GoTo(folder);
			// The type of a new file is its extension.
			bool isRenamed = isSave && kept.Length > 0 && masks[0].StartsWith("*.") && masks[0].LastIndexOfAny(['*', '?']) == 0;
			name.Text = isRenamed ? Path.ChangeExtension(kept, masks[0][2..]) : kept;
		};
		accept.Click += (_, _) => Accept();
		other.Click += async (_, _) => {
			other.IsEnabled = false;
			try {
				if (await outside!.Pick(request) is not { Length: > 0 } picked || !window.IsVisible)
					return; // nothing picked, or the dialog was cancelled meanwhile
				if (Directory.Exists(picked[0]))
					GoTo(picked[0]);
				else
					Finish(picked);
			} catch (IOException e) {
				Ask(e.Message);
			} finally {
				other.IsEnabled = true;
			}
		};
		// On a tablet the focus in the name opens the keyboard over the list; there a name has to be typed only for a new file.
		window.Loaded += (_, _) => (isSave || !(OperatingSystem.IsAndroid() || OperatingSystem.IsIOS()) ? name : (UIElement)entries).Focus();
	}

	static string[] MasksOf(string[] filter, int kind) => filter.ElementAtOrDefault(kind * 2 + 1)?.Split(';', StringSplitOptions.TrimEntries) ?? ["*"];

	string AcceptText => isSave ? "Save" : picksFolder ? "Select" : "Open";

	PortableFileDialogResult? Show()
	{
		string? start = new[] { request.InitialDirectory, lastFolder, request.DefaultDirectory }.FirstOrDefault(path => path.Length > 0 && IsReachable(path) && Directory.Exists(path));
		string kept = name.Text;
		GoTo(start ?? root);
		name.Text = kept;
		Window? owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(candidate => candidate.IsActive) ?? Application.Current?.MainWindow;
		if (owner is { IsVisible: true } && owner != window)
			window.Owner = owner;
		if (window.ShowDialog() != true)
			return null;
		lastFolder = folder;
		return new PortableFileDialogResult(result);
	}

	static bool IsInRoot(string path) => (Path.GetFullPath(path).TrimEnd('/') + "/").StartsWith(root.TrimEnd('/') + "/", StringComparison.Ordinal);

	static bool IsReachable(string path) => IsInRoot(path) || outside?.IsOpen?.Invoke(Path.GetFullPath(path)) == true;

	/// <summary>The folder above, or the root from the top of a picked folder.</summary>
	string FolderAbove => outside?.IsOpen == null || Path.GetDirectoryName(folder) is { } above && IsReachable(above) ? Path.Combine(folder, "..") : root;

	void GoTo(string path)
	{
		string target = Path.GetFullPath(path);
		var items = new List<string>();
		try {
			if (target != root && target != "/")
				items.Add("../");
			items.AddRange(Directory.GetDirectories(target).Order().Select(child => Path.GetFileName(child) + "/"));
			if (!picksFolder)
				items.AddRange(Directory.GetFiles(target).Select(file => Path.GetFileName(file)).Where(IsShown).Order());
		} catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
			Ask(e.Message);
			return;
		}
		folder = target;
		location.Text = folder;
		if (!isSave)
			name.Text = "";
		entries.Items.Clear();
		foreach (string item in items)
			entries.Items.Add(item);
	}

	bool IsShown(string file) => masks.Any(mask => FileSystemName.MatchesSimpleExpression(mask == "*.*" ? "*" : mask, file));

	static bool IsFolder(string entry) => entry.EndsWith('/');

	void ShowSelection()
	{
		string[] files = entries.SelectedItems.Cast<string>().Where(entry => !IsFolder(entry)).ToArray();
		if (picksFolder && entries.SelectedItem is string chosen)
			name.Text = chosen;
		else if (files.Length == 1)
			name.Text = files[0];
		else if (files.Length > 1)
			name.Text = string.Join(" ", files.Select(file => $"\"{file}\""));
	}

	void OpenSelection()
	{
		if (entries.SelectedItem is not string entry)
			return;
		if (IsFolder(entry))
			GoTo(entry == "../" ? FolderAbove : Path.Combine(folder, entry));
		else
			Accept();
	}

	void Accept()
	{
		string text = name.Text.Trim();
		string path = Path.GetFullPath(Path.Combine(folder, text.TrimEnd('/')));
		if (picksFolder) {
			if (Directory.Exists(path))
				Finish(path);
			else
				Ask($"There is no folder {path}.");
		} else if (text.Length == 0) {
			return;
		} else if (text.StartsWith('"')) {
			string[] paths = text.Split('"', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(file => Path.Combine(folder, file)).ToArray();
			if (paths.FirstOrDefault(file => !File.Exists(file)) is { } missing)
				Ask($"There is no file {missing}.");
			else
				Finish(paths);
		} else if (Directory.Exists(path)) {
			GoTo(path);
		} else if (isSave) {
			Save(path);
		} else if (File.Exists(path)) {
			Finish(path);
		} else {
			Ask($"There is no file {path}.");
		}
	}

	void Save(string path)
	{
		// WPF would add it to the result, after the question about an existing file.
		if (!Path.HasExtension(path) && request.DefaultExtension.TrimStart('.') is { Length: > 0 } extension)
			path += "." + extension;
		if (!Directory.Exists(Path.GetDirectoryName(path))) {
			Ask($"There is no folder {Path.GetDirectoryName(path)}.");
		} else if (File.Exists(path) && replaced != path) {
			Ask($"{Path.GetFileName(path)} exists already.");
			replaced = path;
			accept.Content = "Replace";
		} else {
			Finish(path);
		}
	}

	void Finish(params string[] paths)
	{
		result = paths;
		window.DialogResult = true;
	}

	void Ask(string text)
	{
		question.Text = text;
		question.Visibility = Visibility.Visible;
	}

	void HideQuestion()
	{
		question.Visibility = Visibility.Collapsed;
		replaced = null;
		accept.Content = AcceptText;
	}
}
