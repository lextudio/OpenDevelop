using System.Globalization;
using System.Windows.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>The order of the controls in a container, from front to back. Visual Studio writes it as the order of the Controls.Add lines, and
/// Controls.SetChildIndex only in a derived form, whose inherited controls have no such line.</summary>
sealed partial class DesignerHostService
{
	/// <summary>A line of InitializeComponent that says something about the order in one container.</summary>
	/// <param name="Position">For SetChildIndex.</param>
	/// <param name="IsPlain">Controls.Add with the control alone.</param>
	sealed record OrderLine(int Index, string[] Names, int? Position, bool IsPlain);

	/// <summary>Writes the place of a control, which has already been moved on the surface.</summary>
	void RewriteZOrder(string parentId, string elementId)
	{
		var file = CurrentDesignerFile();
		var root = ParseDesignerSource(file.Text);
		if (InitializeComponent(root) is not { } method) return;
		var statements = StatementsOf(method);
		var live = LiveOrder(elementId, out var parent);
		var lines = OrderLines(statements, parentId);
		if (lines != null && HasOrder(lines, live)) return;

		var moved = lines != null && lines.All(line => line.IsPlain || line.Position != null) ? MoveLine(statements.ToList(), parentId, elementId, live) : null;
		if (moved == null) {
			moved = statements.Where(statement => !IsIndexOf(statement, elementId)).ToList();
			method = WithStatementsAtEnd(WithStatements(method, moved), IndexStatement(parentId, elementId, parent.Controls.GetChildIndex(DesignedControl(elementId))));
		} else
			method = WithStatements(method, moved);
		file.Text = root.ReplaceNode(InitializeComponent(root)!, method).ToDesignerSourceText();
	}

	/// <summary>The statements with the Controls.Add line of the control at its new place, or null when that alone does not give the order.</summary>
	List<SyntaxNode>? MoveLine(List<SyntaxNode> statements, string parentId, string elementId, string[] live)
	{
		statements.RemoveAll(statement => IsIndexOf(statement, elementId));
		var own = OrderLines(statements, parentId)?.Where(line => line.Position == null && line.Names.Contains(elementId, NameComparer)).ToArray();
		if (own is not [var line]) return null;
		var add = TakeLine(statements, line.Index, parentId);
		if (OrderLines(statements, parentId) is not { } others || others.All(other => other.Position != null)) return null;
		var place = PlaceOfLine(others, live, elementId);

		// In a file of an older version the control may be created only after the others have been added.
		var created = statements.FindIndex(item => CreatedBy(item).Contains(elementId, NameComparer));
		if (created >= place) {
			if (!CreatesFromNothing(statements[created]) || HasComment(statements[created])) return null;
			var creation = statements[created];
			statements.RemoveAt(created);
			statements.Insert(PlaceOfCreation(statements, place), creation);
			place++;
		}
		InsertLine(statements, place, add, parentId);
		return OrderLines(statements, parentId) is { } result && HasOrder(result, live) ? statements : null;
	}

	/// <summary>The index of the line that the control's Controls.Add comes before.</summary>
	int PlaceOfLine(List<OrderLine> lines, string[] live, string elementId)
	{
		var adds = lines.Where(line => line.Position == null).ToArray();
		var behind = live.SkipWhile(name => !NameComparer.Equals(name, elementId)).Skip(1)
			.Select(name => adds.FirstOrDefault(line => line.Names.Contains(name, NameComparer))).FirstOrDefault(line => line != null);
		return behind?.Index ?? adds[^1].Index + 1;
	}

	/// <summary>What the statements say about the order in the container, or null when it is said in a way that is not understood, such as a loop.</summary>
	List<OrderLine>? OrderLines(List<SyntaxNode> statements, string parentId)
	{
		var collection = IsForm(parentId) ? "Controls" : parentId + ".Controls";
		var lines = new List<OrderLine>();
		for (var index = 0; index < statements.Count; index++) {
			var statement = statements[index];
			if (!statement.DescendantNodes().Any(node => IsCollection(node, collection))) continue;
			var target = NormalizeTarget(TargetOf(statement));
			if (!target.StartsWith(collection + ".", NameComparison) || InvocationOf(statement) is not { } call) return null;
			var arguments = call switch {
				InvocationExpressionSyntax csharp => csharp.ArgumentList.Arguments.Select(argument => argument.Expression.ToString()).ToArray(),
				VbSyntax.InvocationExpressionSyntax basic => basic.ArgumentList?.Arguments.Select(argument => argument.GetExpression()?.ToString() ?? "").ToArray() ?? [],
				_ => []
			};
			var name = target[(collection.Length + 1)..];
			OrderLine? line = null;
			if (name.Equals("Add", NameComparison) && arguments.Length is 1 or 3)
				line = new(index, [NormalizeTarget(arguments[0])], null, arguments.Length == 1);
			else if (name.Equals("AddRange", NameComparison))
				line = new(index, ComponentNames.AddRangeElements(call).Select(element => NormalizeTarget(element.ToString())).ToArray(), null, false);
			else if (name.Equals("SetChildIndex", NameComparison) && arguments.Length == 2 && Int32.TryParse(arguments[1], NumberStyles.None, CultureInfo.InvariantCulture, out var position))
				line = new(index, [NormalizeTarget(arguments[0])], position, false);
			if (line == null || line.Names.Any(item => !IsValidIdentifier(item))) return null;
			lines.Add(line);
		}
		return lines;
	}

	static bool IsCollection(SyntaxNode node, string collection) => node switch {
		MemberAccessExpressionSyntax or VbSyntax.MemberAccessExpressionSyntax => true,
		IdentifierNameSyntax or VbSyntax.IdentifierNameSyntax => ComponentNames.StandsAlone(node),
		_ => false
	} && NormalizeTarget(node.ToString()).Equals(collection, node.Language == LanguageNames.VisualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

	static SyntaxNode? InvocationOf(SyntaxNode statement) => statement switch {
		ExpressionStatementSyntax { Expression: InvocationExpressionSyntax call } => call,
		VbSyntax.ExpressionStatementSyntax { Expression: VbSyntax.InvocationExpressionSyntax call } => call,
		_ => null
	};

	/// <summary>Whether the lines give the order that is on the surface. A control that they do not name is there before them when it is
	/// inherited; any other does not count.</summary>
	bool HasOrder(List<OrderLine> lines, string[] live)
	{
		var added = lines.Where(line => line.Position == null).SelectMany(line => line.Names).ToHashSet(NameComparer);
		var expected = live.Where(name => added.Contains(name) || IsInheritedName(name)).ToArray();
		var order = expected.Where(name => !added.Contains(name)).ToList();
		foreach (var line in lines)
			foreach (var name in line.Names) {
				var isThere = order.RemoveAll(item => NameComparer.Equals(item, name)) > 0;
				if (line.Position is { } position && !isThere) return false;
				order.Insert(line.Position is { } place ? Math.Min(place, order.Count) : order.Count, name);
			}
		return order.SequenceEqual(expected, NameComparer);
	}

	bool IsInheritedName(string name) => DesignedComponents.Find(GetHost(), name) is { } component && InheritedForm.IsInherited(component);

	Control DesignedControl(string elementId) => DesignedComponents.Find(GetHost(), elementId) as Control
		?? throw new ArgumentException("Control not found: " + elementId, nameof(elementId));

	/// <summary>The names of the controls beside this one, itself included, from front to back.</summary>
	string[] LiveOrder(string elementId, out Control parent)
	{
		parent = DesignedControl(elementId).Parent ?? throw new InvalidOperationException(elementId + " has no parent.");
		return parent.Controls.Cast<Control>().Select(DesignedComponents.NameOf).OfType<string>().Where(name => name.Length > 0).ToArray();
	}

	bool IsForm(string parentId) => parentId.Length == 0 || parentId == FormClassName;

	SyntaxNode IndexStatement(string parentId, string elementId, int index)
	{
		var owner = IsForm(parentId) ? "" : "." + parentId;
		return IsVisualBasic ? Vb.SyntaxFactory.ParseExecutableStatement($"Me{owner}.Controls.SetChildIndex(Me.{elementId}, {index})")
			: SyntaxFactory.ParseStatement($"this{owner}.Controls.SetChildIndex(this.{elementId}, {index});\n");
	}

	bool IsIndexOf(SyntaxNode statement, string elementId)
	{
		if (!TargetOf(statement).EndsWith(".SetChildIndex", NameComparison)) return false;
		var first = InvocationOf(statement) switch {
			InvocationExpressionSyntax { ArgumentList.Arguments: [var argument, ..] } => argument.Expression.ToString(),
			VbSyntax.InvocationExpressionSyntax { ArgumentList.Arguments: [var argument, ..] } => argument.GetExpression()?.ToString(),
			_ => null
		};
		return NameComparer.Equals(NormalizeTarget(first ?? ""), elementId);
	}

	/// <summary>With the other lines that create something, before the given line.</summary>
	int PlaceOfCreation(List<SyntaxNode> statements, int end) => statements.Take(end).ToList().FindLastIndex(item => CreatedBy(item).Any()) + 1;

	/// <summary>"new Button()", which can stand anywhere.</summary>
	static bool CreatesFromNothing(SyntaxNode statement) => statement switch {
		ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Right: ObjectCreationExpressionSyntax { Initializer: null } made } } => made.ArgumentList?.Arguments.Count is null or 0,
		VbSyntax.AssignmentStatementSyntax { Right: VbSyntax.ObjectCreationExpressionSyntax { Initializer: null } made } => made.ArgumentList?.Arguments.Count is null or 0,
		_ => false
	};

	/// <summary>Whether the line begins the lines of the container, so that a comment above it is about them all.</summary>
	bool BeginsLinesOf(List<SyntaxNode> statements, int index, string parentId)
		=> index < statements.Count && HasComment(statements[index]) && (index == 0 || !IsLineOf(statements[index - 1], parentId));

	bool IsLineOf(SyntaxNode statement, string parentId) => IsForm(parentId) ? IsOfForm(statement)
		: !IsEnd(statement) && NormalizeTarget(TargetOf(statement)).StartsWith(parentId.Split('.')[0] + ".", NameComparison);

	/// <summary>Takes a line out; the comment above the container's lines stays.</summary>
	SyntaxNode TakeLine(List<SyntaxNode> statements, int index, string parentId)
	{
		var line = statements[index];
		var isFirst = BeginsLinesOf(statements, index, parentId);
		statements.RemoveAt(index);
		if (!isFirst || index >= statements.Count || !IsLineOf(statements[index], parentId) || HasComment(statements[index])) return line;
		statements[index] = statements[index].WithLeadingTrivia(line.GetLeadingTrivia());
		return line.WithoutLeadingTrivia();
	}

	/// <summary>Puts a line in, below the comment above the container's lines.</summary>
	void InsertLine(List<SyntaxNode> statements, int index, SyntaxNode line, string parentId)
	{
		if (BeginsLinesOf(statements, index, parentId) && !HasComment(line)) {
			line = line.WithLeadingTrivia(statements[index].GetLeadingTrivia());
			statements[index] = statements[index].WithoutLeadingTrivia();
		}
		statements.Insert(index, line);
	}
}
