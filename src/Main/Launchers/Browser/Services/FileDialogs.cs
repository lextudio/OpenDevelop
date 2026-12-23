using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices.JavaScript;
using System.Windows;
using System.Windows.Controls;
using ProGPU.Wpf.Interop;

namespace OpenDevelop.Launchers.Browser;

/// <summary>
/// The IDE's file dialogs, over the files in the page. The browser's own pickers, which OpenAvalon shows, know only the computer: they do
/// not reach the samples or a folder that is open already, and give one file where a project needs its folder. A button here opens a folder.
/// </summary>
sealed partial class FileDialogs
{
	static string lastFolder = "/";

	readonly PortableFileDialogRequest request;
	readonly bool isSave, picksFolder;
	readonly string[] masks;
	readonly Window window;
	readonly TextBlock location = new() { Margin = new(0, 0, 0, 6) };
	readonly TextBlock question = new() { Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
	readonly ListBox entries = new();
	readonly TextBox name = new() { Margin = new(0, 8, 0, 8) };
	readonly Button accept = new() { IsDefault = true, MinWidth = 80, Margin = new(0, 0, 8, 0) };
	string folder = "/";
	string[] result = [];
	/// <summary>The existing file about which the user was asked.</summary>
	string? replaced;

	[JSImport("globalThis.shell.folders.available")]
	private static partial bool HasFolders();

	/// <returns>The folder's path in the page, or null.</returns>
	[JSImport("globalThis.shell.folders.pick")]
	private static partial Task<string?> PickFolder();

	/// <summary>In place of OpenAvalon's.</summary>
	public static void Register(string startFolder)
	{
		lastFolder = startFolder;
		if (PortableWpfServiceRegistry.TryGetFileDialogService(PortableWpfServiceKey.PresentationFramework, out var service))
			service.RegisterResult(request => new FileDialogs(request).Show());
	}

	FileDialogs(PortableFileDialogRequest request)
	{
		this.request = request;
		isSave = request.Kind == "SaveFile";
		picksFolder = request.Kind == "PickFolder";
		string[] filter = request.Filter.Split('|'); // text|masks|text|masks; the index starts with 1
		masks = filter.ElementAtOrDefault(Math.Max(0, request.FilterIndex - 1) * 2 + 1)?.Split(';', StringSplitOptions.TrimEntries) ?? ["*"];
		string action = AcceptText;
		accept.Content = action;
		name.Text = Path.GetFileName(request.SuggestedItemName);
		var computer = new Button { Content = "Open a folder of this computer...", Padding = new(8, 1, 8, 1), Margin = new(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Left };
		computer.Visibility = HasFolders() ? Visibility.Visible : Visibility.Collapsed;
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
		buttons.Children.Add(accept);
		buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 });
		var panel = new DockPanel { Margin = new(12) };
		foreach (var (element, dock) in new (UIElement, Dock)[] { (computer, Dock.Top), (location, Dock.Top), (buttons, Dock.Bottom), (name, Dock.Bottom), (question, Dock.Bottom) }) {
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
		accept.Click += (_, _) => Accept();
		computer.Click += async (_, _) => {
			computer.IsEnabled = false;
			try {
				if (await PickFolder() is { } opened)
					GoTo(opened);
			} finally {
				computer.IsEnabled = true;
			}
		};
		window.Loaded += (_, _) => name.Focus();
	}

	string AcceptText => isSave ? "Save" : picksFolder ? "Select" : "Open";

	PortableFileDialogResult? Show()
	{
		string? start = new[] { request.InitialDirectory, lastFolder, request.DefaultDirectory }.FirstOrDefault(path => path.Length > 0 && Directory.Exists(path));
		string kept = name.Text;
		GoTo(start ?? "/");
		name.Text = kept;
		Window? owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(candidate => candidate.IsActive) ?? Application.Current?.MainWindow;
		if (owner is { IsVisible: true } && owner != window)
			window.Owner = owner;
		if (window.ShowDialog() != true)
			return null;
		lastFolder = folder;
		return new PortableFileDialogResult(result);
	}

	void GoTo(string path)
	{
		string target = Path.GetFullPath(path);
		var items = new List<string>();
		try {
			if (target != "/")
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
			GoTo(Path.Combine(folder, entry));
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
