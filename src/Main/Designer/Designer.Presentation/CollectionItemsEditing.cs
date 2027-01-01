using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;

using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>A Properties-pad descriptor that exposes a host-published plain item list
/// (<see cref="DesignerPropertyInfo.CollectionItems"/>).</summary>
public interface IItemsCollectionProperty
{
	IReadOnlyList<string> CollectionItems { get; }
	IReadOnlyList<string> CollectionItemKinds { get; }
	bool SupportsDataGridColumnKinds { get; }
}

/// <summary>Supplies the canonical host identifier when a property-grid descriptor has to use a
/// display-safe name (for example, a dotted protocol name represented as an Xceed binding name).</summary>
public interface IItemsCollectionPropertyName
{
	string PropertyName { get; }
}

/// <summary>The Properties pad's selected object, which commits an edited item list.</summary>
public interface IItemsCollectionEditorHost
{
	void SetItems(string propertyName, IReadOnlyList<DesignerCollectionItemEdit> items);
}

/// <summary>An optional asynchronous form of the items-editor host contract. Framework editors
/// call it when present so a remote designer can confirm the mutation before reporting success.</summary>
public interface IAsyncItemsCollectionEditorHost
{
	Task SetItemsAsync(string propertyName, IReadOnlyList<DesignerCollectionItemEdit> items);
}

/// <summary>
/// The shared "…" flow behind an <c>ItemsCollection</c> Properties-pad row, used by every designer
/// whose host publishes one: open <see cref="CollectionItemsDialog"/> (or a test edit) over the
/// row's items and commit only an accepted, changed list to the row's host.
/// </summary>
public static class CollectionItemsEditing
{
	// DevFlow supplies an edit script instead of a modal dialog so the real editor button and
	// commit path can be exercised; normal use never sets it. Returning false cancels.
	public static Func<CollectionItemsEditModel, bool>? TestEdit { get; set; }
	public static Exception? TestException { get; set; }
	sealed class EditTask
	{
		public Task Value { get; init; } = Task.CompletedTask;
	}
	static readonly ConditionalWeakTable<Button, EditTask> editTasks = new();

	/// <summary>Associates a real editor button with its in-flight commit. Scripted automation
	/// retrieves only this button's task, so unrelated designers cannot cross-await each other.</summary>
	public static void TrackEdit(Button button, Task task)
	{
		editTasks.Remove(button);
		editTasks.Add(button, new EditTask { Value = task });
	}

	/// <summary>The outcome of <see cref="RunScriptedEdit"/>.</summary>
	public sealed record ScriptedEditResult(bool Success, string? Error, string[]? Before, string[]? After, bool Committed);

	/// <summary>
	/// Applies an edit script to a model, as a user would in the dialog: ';'-separated
	/// <c>add:&lt;afterIndex&gt;:&lt;text&gt;</c>, <c>remove:&lt;i&gt;</c>, <c>up:&lt;i&gt;</c>,
	/// <c>down:&lt;i&gt;</c>, <c>rename:&lt;i&gt;:&lt;text&gt;</c>, or <c>cancel</c>. Returns false for
	/// cancel; throws for an unknown or rejected step.
	/// </summary>
	public static bool ApplyScript(CollectionItemsEditModel model, string script)
	{
		foreach (var step in (script ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)) {
			var parts = step.Split(':', 3);
			var index = parts.Length > 1 && int.TryParse(parts[1], out var parsed) ? parsed : -1;
			if (parts[0] == "cancel")
				return false;
			var ok = parts[0] switch {
				"add" => model.Add(parts.Length > 2 ? parts[2] : "", index) >= 0,
				"add-checkbox" => model.SupportsDataGridColumnKinds && model.Add(parts.Length > 2 ? parts[2] : "", index, "CheckBox") >= 0,
				"add-combo" => model.SupportsDataGridColumnKinds && model.Add(parts.Length > 2 ? parts[2] : "", index, "ComboBox") >= 0,
				"remove" => model.Remove(index),
				"up" => model.MoveUp(index),
				"down" => model.MoveDown(index),
				"rename" => model.Rename(index, parts.Length > 2 ? parts[2] : ""),
				_ => throw new ArgumentException("Unknown items edit step: " + step)
			};
			if (!ok)
				throw new ArgumentException("Items edit step was rejected: " + step);
		}
		return true;
	}

	/// <summary>Clicks a rendered "…" items button with <paramref name="script"/> applied in place of
	/// the modal dialog, exercising the real button handler and commit path (DevFlow seam).</summary>
	public static ScriptedEditResult RunScriptedEdit(Button button, string script)
	{
		string[]? before = null;
		string[]? after = null;
		var committed = false;
		TestException = null;
		TestEdit = model => {
			before = model.Entries.Select(entry => entry.Text).ToArray();
			if (!ApplyScript(model, script))
				return false;
			after = model.Entries.Select(entry => entry.Text).ToArray();
			// The editor commits only an accepted AND changed list; report that decision.
			committed = model.IsChanged;
			return true;
		};
		try {
			button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
		} finally {
			TestEdit = null;
		}
		return TestException != null
			? new ScriptedEditResult(false, TestException.Message, before, after, false)
			: new ScriptedEditResult(true, null, before, after, committed);
	}

	/// <summary>Asynchronously runs a scripted edit and waits for an asynchronous host commit.
	/// This keeps a remote host rejection visible to DevFlow instead of treating dialog closure as
	/// commit success.</summary>
	public static async Task<ScriptedEditResult> RunScriptedEditAsync(Button button, string script)
	{
		string[]? before = null;
		string[]? after = null;
		var committed = false;
		TestException = null;
		TestEdit = model => {
			before = model.Entries.Select(entry => entry.Text).ToArray();
			if (!ApplyScript(model, script))
				return false;
			after = model.Entries.Select(entry => entry.Text).ToArray();
			committed = model.IsChanged;
			return true;
		};
		try {
			button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
			if (editTasks.TryGetValue(button, out var editTask))
				await editTask.Value;
		} finally {
			TestEdit = null;
		}
		return TestException != null
			? new ScriptedEditResult(false, TestException.Message, before, after, false)
			: new ScriptedEditResult(true, null, before, after, committed);
	}

	/// <summary>Runs the editor for <paramref name="descriptor"/> on <paramref name="instance"/>
	/// (the row's own selected object). Failures go to <paramref name="reportError"/>, or to
	/// <see cref="TestException"/> while a test edit is active.</summary>
	public static Task Edit(object? instance, PropertyDescriptor? descriptor, Window? owner, Action<Exception> reportError)
	{
		return EditCoreAsync(instance, descriptor, owner, reportError);
	}

	/// <summary>The title of the dialog, which names what the property holds.</summary>
	public static string TitleFor(string propertyName) => propertyName switch {
		"Columns" => DesignerText.Get("Designer.Edit.Columns", "Edit Columns"),
		"Nodes" => DesignerText.Get("Designer.Edit.Nodes", "Edit Nodes"),
		"Lines" => DesignerText.Get("Designer.Edit.Lines", "Edit Lines"),
		"TabPages" => DesignerText.Get("Designer.Edit.TabPages", "Edit Tab Pages"),
		_ => DesignerText.Get("Designer.Edit.Items", "Edit Items")
	};

	static async Task EditCoreAsync(object? instance, PropertyDescriptor? descriptor, Window? owner, Action<Exception> reportError)
	{
		try {
			if (instance is not IItemsCollectionEditorHost host || descriptor is not IItemsCollectionProperty property)
				throw new InvalidOperationException("The items editor is not hosted by a designer Properties pad.");
			var model = new CollectionItemsEditModel(property.CollectionItems, property.CollectionItemKinds, property.SupportsDataGridColumnKinds);
			var propertyName = (descriptor as IItemsCollectionPropertyName)?.PropertyName ?? descriptor.Name;
			var accepted = TestEdit != null
				? TestEdit(model)
				: new CollectionItemsDialog(model) { Owner = DialogOwner.ActiveOr(owner), Title = TitleFor(propertyName) }.ShowDialog() == true;
			if (accepted && model.IsChanged) {
				if (host is IAsyncItemsCollectionEditorHost asyncHost)
					await asyncHost.SetItemsAsync(propertyName, model.ToEdits());
				else
					host.SetItems(propertyName, model.ToEdits());
			}
		} catch (Exception exception) {
			if (TestEdit != null) {
				TestException = exception;
				return;
			}
			reportError(exception);
		}
	}
}

/// <summary>A small list editor over <see cref="CollectionItemsEditModel"/>: add, remove,
/// reorder and rename items; OK commits, Cancel discards.</summary>
public sealed class CollectionItemsDialog : Window
{
	readonly CollectionItemsEditModel model;
	readonly ListBox list = new() { DisplayMemberPath = nameof(CollectionItemsEditModel.Entry.Text), MinHeight = 160 };
	readonly TextBox text = new() { Margin = new Thickness(0, 6, 0, 0) };
	bool syncing;

	public CollectionItemsDialog(CollectionItemsEditModel model)
	{
		this.model = model;
		Title = CollectionItemsEditing.TitleFor("");
		Width = 360;
		Height = 320;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		ResizeMode = ResizeMode.CanResizeWithGrip;
		list.ItemsSource = model.Entries;

		Button Command(string label, Action action)
		{
			var button = new Button { Content = label, Margin = new Thickness(0, 0, 0, 4), MinWidth = 80 };
			button.Click += (_, _) => action();
			return button;
		}
		var commands = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
		if (model.SupportsDataGridColumnKinds) {
			string AddKind(string kind) => string.Format(DesignerText.Get("Designer.Items.AddKind", "Add {0}"), kind);
			commands.Children.Add(Command(AddKind("Text"), () => Select(model.Add("Column " + (model.Entries.Count + 1), list.SelectedIndex, "Text"))));
			commands.Children.Add(Command(AddKind("CheckBox"), () => Select(model.Add("Column " + (model.Entries.Count + 1), list.SelectedIndex, "CheckBox"))));
			commands.Children.Add(Command(AddKind("ComboBox"), () => Select(model.Add("Column " + (model.Entries.Count + 1), list.SelectedIndex, "ComboBox"))));
		} else commands.Children.Add(Command(DesignerText.Button("Global.AddButtonText", "Add"), () => Select(model.Add("Item " + (model.Entries.Count + 1), list.SelectedIndex))));
		commands.Children.Add(Command(DesignerText.Button("Global.RemoveButtonText", "Remove"), () => { var index = list.SelectedIndex; if (model.Remove(index)) Select(Math.Min(index, model.Entries.Count - 1)); }));
		commands.Children.Add(Command(DesignerText.Button("Global.MoveUp", "Move Up"), () => { var index = list.SelectedIndex; if (model.MoveUp(index)) Select(index - 1); }));
		commands.Children.Add(Command(DesignerText.Button("Global.MoveDown", "Move Down"), () => { var index = list.SelectedIndex; if (model.MoveDown(index)) Select(index + 1); }));

		var ok = new Button { Content = DesignerText.Button("Global.OKButtonText", "OK"), IsDefault = true, MinWidth = 75, Margin = new Thickness(0, 0, 6, 0) };
		ok.Click += (_, _) => DialogResult = true;
		var cancel = new Button { Content = DesignerText.Button("Global.CancelButtonText", "Cancel"), IsCancel = true, MinWidth = 75 };
		var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
		footer.Children.Add(ok);
		footer.Children.Add(cancel);

		var body = new DockPanel();
		DockPanel.SetDock(commands, Dock.Right);
		body.Children.Add(commands);
		var left = new DockPanel();
		DockPanel.SetDock(text, Dock.Bottom);
		left.Children.Add(text);
		left.Children.Add(list);
		body.Children.Add(left);
		var root = new DockPanel { Margin = new Thickness(10) };
		DockPanel.SetDock(footer, Dock.Bottom);
		root.Children.Add(footer);
		root.Children.Add(body);
		Content = root;
		SetResourceReference(BackgroundProperty, "ToolWindowBackground");

		list.SelectionChanged += (_, _) => {
			syncing = true;
			text.Text = (list.SelectedItem as CollectionItemsEditModel.Entry)?.Text ?? "";
			text.IsEnabled = list.SelectedItem != null;
			syncing = false;
		};
		text.TextChanged += (_, _) => {
			if (syncing || list.SelectedIndex < 0)
				return;
			var index = list.SelectedIndex;
			model.Rename(index, text.Text);
			list.Items.Refresh();
			list.SelectedIndex = index;
		};
		Select(model.Entries.Count > 0 ? 0 : -1);
	}

	void Select(int index)
	{
		list.SelectedIndex = index;
		if (index >= 0)
			list.ScrollIntoView(list.SelectedItem);
	}
}
