using System.Collections;
using System.ComponentModel;
using System.ComponentModel.Design;
using System.Windows.Forms;
using System.Windows.Forms.Design;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Vb = Microsoft.CodeAnalysis.VisualBasic;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>What a component from the Toolbox has besides the defaults of its class, as in Visual Studio: its designer gives it values and parts
/// (InitializeNewComponent), such as the two pages of a TabControl, and they are written to the source.</summary>
sealed partial class DesignerHostService
{
	/// <summary>The values of a component at one time, and whether its code would have each.</summary>
	/// <param name="TableStyles">How many columns and rows of a table have a style.</param>
	sealed record ComponentValues(Dictionary<string, (object? Value, bool IsWritten)> Properties, (int Columns, int Rows) TableStyles);

	/// <summary>New components with their values from before a designer changed them.</summary>
	sealed class NewComponents
	{
		/// <summary>The component from the Toolbox itself, which the caller writes.</summary>
		public (IComponent Component, ComponentValues Before)? Main;
		public readonly List<(IComponent Component, ComponentValues Before)> Added = [];

		public void Add(DesignerHostService service, IComponent? component)
		{
			if (component != null && !DesignedComponents.IsNested(component)) Added.Add((component, service.ValuesOf(component)));
		}
	}

	/// <summary>Written with the control itself.</summary>
	static readonly HashSet<string> writtenAnyway = new(StringComparer.Ordinal) { "Name", "Location", "Size", "TabIndex" };

	/// <summary>Lets the designer of a new component initialize it. Tool bars are left out: theirs rearranges the menu bar of the form.</summary>
	NewComponents InitializeNew(IDesignerHost host, IComponent component)
	{
		var result = new NewComponents { Main = (component, ValuesOf(component)) };
		if (component is Control label && StartsWithAutoSize(label)) label.AutoSize = true;
		if (component is ToolStrip || host.GetDesigner(component) is not IComponentInitializer designer) return result;
		var changes = host.GetService(typeof(IComponentChangeService)) as IComponentChangeService;
		ComponentEventHandler onAdded = (_, e) => result.Add(this, e.Component);
		if (changes != null) changes.ComponentAdded += onAdded;
		try {
			// It is already in its container and has its place.
			designer.InitializeNewComponent(new Hashtable());
		} catch (Exception exception) {
			// The component is usable without; what the designer has done until then is written.
			Trace($"InitializeNewComponent of {component.GetType().FullName}: {exception}");
		} finally {
			if (changes != null) changes.ComponentAdded -= onAdded;
		}
		return result;
	}

	/// <summary>Labels, check boxes and radio buttons take the size of their text. Visual Studio knows it from the class of their Toolbox item.</summary>
	static bool StartsWithAutoSize(Control control)
		=> TypeDescriptor.GetAttributes(control)[typeof(ToolboxItemAttribute)] is ToolboxItemAttribute { ToolboxItemTypeName: { } item }
			&& item.StartsWith("System.Windows.Forms.Design.AutoSizeToolboxItem", StringComparison.Ordinal);

	static bool? CanResize(IDesignerHost host, IComponent component)
		=> component == host.RootComponent || host.GetDesigner(component) is not ControlDesigner designer ? null
			: (designer.SelectionRules & SelectionRules.AllSizeable) != 0;

	ComponentValues ValuesOf(IComponent component)
	{
		var values = new Dictionary<string, (object?, bool)>(StringComparer.Ordinal);
		foreach (PropertyDescriptor property in TypeDescriptor.GetProperties(component)) {
			if (property.IsReadOnly || property.SerializationVisibility != DesignerSerializationVisibility.Visible || writtenAnyway.Contains(property.Name)
				|| !IsInSource(component, property)) continue;
			try {
				values[property.Name] = (property.GetValue(component), property.ShouldSerializeValue(component));
			} catch (Exception exception) {
				Trace($"{component.GetType().FullName}.{property.Name} has no value: {exception.GetBaseException().Message}");
			}
		}
		return new(values, component is TableLayoutPanel table ? (table.ColumnStyles.Count, table.RowStyles.Count) : default);
	}

	void WriteInitialized(NewComponents components)
	{
		WriteAdded(components);
		// After its parts: a value of it can be one of them.
		if (components.Main is { } main) WriteChanged(main.Component, main.Before);
		// Without a window handle, as here, the control still says -1.
		if (components.Main is { Component: TabControl { TabCount: > 0 } tabs }) RewriteProperty(tabs.Site!.Name!, nameof(TabControl.SelectedIndex), 0, false);
	}

	/// <summary>Writes the components that a designer has made.</summary>
	void WriteAdded(NewComponents components)
	{
		foreach (var (component, before) in components.Added) {
			if (component.Site?.Name is not { Length: > 0 } name) continue;
			if (component is Control control && DesignedComponents.NameOf(control.Parent) is { Length: > 0 } parentId) {
				RewriteAddedControl(parentId, control.GetType(), name, control.Left, control.Top, control.Width, control.Height);
				WriteChanged(component, before);
			}
		}
	}

	void WriteChanged(IComponent component, ComponentValues before)
	{
		var name = component.Site!.Name!;
		var isRoot = component == GetHost().RootComponent;
		foreach (var (property, (value, isWritten)) in ValuesOf(component).Properties) {
			if (!isWritten && before.Properties.TryGetValue(property, out var set) && set.IsWritten && !StructuralComparisons.StructuralEqualityComparer.Equals(set.Value, value)) {
				snapshotLoader?.ClearResourceOrigin(component, property);
				RewriteResetProperty(name, property, isRoot);
				continue;
			}
			if (!isWritten || before.Properties.TryGetValue(property, out var old) && old.IsWritten && StructuralComparisons.StructuralEqualityComparer.Equals(old.Value, value))
				continue;
			// A part that has no field has no name in the code.
			if (value is IComponent part && !IsWritten(part)) continue;
			try {
				RewriteProperty(name, property, value, isRoot);
				snapshotLoader?.ClearResourceOrigin(component, property);
			} catch (NotSupportedException exception) {
				Trace($"{name}.{property} is not written: {exception.Message}");
			}
		}
		if (component is not TableLayoutPanel table) return;
		// A designer adds them at the end.
		foreach (var style in table.ColumnStyles.Cast<ColumnStyle>().Skip(before.TableStyles.Columns)) WriteLine(name, StyleStatement(name, false, style.SizeType, style.Width));
		foreach (var style in table.RowStyles.Cast<RowStyle>().Skip(before.TableStyles.Rows)) WriteLine(name, StyleStatement(name, true, style.SizeType, style.Height));
	}

	/// <summary>Whether InitializeComponent creates the component.</summary>
	bool IsWritten(IComponent component)
	{
		if (component == GetHost().RootComponent) return true;
		if (DesignedComponents.NameOf(component) is not { Length: > 0 } name) return false;
		var text = CurrentDesignerFile().Text;
		SyntaxNode? method = IsVisualBasic ? InitializeComponentOfVisualBasic(Vb.VisualBasicSyntaxTree.ParseText(text).GetRoot())
			: InitializeComponentOf(CSharpSyntaxTree.ParseText(text).GetRoot());
		return method != null && StatementsOf(method).SelectMany(CreatedBy).Contains(name.Split('.')[0], NameComparer);
	}

	/// <summary>Adds a statement to the lines of a component.</summary>
	void WriteLine(string elementId, SyntaxNode statement)
	{
		var file = CurrentDesignerFile();
		if (IsVisualBasic) {
			var root = Vb.VisualBasicSyntaxTree.ParseText(file.Text).GetRoot();
			var method = InitializeComponentOfVisualBasic(root)!;
			file.Text = root.ReplaceNode(method, WithStatement(method, elementId, statement)).ToDesignerSourceText();
		} else {
			var root = CSharpSyntaxTree.ParseText(file.Text).GetRoot();
			var method = InitializeComponentOf(root)!;
			file.Text = root.ReplaceNode(method, WithStatement(method, elementId, statement)).ToDesignerSourceText();
		}
	}
}
