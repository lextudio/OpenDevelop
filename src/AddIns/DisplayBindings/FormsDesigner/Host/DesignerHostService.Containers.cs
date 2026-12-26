using System.ComponentModel;
using System.ComponentModel.Design;
using System.Drawing;
using System.Windows.Forms;
using System.Windows.Forms.Design;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using StreamJsonRpc;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>
/// The components of the surface and their names. The panels of a SplitContainer or of a ToolStripContainer are no components of the
/// form: their container's designer sites them in a nested container, so they have no field and the code names them through their
/// owner. That path ("splitContainer1.Panel1") is their name for the IDE, too.
/// </summary>
static class DesignedComponents
{
	public static string? NameOf(IComponent? component)
		=> component?.Site is INestedSite nested ? nested.FullName : component?.Site?.Name;

	public static bool IsNested(IComponent component) => component.Site is INestedSite;

	/// <summary>Whether the component is one of the surface's, and not something that a control or its designer has made for itself.</summary>
	public static bool Has(IContainer container, IComponent component)
		=> IsNested(component) || container.Components.Cast<IComponent>().Contains(component);

	/// <summary>All components, a nested one after its owner.</summary>
	public static IEnumerable<IComponent> All(IDesignerHost host)
	{
		foreach (var component in host.Container.Components.Cast<IComponent>()) {
			yield return component;
			if (component is Control control)
				foreach (var nested in NestedIn(control))
					yield return nested;
		}
	}

	static IEnumerable<Control> NestedIn(Control control)
	{
		foreach (Control child in control.Controls) {
			if (child.Site is { } site and not INestedSite) continue; // a component of the form, with its own turn
			if (IsNested(child)) yield return child;
			foreach (var nested in NestedIn(child))
				yield return nested;
		}
	}

	public static IComponent? Find(IDesignerHost host, string? name)
		=> String.IsNullOrEmpty(name) ? null
			: host.Container.Components[name] ?? (name.Contains('.') ? All(host).FirstOrDefault(component => NameOf(component) == name) : null);
}

sealed partial class DesignerHostService
{
	/// <summary>Moves controls, which are dragged by a distance, into another container.</summary>
	[JsonRpcMethod("design/move-to-container")]
	public DesignerSessionState MoveToContainer(string sessionId, string documentId, long baseVersion, string[] elementIds, string parentId, int deltaX, int deltaY,
		int? mouseX = null, int? mouseY = null)
	{
		EnsureCurrentVersion(sessionId, documentId, baseVersion, "move into another container in");
		RefuseInherited(elementIds);
		RefuseInherited(parentId);
		var host = GetHost();
		var parent = DesignedComponents.Find(host, parentId) as Control
			?? throw new ArgumentException("Parent control not found: " + parentId, nameof(parentId));
		var controls = elementIds.Distinct(StringComparer.Ordinal)
			.Select(name => host.Container.Components[name] as Control ?? throw new ArgumentException("Control not found: " + name, nameof(elementIds)))
			.ToArray();
		// What lies in another moved control goes with that one.
		controls = controls.Where(control => !controls.Any(other => HasAncestor(control, other))).ToArray();
		var table = parent as TableLayoutPanel;
		foreach (var control in controls) {
			if (control == host.RootComponent || control == parent || HasAncestor(parent, control)
				|| host.GetDesigner(parent) is not ParentControlDesigner designer || !designer.CanParent(control)
				|| host.GetDesigner(control) is ControlDesigner own && !own.CanBeParentedTo(designer))
				throw new InvalidOperationException($"{control.Site?.Name} cannot be put into {parentId}.");
			RefuseLocalized(control, "Location", "Size", "Bounds", "ClientSize");
		}
		var moved = new List<(Control Control, string From, TableLayoutPanelCellPosition? Cell)>();
		var origin = SurfaceLocation(parent);
		var sizes = controls.ToDictionary(control => control, control => control.Size);
		using (var transaction = host.CreateTransaction("Move into " + parentId)) {
			foreach (var control in controls) {
				var place = SurfaceLocation(control);
				var (x, y) = (Math.Max(0, place.X + deltaX - origin.X), Math.Max(0, place.Y + deltaY - origin.Y));
				if (control.Parent != parent) {
					var cell = table == null ? null : FreeCell(table, mouseX - origin.X ?? x, mouseY - origin.Y ?? y);
					if (table is { GrowStyle: TableLayoutPanelGrowStyle.FixedSize } && cell == null)
						throw new InvalidOperationException($"{parentId} has no free cell and its GrowStyle is FixedSize.");
					moved.Add((control, DesignedComponents.NameOf(control.Parent) ?? "", cell));
					control.Parent?.Controls.Remove(control);
					control.Location = new Point(x, y);
					if (cell is { } free) table!.Controls.Add(control, free.Column, free.Row);
					else parent.Controls.Add(control);
				} else
					control.Location = new Point(x, y);
			}
			transaction.Commit();
		}
		foreach (var control in controls)
			ClearResourceOriginsForBounds(control);
		foreach (var (control, from, cell) in moved)
			RewriteParent(from, parentId, control.Site!.Name!, cell);
		foreach (var control in controls) {
			RewriteProperty(control.Site!.Name!, "Location", control.Location);
			// A docked control takes the room of its new container.
			if (control.Size != sizes[control]) RewriteProperty(control.Site!.Name!, "Size", control.Size);
		}
		return CurrentState(baseVersion);
	}

	/// <summary>Takes a control out of the calls of its old container, such as Controls.Add or SetColumnSpan, and adds it to the new one.</summary>
	void RewriteParent(string oldParentId, string parentId, string elementId, TableLayoutPanelCellPosition? cell)
	{
		var file = CurrentDesignerFile();
		var rootName = GetHost().RootComponent.Site!.Name;
		string[] receivers = oldParentId == rootName ? ["Controls"] : [oldParentId + ".Controls", oldParentId];
		if (IsVisualBasic) {
			var vbRoot = (VbSyntax.CompilationUnitSyntax)Vb.VisualBasicSyntaxTree.ParseText(file.Text).GetRoot();
			var vbMethod = vbRoot.DescendantNodes().OfType<VbSyntax.MethodBlockSyntax>()
				.First(item => item.BlockStatement is VbSyntax.MethodStatementSyntax { Identifier.ValueText: "InitializeComponent" });
			var vbStatements = new List<VbSyntax.StatementSyntax>();
			foreach (var statement in vbMethod.Statements) {
				if (statement is VbSyntax.ExpressionStatementSyntax { Expression: VbSyntax.InvocationExpressionSyntax {
						Expression: VbSyntax.MemberAccessExpressionSyntax { Expression: { } receiver }, ArgumentList.Arguments: [VbSyntax.SimpleArgumentSyntax first, ..] } }
					&& receivers.Contains(NormalizeTarget(receiver.ToString()))) {
					if (VbSimpleTargetName(first.Expression) == elementId) continue;
					if (first.Expression is VbSyntax.ArrayCreationExpressionSyntax { Initializer: { } list }
						&& list.Initializers.FirstOrDefault(item => VbSimpleTargetName(item) == elementId) is { } entry) {
						if (list.Initializers.Count > 1)
							vbStatements.Add(statement.ReplaceNode(list, list.WithInitializers(list.Initializers.Remove(entry))));
						continue;
					}
				}
				vbStatements.Add(statement);
			}
			vbStatements.Add(Vb.SyntaxFactory.ParseExecutableStatement(
				$"{(parentId == rootName ? "Me" : "Me." + parentId)}.Controls.Add(Me.{elementId}{CellArguments(cell)})"));
			file.Text = vbRoot.ReplaceNode(vbMethod, vbMethod.WithStatements(Vb.SyntaxFactory.List(vbStatements))).ToDesignerSourceText();
			return;
		}
		var root = CSharpSyntaxTree.ParseText(file.Text).GetCompilationUnitRoot();
		var method = root.DescendantNodes().OfType<MethodDeclarationSyntax>().First(item => item.Identifier.ValueText == "InitializeComponent");
		var statements = new List<StatementSyntax>();
		foreach (var statement in method.Body!.Statements) {
			if (statement is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax {
					Expression: MemberAccessExpressionSyntax { Expression: { } receiver }, ArgumentList.Arguments: [var first, ..] } }
				&& receivers.Contains(NormalizeTarget(receiver.ToString()))) {
				if (SimpleTargetName(first.Expression) == elementId) continue;
				if (first.Expression is ArrayCreationExpressionSyntax { Initializer: { } list }
					&& list.Expressions.FirstOrDefault(item => SimpleTargetName(item) == elementId) is { } entry) {
					if (list.Expressions.Count > 1)
						statements.Add(statement.ReplaceNode(list, list.WithExpressions(list.Expressions.Remove(entry))));
					continue;
				}
			}
			statements.Add(statement);
		}
		statements.Add(SyntaxFactory.ParseStatement($"{(parentId == rootName ? "this" : "this." + parentId)}.Controls.Add(this.{elementId}{CellArguments(cell)});\n"));
		file.Text = root.ReplaceNode(method, method.WithBody(method.Body.WithStatements(SyntaxFactory.List(statements)))).ToDesignerSourceText();
	}
}
