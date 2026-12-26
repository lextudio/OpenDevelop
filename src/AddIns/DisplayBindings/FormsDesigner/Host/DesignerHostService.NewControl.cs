using System.ComponentModel;
using System.Windows.Forms;
using Microsoft.CodeAnalysis;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>Where a control from the Toolbox comes, on the surface and in InitializeComponent.</summary>
sealed partial class DesignerHostService
{
	/// <summary>Where a new control comes in its container, as Microsoft's designers do it: in front (ParentControlDesigner), but at the end of
	/// a panel that arranges its controls by their order (FlowPanelDesigner) and of the pages. A menu bar comes last, since the control at the
	/// back is docked first, or next to the last tool bar (ToolStripDesigner).</summary>
	static int PlaceOfNew(Control parent, Control control)
	{
		var last = parent.Controls.Count - 1;
		if (parent is FlowLayoutPanel or TableLayoutPanel or TabControl or ToolStripPanel) return last;
		if (control is not MenuStrip) return 0;
		var bar = parent.Controls.OfType<ToolStrip>().LastOrDefault(other => other != control);
		return bar == null ? last : Math.Min(parent.Controls.GetChildIndex(bar) + 1, last);
	}

	/// <summary>Whether a new control docks to fill its container, as ControlDesigner.InitializeNewComponent does it: a type that says so, such
	/// as SplitContainer, when everything else in the container is docked.</summary>
	static bool FillsItsContainer(Control parent, Control control)
		=> TypeDescriptor.GetAttributes(control)[typeof(DockingAttribute)] is DockingAttribute { DockingBehavior: DockingBehavior.AutoDock }
			&& parent.Controls.Cast<Control>().All(other => other == control || other.Dock != DockStyle.None)
			&& TypeDescriptor.GetProperties(control)["Dock"] is { IsBrowsable: true };

	/// <summary>The place in the tab order that the container gave to a new control; null for a control whose code does not have one.</summary>
	int? WrittenTabIndex(string elementId)
	{
		var control = DesignedControl(elementId);
		return TypeDescriptor.GetProperties(control)["TabIndex"] is { SerializationVisibility: DesignerSerializationVisibility.Visible } property
			&& property.ShouldSerializeValue(control) ? control.TabIndex : null;
	}

	/// <summary>InitializeComponent with the lines of a new control, each where Visual Studio writes it.</summary>
	T WithNewControl<T>(T method, string parentId, string elementId, SyntaxNode creation, IEnumerable<SyntaxNode> values, SyntaxNode add) where T : SyntaxNode
	{
		var statements = StatementsOf(method);
		if (statements.All(IsEnd)) return WithStatementsAtEnd(method, [creation, .. values, add]);
		var lines = OrderLines(statements, parentId);
		// Before the first control of the container is added, and with the other lines that create something.
		var firstAdd = lines?.Find(line => line.Position == null)?.Index ?? statements.Count;
		statements.Insert(PlaceOfCreation(statements, firstAdd), creation);
		method = WithStatements(method, statements);
		foreach (var value in values)
			method = WithStatement(method, elementId, value);

		var live = LiveOrder(elementId, out var parent);
		statements = StatementsOf(method);
		lines = OrderLines(statements, parentId);
		if (lines?.Any(line => line.Position == null) != true)
			method = IsForm(parentId) || lines == null ? WithStatementsAtEnd(method, add) : WithStatement(method, parentId, add);
		else {
			InsertLine(statements, PlaceOfLine(lines, live, elementId), add, parentId);
			method = WithStatements(method, statements);
		}
		lines = OrderLines(StatementsOf(method), parentId);
		var place = parent.Controls.GetChildIndex(DesignedControl(elementId));
		var isRight = lines == null ? place == parent.Controls.Count - 1 : HasOrder(lines, live);
		return isRight ? method : WithStatementsAtEnd(method, IndexStatement(parentId, elementId, place));
	}
}
