using System.Collections;
using System.ComponentModel;
using System.ComponentModel.Design;
using System.Windows.Forms;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>Data binding in the Properties pad: the source of a list, a grid or a BindingSource, the members it offers, and one row
/// for each property that is usually bound, below (DataBindings). The bindings are read from the source and written to it, so what a
/// binding says beyond its source and member (a format, an update mode) stays as it is.</summary>
sealed partial class DesignerHostService
{
	/// <summary>Begins the name of a binding row, as in DataBindings_Text. Not a dot: the pad's grid takes the name as a binding path.</summary>
	const string BindingPrefix = "DataBindings_";
	const string AddBinding = "DataBindings.Add";
	const string BindingSeparator = " - ";
	const string CommandProperty = "Command";

	/// <summary>What Visual Studio lists directly below (DataBindings), and Enabled, which view models often drive.</summary>
	static readonly string[] BindablePropertyNames = { "Text", "Tag", "Checked", "Value", "SelectedValue", "SelectedItem", "Image", "Enabled", CommandProperty };

	/// <summary>One <c>textBox1.DataBindings.Add(...)</c>, with a new Binding or with its arguments directly.</summary>
	sealed record BindingCall(SyntaxNode Statement, string Property, SyntaxNode SourceNode, string Source, SyntaxNode MemberNode, string Member)
	{
		public string Text => Source + BindingSeparator + Member;
	}

	(string Text, SyntaxNode Root)? parsedDesignerFile;

	/// <summary>The designer file's syntax, parsed once for all components of a state.</summary>
	SyntaxNode ParseDesignerFile()
	{
		var text = CurrentDesignerFile().Text;
		if (parsedDesignerFile is not { } parsed || !ReferenceEquals(parsed.Text, text))
			parsedDesignerFile = parsed = (text, IsVisualBasic ? Vb.VisualBasicSyntaxTree.ParseText(text).GetRoot() : CSharpSyntaxTree.ParseText(text).GetRoot());
		return parsed.Root;
	}

	static (string Target, SyntaxNode[] Arguments)? CallOf(SyntaxNode node) => node switch {
		InvocationExpressionSyntax call => (call.Expression.ToString(), call.ArgumentList.Arguments.Select(argument => (SyntaxNode)argument.Expression).ToArray()),
		ObjectCreationExpressionSyntax creation => (creation.Type.ToString(), creation.ArgumentList?.Arguments.Select(argument => (SyntaxNode)argument.Expression).ToArray() ?? []),
		VbSyntax.InvocationExpressionSyntax { Expression: { } target } call => (target.ToString(), VbArguments(call.ArgumentList)),
		VbSyntax.ObjectCreationExpressionSyntax creation => (creation.Type.ToString(), VbArguments(creation.ArgumentList)),
		_ => null
	};

	static SyntaxNode[] VbArguments(VbSyntax.ArgumentListSyntax? list)
		=> list?.Arguments.Select(argument => (SyntaxNode?)argument.GetExpression()).OfType<SyntaxNode>().ToArray() ?? [];

	static string? StringLiteral(SyntaxNode node) => node switch {
		LiteralExpressionSyntax literal => literal.Token.Value as string,
		VbSyntax.LiteralExpressionSyntax literal => literal.Token.Value as string,
		_ => null
	};

	List<BindingCall> ReadBindings(SyntaxNode root, string elementId, bool isRootComponent)
	{
		var result = new List<BindingCall>();
		var target = PropertyTarget(elementId, AddBinding, isRootComponent);
		foreach (var node in root.DescendantNodes()) {
			if (node is not (InvocationExpressionSyntax or VbSyntax.InvocationExpressionSyntax) || node.Parent == null
				|| CallOf(node) is not { } call || NormalizeTarget(call.Target) != target)
				continue;
			var arguments = call.Arguments.Length == 1 && CallOf(call.Arguments[0]) is { } created
				&& (created.Target == "Binding" || created.Target.EndsWith(".Binding", StringComparison.Ordinal)) ? created.Arguments : call.Arguments;
			if (arguments.Length >= 3 && StringLiteral(arguments[0]) is { } property && StringLiteral(arguments[2]) is { } member)
				result.Add(new BindingCall(node.Parent, property, arguments[1], NormalizeTarget(arguments[1].ToString()), arguments[2], member));
		}
		return result;
	}

	/// <summary>The components that a control can be bound to.</summary>
	IEnumerable<BindingSource> BindingSources(IComponent owner)
		=> GetHost().Container.Components.OfType<BindingSource>().Where(source => source != owner && source.Site?.Name is { Length: > 0 });

	/// <summary>The members of a data source's items. A project's own type or property can throw here; it then offers none.</summary>
	static List<PropertyDescriptor> MembersOf(object? dataSource, string dataMember = "")
	{
		if (dataSource == null) return [];
		try {
			return ListBindingHelper.GetListItemProperties(dataSource, dataMember, null).Cast<PropertyDescriptor>().ToList();
		} catch (Exception) {
			return [];
		}
	}

	/// <summary>A command takes a member that is one, and nothing else does.</summary>
	static bool CanBind(string property, PropertyDescriptor member)
		=> (property == CommandProperty) == typeof(System.Windows.Input.ICommand).IsAssignableFrom(member.PropertyType);

	static bool IsDataSourceProperty(PropertyDescriptor property) => property.Name == "DataSource" && property.PropertyType == typeof(object);

	/// <summary>The component or, for a BindingSource, the class that a typed DataSource names.</summary>
	object? DataSourceFromText(IComponent owner, string text)
	{
		text = text.Trim();
		if (text.Length == 0) return null;
		if (BindingSources(owner).FirstOrDefault(source => source.Site!.Name == text) is { } component) return component;
		if (owner is BindingSource && snapshotLoader?.ResolveType(text) is { IsGenericType: false, IsNested: false } type) return type;
		throw new ArgumentException(owner is BindingSource ? "Unknown binding source or class: " + text : "Unknown binding source: " + text);
	}

	/// <summary>Completes the row of a property that has to do with data.</summary>
	void DescribeDataProperty(IComponent component, PropertyDescriptor property, object? value, DesignerPropertyInfo info)
	{
		if (IsDataSourceProperty(property)) {
			var names = BindingSources(component).Select(source => source.Site!.Name!).ToList();
			// An array or a list that code assigns has no text to type.
			info.IsReadOnly = value is not (null or IComponent or Type);
			info.Value = value is IComponent current ? current.Site?.Name ?? "" : (value as Type)?.FullName ?? info.Value;
			if (component is BindingSource) {
				info.SuggestedValues = [.. names, .. TypeSuggestions()];
			} else {
				info.EditorKind = "ComponentReference";
				info.AllowedValues = ["", .. names];
			}
			return;
		}
		if (property.PropertyType != typeof(string) || property.Name is not ("DataMember" or "DisplayMember" or "ValueMember" or "DataPropertyName")) return;
		var owner = component is DataGridViewColumn column ? column.DataGridView : (object)component;
		if (owner == null || TypeDescriptor.GetProperties(owner)["DataSource"]?.GetValue(owner) is not { } dataSource) return;
		var members = MembersOf(dataSource, property.Name == "DataPropertyName" && owner is DataGridView grid ? grid.DataMember : "");
		info.SuggestedValues = members.Where(member => property.Name != "DataMember"
			|| member.PropertyType != typeof(string) && typeof(IEnumerable).IsAssignableFrom(member.PropertyType)).Select(member => member.Name).ToList();
	}

	/// <summary>The rows below (DataBindings): each offers the members of the form's binding sources.</summary>
	IEnumerable<DesignerPropertyInfo> DescribeBindings(IComponent component, bool isRootComponent)
	{
		if (component is not IBindableComponent) yield break;
		var bindings = ReadBindings(ParseDesignerFile(), component.Site?.Name ?? "", isRootComponent);
		var members = BindingSources(component).SelectMany(source => MembersOf(source).Select(member => (Text: source.Site!.Name + BindingSeparator + member.Name, Member: member))).ToList();
		if (bindings.Count == 0 && members.Count == 0) yield break;
		var properties = TypeDescriptor.GetProperties(component);
		foreach (var name in BindablePropertyNames.Where(name => properties[name] is { } property && (property.IsBrowsable || name == CommandProperty)).Union(bindings.Select(binding => binding.Property))) {
			var value = bindings.FirstOrDefault(binding => binding.Property == name)?.Text ?? "";
			var choices = members.Where(item => CanBind(name, item.Member)).Select(item => item.Text).ToList();
			if (value.Length == 0 && choices.Count == 0) continue;
			yield return new DesignerPropertyInfo {
				Name = BindingPrefix + name, DisplayName = "(DataBindings) " + name, Category = "Data",
				Description = "The binding source and the member that " + name + " shows.",
				TypeName = typeof(string).FullName!, Value = value, ShouldSerialize = value.Length > 0,
				EditorKind = "ComponentReference", // the IDE shows a closed list for it
				AllowedValues = [.. new[] { "", value }.Concat(choices).Distinct()]
			};
		}
	}

	/// <summary>Binds a property, changes what it is bound to, or removes the binding (an empty text).</summary>
	DesignerSessionState SetBinding(IComponent component, string elementId, string propertyName, string text, bool isRootComponent, long baseVersion)
	{
		var property = propertyName[BindingPrefix.Length..];
		if (component is not IBindableComponent || TypeDescriptor.GetProperties(component)[property] == null)
			throw new ArgumentException("Property not found: " + propertyName, nameof(propertyName));
		var root = ParseDesignerFile();
		var existing = ReadBindings(root, elementId, isRootComponent).FirstOrDefault(binding => binding.Property == property);
		var file = CurrentDesignerFile();
		var original = file.Text;
		string changed;
		if (String.IsNullOrWhiteSpace(text)) {
			if (existing == null) return CurrentState(baseVersion);
			changed = root.RemoveNode(existing.Statement, SyntaxRemoveOptions.KeepNoTrivia)!.ToDesignerSourceText();
		} else {
			var separator = text.IndexOf(BindingSeparator, StringComparison.Ordinal);
			var source = separator < 0 ? null : BindingSources(component).FirstOrDefault(item => item.Site!.Name == text[..separator].Trim());
			if (source == null) throw new ArgumentException("Unknown binding source: " + text, nameof(text));
			var member = text[(separator + BindingSeparator.Length)..].Trim();
			if (!MembersOf(source).Any(item => item.Name == member && CanBind(property, item)))
				throw new ArgumentException($"{source.Site!.Name} has no member {member} for {property}.", nameof(text));
			SyntaxNode Expression(object value) => IsVisualBasic ? SerializeValueVisualBasic(value) : SerializeValue(value);
			if (existing != null) {
				changed = root.ReplaceNodes([existing.SourceNode, existing.MemberNode], (node, _) =>
					Expression(node == existing.SourceNode ? source : member).WithTriviaFrom(node)).ToFullString();
			} else {
				var self = IsVisualBasic ? "Me." : "this.";
				var statement = $"{self}{PropertyTarget(elementId, AddBinding, isRootComponent)}({(IsVisualBasic ? "New" : "new")} System.Windows.Forms.Binding({Expression(property)}, {Expression(source)}, {Expression(member)}, {Expression(true)}))";
				changed = AddStatement(root, isRootComponent ? "" : elementId, statement).ToDesignerSourceText();
			}
		}
		file.Text = changed;
		try {
			CreateDesignSurface(current!);
		} catch (Exception exception) {
			file.Text = original;
			CreateDesignSurface(current!);
			return Rejected(baseVersion, "The binding could not be changed: " + exception.Message);
		}
		return CurrentState(baseVersion);
	}

	/// <summary>Adds a statement, written without its semicolon, to the lines of the component.</summary>
	SyntaxNode AddStatement(SyntaxNode root, string elementId, string statement)
	{
		if (root is VbSyntax.CompilationUnitSyntax) {
			var vbMethod = root.DescendantNodes().OfType<VbSyntax.MethodBlockSyntax>().First(method => method.BlockStatement is VbSyntax.MethodStatementSyntax { Identifier.ValueText: "InitializeComponent" });
			return root.ReplaceNode(vbMethod, WithStatement(vbMethod, elementId, Vb.SyntaxFactory.ParseExecutableStatement(statement)));
		}
		var initialize = root.DescendantNodes().OfType<MethodDeclarationSyntax>().First(method => method.Identifier.ValueText == "InitializeComponent");
		return root.ReplaceNode(initialize, WithStatement(initialize, elementId, SyntaxFactory.ParseStatement(statement + ";")));
	}
}
