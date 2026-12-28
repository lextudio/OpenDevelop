using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Vb = Microsoft.CodeAnalysis.VisualBasic;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>
/// SuspendLayout, ResumeLayout and PerformLayout of the containers, as Visual Studio writes them: a control that has controls of the form in it
/// is not laid out again for every line of InitializeComponent, and what is anchored in it keeps its place.
///
/// This runs once after each edit and compares the code with that before it, so that no edit needs anything of its own. Only a container whose
/// controls the edit has changed is touched: code that somebody has written otherwise stays as it is.
/// </summary>
sealed partial class DesignerHostService
{
	void UpdateLayoutCalls()
	{
		if (beforeEdit is not { } before || !ReferenceEquals(before.Document, current) || designSurface?.IsLoaded != true) return;
		var file = CurrentDesignerFile();
		if (file.Text == before.Source) return;
		var root = ParseDesignerSource(file.Text);
		if (InitializeComponent(root) is not { } method) return;
		var statements = StatementsOf(method);
		var old = StatementsOf(InitializeComponent(ParseDesignerSource(before.Source)));
		var (contents, oldContents) = (ContentsOf(statements), ContentsOf(old));
		var changed = false;

		foreach (var name in oldContents.Keys.Where(name => name.Length > 0 && !contents.ContainsKey(name)))
			if (ControlOf(name) is not { } control || !HasOwnParts(control))
				changed |= RemoveLayoutCalls(statements, name);

		// The form first, because the calls of the others stand beside its own; a control before its parts, such as the panels of a SplitContainer.
		var created = statements.SelectMany(CreatedBy).Except(old.SelectMany(CreatedBy), NameComparer)
			.Where(name => ControlOf(name) is { } control && HasOwnParts(control));
		var filled = contents.Keys.Where(name => !oldContents.ContainsKey(name)).ToList();
		foreach (var name in filled.Where(name => name.Contains('.')).Select(name => name.Split('.')[0]).Concat(created).Concat(filled)
				.Distinct(NameComparer).OrderBy(name => name.Length == 0 ? 0 : name.Contains('.') ? 2 : 1).ToList())
			if (ControlOf(name) != null)
				changed |= AddLayoutCalls(statements, name);

		var autoSized = AutoSizeLines(statements).Except(AutoSizeLines(old), StringComparer.Ordinal).Select(line => line.Split(' ')[0]).ToHashSet(NameComparer);
		foreach (var (name, content) in contents)
			if ((!oldContents.TryGetValue(name, out var oldContent) || content != oldContent || ControlOf(name)?.Controls.Cast<Control>()
					.Any(child => DesignedComponents.NameOf(child) is { } childName && autoSized.Contains(childName)) == true)
				&& ControlOf(name) is { } control && (control is ToolStrip || control.Controls.Cast<Control>().Any(child => child.AutoSize)))
				changed |= AddPerformLayout(statements, name);

		if (changed) file.Text = root.ReplaceNode(method, WithStatements(method, statements)).ToDesignerSourceText();
	}

	/// <summary>The control of that name in the code; empty for the form.</summary>
	Control? ControlOf(string name)
	{
		var host = GetHost();
		var component = name.Length == 0 ? host.RootComponent : DesignedComponents.Find(host, name)
			?? (IsVisualBasic ? DesignedComponents.All(host).FirstOrDefault(item => NameComparer.Equals(DesignedComponents.NameOf(item), name)) : null);
		return component is Control control && (name.Length == 0 || !InheritedForm.IsInherited(control)) ? control : null;
	}

	/// <summary>Whether the control has parts that take controls, such as the panels of a SplitContainer. They belong to the form from the start.</summary>
	static bool HasOwnParts(Control control) => control.Controls.Cast<Control>().Any(DesignedComponents.IsNested);

	/// <summary>The containers to which the code adds something, each with the lines that do so.</summary>
	Dictionary<string, string> ContentsOf(IEnumerable<SyntaxNode> statements)
	{
		var result = new Dictionary<string, string>(NameComparer);
		foreach (var statement in statements) {
			var parts = NormalizeTarget(TargetOf(statement)).Split('.');
			if (parts.Length < 2 || !(NameComparer.Equals(parts[^1], "Add") || NameComparer.Equals(parts[^1], "AddRange"))) continue;
			var name = String.Join('.', parts[..^2]);
			if (NameComparer.Equals(parts[^2], "Controls") || NameComparer.Equals(parts[^2], "TabPages")
				// The items of other controls, such as a ComboBox, are no components.
				|| NameComparer.Equals(parts[^2], "Items") && name.Length > 0 && ControlOf(name) is ToolStrip)
				result[name] = result.GetValueOrDefault(name) + statement.WithoutTrivia();
		}
		return result;
	}

	static IEnumerable<string> AutoSizeLines(IEnumerable<SyntaxNode> statements) => statements.Select(statement => (Target: NormalizeTarget(TargetOf(statement)), statement))
		.Where(item => item.Target.EndsWith(".AutoSize", StringComparison.OrdinalIgnoreCase)).Select(item => item.Target[..^".AutoSize".Length] + " " + item.statement.WithoutTrivia());

	bool IsCall(SyntaxNode statement, string name, params string[] methods)
	{
		var target = NormalizeTarget(TargetOf(statement));
		return methods.Any(method => NameComparer.Equals(target, name.Length == 0 ? method : name + "." + method));
	}

	bool RemoveLayoutCalls(List<SyntaxNode> statements, string name)
	{
		var changed = false;
		for (var index = statements.Count - 1; index >= 0; index--) {
			if (!IsCall(statements[index], name, "SuspendLayout", "ResumeLayout", "PerformLayout")) continue;
			// A comment above it is about what follows too.
			if (HasComment(statements[index]) && index + 1 < statements.Count && !HasComment(statements[index + 1]))
				statements[index + 1] = statements[index + 1].WithLeadingTrivia(statements[index].GetLeadingTrivia());
			statements.RemoveAt(index);
			changed = true;
		}
		return changed;
	}

	bool AddLayoutCalls(List<SyntaxNode> statements, string name)
	{
		if (statements.Any(statement => IsCall(statement, name, "SuspendLayout", "ResumeLayout"))) return false;
		var owner = name.Split('.')[0];
		// The panels of a SplitContainer are suspended before it, and resumed before it sets its splitter.
		var suspend = name == owner ? -1 : statements.FindIndex(statement => IsCall(statement, owner, "SuspendLayout"));
		if (suspend < 0) suspend = statements.FindIndex(statement => IsCall(statement, "", "SuspendLayout"));
		if (suspend < 0) suspend = PlaceOfCreation(statements, statements.Count);
		suspend = Math.Max(suspend, name.Length == 0 ? 0 : statements.FindLastIndex(statement => CreatedBy(statement).Contains(owner, NameComparer)) + 1);
		statements.Insert(suspend, CallOf(name, "SuspendLayout", ""));

		var resume = name == owner ? -1 : statements.FindIndex(statement => IsCall(statement, owner, "ResumeLayout") || IsEndInitOf(statement, owner));
		if (resume < 0) resume = statements.FindIndex(statement => IsCall(statement, "", "ResumeLayout"));
		if (resume < 0) resume = statements.Count;
		var last = statements.FindLastIndex(statement => !IsEnd(statement) && (name.Length == 0
			|| NormalizeTarget(TargetOf(statement)).StartsWith(name + ".", NameComparison)));
		statements.Insert(Math.Max(resume, last + 1), CallOf(name, "ResumeLayout", IsVisualBasic ? "False" : "false"));
		return true;
	}

	/// <summary>After ResumeLayout(false), for controls that take their size from their text.</summary>
	bool AddPerformLayout(List<SyntaxNode> statements, string name)
	{
		var resume = statements.FindLastIndex(statement => IsCall(statement, name, "ResumeLayout"));
		if (resume < 0 || statements.Any(statement => IsCall(statement, name, "PerformLayout"))) return false;
		statements.Insert(resume + 1, CallOf(name, "PerformLayout", ""));
		return true;
	}

	/// <summary>"((ISupportInitialize)(this.splitContainer1)).EndInit()".</summary>
	bool IsEndInitOf(SyntaxNode statement, string name) => TargetOf(statement).EndsWith(".EndInit", NameComparison)
		&& statement.DescendantTokens().Any(token => NameComparer.Equals(token.ValueText, name));

	SyntaxNode CallOf(string name, string method, string argument)
	{
		var call = (name.Length == 0 ? "." : "." + name + ".") + method + "(" + argument + ")";
		return IsVisualBasic ? Vb.SyntaxFactory.ParseExecutableStatement("Me" + call) : SyntaxFactory.ParseStatement("this" + call + ";\n");
	}
}
