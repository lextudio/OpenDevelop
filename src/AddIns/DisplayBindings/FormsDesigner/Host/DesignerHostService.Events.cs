using System.ComponentModel;
using System.ComponentModel.Design;
using System.Reflection;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>
/// The handlers of events in the form's source: "+=" and AddHandler in InitializeComponent, also in the forms of older Visual Studio
/// versions, and the Handles clauses of Visual Basic, which are in the code that the user writes. A new handler of Visual Basic gets such a
/// clause, as in Visual Studio: the SDK refuses AddHandler in InitializeComponent (WFO3012).
/// </summary>
sealed partial class DesignerHostService
{
	StringComparison NameComparison => IsVisualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

	string FormClassName => GetHost().RootComponent?.Site?.Name ?? "";

	/// <summary>The files that can have a part of the form's class: the user's first, then the designer file.</summary>
	IEnumerable<DesignerSourceFileSnapshot> CodeFiles()
		=> current!.Files.Where(file => file.Kind.Equals("Source", StringComparison.OrdinalIgnoreCase)).Append(CurrentDesignerFile()).Distinct();

	/// <summary>The parts of the form's class in a text. Other classes can stand before it.</summary>
	IEnumerable<ClassDeclarationSyntax> FormClasses(string text)
		=> CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().Where(item => item.Identifier.ValueText == FormClassName);

	IEnumerable<VbSyntax.ClassBlockSyntax> FormClassesVisualBasic(string text)
		=> Vb.VisualBasicSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<VbSyntax.ClassBlockSyntax>()
			.Where(item => item.ClassStatement.Identifier.ValueText.Equals(FormClassName, NameComparison));

	/// <summary>The names in the form's class that no new component can have, besides those of the components: the user's fields, properties
	/// and methods, and the class itself.</summary>
	IEnumerable<string> MemberNames()
		=> CodeFiles().SelectMany(file => IsVisualBasic
			? FormClassesVisualBasic(file.Text).SelectMany(type => type.Members).SelectMany(member => member switch {
				VbSyntax.FieldDeclarationSyntax field => field.Declarators.SelectMany(item => item.Names).Select(name => name.Identifier.ValueText),
				VbSyntax.PropertyBlockSyntax property => [property.PropertyStatement.Identifier.ValueText],
				VbSyntax.PropertyStatementSyntax property => [property.Identifier.ValueText],
				VbSyntax.EventStatementSyntax declared => [declared.Identifier.ValueText],
				VbSyntax.MethodBlockSyntax method => [method.SubOrFunctionStatement.Identifier.ValueText],
				VbSyntax.TypeBlockSyntax nested => [nested.BlockStatement.Identifier.ValueText],
				_ => Enumerable.Empty<string>()
			})
			: FormClasses(file.Text).SelectMany(type => type.Members).SelectMany(member => member switch {
				BaseFieldDeclarationSyntax field => field.Declaration.Variables.Select(variable => variable.Identifier.ValueText),
				PropertyDeclarationSyntax property => [property.Identifier.ValueText],
				MethodDeclarationSyntax method => [method.Identifier.ValueText],
				BaseTypeDeclarationSyntax nested => [nested.Identifier.ValueText],
				_ => Enumerable.Empty<string>()
			})).Append(FormClassName).Distinct();

	/// <summary>The names that a new component cannot have.</summary>
	HashSet<string> UsedNames() => new(GetHost().Container.Components.Cast<IComponent>().Select(component => component.Site?.Name ?? "").Concat(MemberNames()),
		IsVisualBasic ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

	static MethodDeclarationSyntax? InitializeComponentOf(SyntaxNode root)
		=> root.DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault(item => item.Identifier.ValueText == "InitializeComponent");

	static VbSyntax.MethodBlockSyntax? InitializeComponentOfVisualBasic(SyntaxNode root)
		=> root.DescendantNodes().OfType<VbSyntax.MethodBlockSyntax>().FirstOrDefault(item => item.BlockStatement is VbSyntax.MethodStatementSyntax method
			&& method.Identifier.ValueText.Equals("InitializeComponent", StringComparison.OrdinalIgnoreCase));

	/// <summary>The name of the form's method in what is added to an event: "Name", "this.Name", either in "new EventHandler(...)". Null for
	/// anything else, such as a lambda or a method of another object.</summary>
	SimpleNameSyntax? HandlerName(ExpressionSyntax expression) => expression switch {
		ParenthesizedExpressionSyntax inner => HandlerName(inner.Expression),
		CastExpressionSyntax cast => HandlerName(cast.Expression),
		BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: [var only] } => HandlerName(only.Expression),
		IdentifierNameSyntax name => name,
		MemberAccessExpressionSyntax { Expression: var owner } access when owner is ThisExpressionSyntax or BaseExpressionSyntax || owner.ToString() == FormClassName => access.Name,
		_ => null
	};

	VbSyntax.SimpleNameSyntax? HandlerNameVisualBasic(SyntaxNode expression) => expression switch {
		VbSyntax.ParenthesizedExpressionSyntax inner => HandlerNameVisualBasic(inner.Expression),
		VbSyntax.CastExpressionSyntax cast => HandlerNameVisualBasic(cast.Expression),
		VbSyntax.ObjectCreationExpressionSyntax { ArgumentList.Arguments: [VbSyntax.SimpleArgumentSyntax only] } => HandlerNameVisualBasic(only.Expression),
		VbSyntax.UnaryExpressionSyntax address when address.IsKind(Vb.SyntaxKind.AddressOfExpression) => HandlerNameVisualBasic(address.Operand),
		VbSyntax.IdentifierNameSyntax name => name,
		VbSyntax.MemberAccessExpressionSyntax { Expression: { } owner } access when owner is VbSyntax.InstanceExpressionSyntax || owner.ToString().Equals(FormClassName, NameComparison) => access.Name,
		_ => null
	};

	/// <summary>One entry of a Handles clause: "Handles Button1.Click, MyBase.Load" has two.</summary>
	sealed record HandledEvent(DesignerSourceFileSnapshot File, VbSyntax.MethodStatementSyntax Method, VbSyntax.HandlesClauseItemSyntax Item)
	{
		/// <summary>The field of the event, or null for an event of the form itself.</summary>
		public string? Field => Item.EventContainer switch {
			VbSyntax.WithEventsEventContainerSyntax container => container.Identifier.ValueText,
			VbSyntax.WithEventsPropertyEventContainerSyntax property => property.WithEventsContainer.Identifier.ValueText,
			_ => null
		};

		/// <summary>As in the index of the handlers: "Button1.Click", or "Load" for an event of the form itself.</summary>
		public string Target => (Field == null ? "" : Field + ".")
			+ (Item.EventContainer is VbSyntax.WithEventsPropertyEventContainerSyntax container ? container.Property.Identifier.ValueText + "." : "")
			+ Item.EventMember.Identifier.ValueText;
	}

	IEnumerable<HandledEvent> HandledEvents()
		=> !IsVisualBasic ? [] : CodeFiles().SelectMany(file => FormClassesVisualBasic(file.Text).SelectMany(type => type.Members)
			.Select(member => member is VbSyntax.MethodBlockSyntax block ? block.SubOrFunctionStatement : member as VbSyntax.MethodStatementSyntax)
			.Where(method => method?.HandlesClause != null).SelectMany(method => method!.HandlesClause.Events, (method, item) => new HandledEvent(file, method!, item)));

	/// <summary>Takes one entry out of its Handles clause, and the clause when it was the last. The rest of the text stays as it is.</summary>
	static void RemoveHandledEvent(HandledEvent handled)
	{
		var clause = handled.Method.HandlesClause;
		var index = clause.Events.IndexOf(handled.Item);
		var (start, end) = clause.Events.Count == 1 ? (clause.GetFirstToken().GetPreviousToken().Span.End, clause.Span.End)
			: index == 0 ? (handled.Item.SpanStart, clause.Events[1].SpanStart) : (clause.Events[index - 1].Span.End, handled.Item.Span.End);
		handled.File.Text = handled.File.Text.Remove(start, end - start);
	}

	void RemoveHandledEventsOf(string elementId)
	{
		while (HandledEvents().FirstOrDefault(item => elementId.Equals(item.Field, NameComparison)) is { } handled)
			RemoveHandledEvent(handled);
	}

	/// <summary>Connects the event with a method of the form, or with none for an empty name. A line that is there already keeps its form,
	/// and an event in a Handles clause stays one.</summary>
	void RewriteEvent(string elementId, EventDescriptor descriptor, string handlerName)
	{
		if (!String.IsNullOrEmpty(handlerName) && !IsValidIdentifier(handlerName))
			throw new ArgumentException("This is not the name of a method: " + handlerName, nameof(handlerName));
		var handledIn = IsVisualBasic ? RewriteEventVisualBasic(elementId, descriptor, handlerName) : RewriteEventCSharp(elementId, descriptor, handlerName);
		if (!String.IsNullOrEmpty(handlerName))
			AddHandlerMethod(descriptor, handlerName, handledIn);
	}

	string? RewriteEventCSharp(string elementId, EventDescriptor descriptor, string handlerName)
	{
		var designerFile = CurrentDesignerFile();
		var root = CSharpSyntaxTree.ParseText(designerFile.Text).GetCompilationUnitRoot();
		var target = elementId + "." + descriptor.Name;
		var isRootComponent = elementId == FormClassName;
		var initialize = InitializeComponentOf(root) ?? throw new InvalidOperationException("The designer source has no InitializeComponent method.");
		var existing = initialize.DescendantNodes().OfType<AssignmentExpressionSyntax>()
			.FirstOrDefault(item => item.IsKind(SyntaxKind.AddAssignmentExpression)
				&& EventTargetMatches(NormalizeTarget(item.Left.ToString()), target, descriptor.Name, isRootComponent));
		if (String.IsNullOrEmpty(handlerName)) {
			if (existing?.Parent is StatementSyntax statement)
				designerFile.Text = root.RemoveNode(statement, SyntaxRemoveOptions.KeepNoTrivia)!.ToDesignerSourceText();
			return null;
		}
		if (existing != null) {
			ExpressionSyntax old = HandlerName(existing.Right) ?? existing.Right;
			if (old is SimpleNameSyntax name && name.Identifier.ValueText == handlerName) return null;
			root = root.ReplaceNode(old, SyntaxFactory.IdentifierName(handlerName).WithTriviaFrom(old));
		} else {
			var sourceTarget = isRootComponent ? "this." + descriptor.Name : "this." + target;
			var statement = SyntaxFactory.ParseStatement($"{sourceTarget} += {handlerName};\n");
			root = root.ReplaceNode(initialize, WithStatement(initialize, isRootComponent ? "" : elementId, statement, hookup: true));
		}
		designerFile.Text = root.ToDesignerSourceText();
		return null;
	}

	/// <summary>The entry of an event in a Handles clause, or null when it can have none: only fields with WithEvents can.</summary>
	string? HandlesEntry(string elementId, EventDescriptor descriptor, bool isRootComponent)
	{
		if (isRootComponent) return "MyBase." + descriptor.Name;
		// "SplitContainer1.Panel1.Paint" is the longest that the language has.
		var names = elementId.Split('.');
		if (names.Length > 2) return null;
		var field = CodeFiles().SelectMany(file => FormClassesVisualBasic(file.Text)).SelectMany(type => type.Members).OfType<VbSyntax.FieldDeclarationSyntax>()
			.FirstOrDefault(item => item.Declarators.SelectMany(declarator => declarator.Names).Any(name => name.Identifier.ValueText.Equals(names[0], NameComparison)));
		if (field == null ? !IsInheritedWithEvents(names[0]) : !field.Modifiers.Any(modifier => modifier.IsKind(Vb.SyntaxKind.WithEventsKeyword))) return null;
		if (Vb.SyntaxFacts.GetKeywordKind(names[0]) != Vb.SyntaxKind.None) names[0] = "[" + names[0] + "]";
		return String.Join(".", names) + "." + descriptor.Name;
	}

	/// <summary>Whether a base form, in Visual Basic too, has the field: the compiler makes a property of it, and names that at the field behind.</summary>
	bool IsInheritedWithEvents(string name)
	{
		for (var type = GetHost().RootComponent.GetType(); type != null && type.Assembly != typeof(System.Windows.Forms.Form).Assembly; type = type.BaseType)
			if (type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Any(field => name.Equals(
				field.GetCustomAttribute<System.Runtime.CompilerServices.AccessedThroughPropertyAttribute>()?.PropertyName, NameComparison)))
				return true;
		return false;
	}

	/// <returns>The entry for the Handles clause of a method that must be made for the event, or null.</returns>
	string? RewriteEventVisualBasic(string elementId, EventDescriptor descriptor, string handlerName)
	{
		var designerFile = CurrentDesignerFile();
		var root = (VbSyntax.CompilationUnitSyntax)Vb.VisualBasicSyntaxTree.ParseText(designerFile.Text).GetRoot();
		var target = elementId + "." + descriptor.Name;
		var isRootComponent = elementId == FormClassName;
		var initialize = InitializeComponentOfVisualBasic(root) ?? throw new InvalidOperationException("The designer source has no InitializeComponent method.");
		var existing = initialize.DescendantNodes().OfType<VbSyntax.AddRemoveHandlerStatementSyntax>()
			.FirstOrDefault(item => item.IsKind(Vb.SyntaxKind.AddHandlerStatement)
				&& EventTargetMatches(NormalizeTarget(item.EventExpression.ToString()), target, descriptor.Name, isRootComponent));
		var handled = existing != null ? null : HandledEvents().FirstOrDefault(item => EventTargetMatches(item.Target, target, descriptor.Name, isRootComponent));
		if (handled != null) {
			if (handled.Method.Identifier.ValueText.Equals(handlerName, NameComparison)) return null;
			RemoveHandledEvent(handled);
			if (String.IsNullOrEmpty(handlerName)) return null;
		}
		if (existing == null && !String.IsNullOrEmpty(handlerName) && (handled?.Item.ToString() ?? HandlesEntry(elementId, descriptor, isRootComponent)) is { } entry) {
			if (FindMethodVisualBasic(handlerName) is var (file, method)) {
				file.Text = file.Text.Insert(method.Span.End, (method.HandlesClause == null ? " Handles " : ", ") + entry);
				return null;
			}
			if (!IsInheritedHandler(descriptor, handlerName)) return entry;
			root = (VbSyntax.CompilationUnitSyntax)Vb.VisualBasicSyntaxTree.ParseText(designerFile.Text).GetRoot();
			initialize = InitializeComponentOfVisualBasic(root)!;
		}
		if (String.IsNullOrEmpty(handlerName)) {
			if (existing != null)
				designerFile.Text = root.RemoveNode(existing, SyntaxRemoveOptions.KeepNoTrivia)!.ToDesignerSourceText();
			return null;
		}
		if (existing != null) {
			var name = HandlerNameVisualBasic(existing.DelegateExpression);
			if (name?.Identifier.ValueText.Equals(handlerName, NameComparison) == true) return null;
			root = name != null ? root.ReplaceNode(name, Vb.SyntaxFactory.IdentifierName(handlerName).WithTriviaFrom(name))
				: root.ReplaceNode(existing.DelegateExpression, Vb.SyntaxFactory.AddressOfExpression(Vb.SyntaxFactory.ParseExpression("Me." + handlerName)).WithTriviaFrom(existing.DelegateExpression));
		} else {
			var sourceTarget = isRootComponent ? "Me." + descriptor.Name : "Me." + target;
			var statement = Vb.SyntaxFactory.ParseExecutableStatement($"AddHandler {sourceTarget}, AddressOf Me.{handlerName}");
			root = root.ReplaceNode(initialize, WithStatement(initialize, isRootComponent ? "" : elementId, statement, hookup: true));
		}
		designerFile.Text = root.ToDesignerSourceText();
		return null;
	}

	(DesignerSourceFileSnapshot File, VbSyntax.MethodStatementSyntax Method)? FindMethodVisualBasic(string name)
	{
		foreach (var file in CodeFiles())
			foreach (var method in FormClassesVisualBasic(file.Text).SelectMany(type => type.Members).OfType<VbSyntax.MethodBlockSyntax>())
				if (method.SubOrFunctionStatement.Identifier.ValueText.Equals(name, NameComparison))
					return (file, method.SubOrFunctionStatement);
		return null;
	}

	bool IsInheritedHandler(EventDescriptor descriptor, string handlerName)
		=> descriptor.EventType?.GetMethod("Invoke") is { } invoke
			&& InheritedForm.HasHandler(GetHost().RootComponent.GetType(), projectAssembly, FormClassName, handlerName, invoke, IsVisualBasic);

	/// <summary>Makes the method unless the form or a base class has it: in the user's part of the form's class or, for a form in one file,
	/// in the designer file.</summary>
	void AddHandlerMethod(EventDescriptor descriptor, string handlerName, string? handledIn)
	{
		var exists = IsVisualBasic ? FindMethodVisualBasic(handlerName) != null : CodeFiles().SelectMany(file => FormClasses(file.Text))
			.SelectMany(type => type.Members).OfType<MethodDeclarationSyntax>().Any(method => method.Identifier.ValueText == handlerName);
		if (exists || IsInheritedHandler(descriptor, handlerName)) return;
		var parameters = descriptor.EventType?.GetMethod("Invoke")?.GetParameters() ?? [];
		if (IsVisualBasic) {
			foreach (var file in CodeFiles())
				if (FormClassesVisualBasic(file.Text).FirstOrDefault() is { } type) {
					// VB's NormalizeWhitespace round-trips "name As Type" parameter lists cleanly, while a
					// bare "Type name" list gets "System . Object" spacing artifacts.
					var list = String.Join(", ", parameters.Select((parameter, index) => (parameter.Name ?? "arg" + index) + " As " + TypeNameAt(type, parameter.ParameterType)));
					var member = ParseMemberMethod($"Private Sub {handlerName}({list}){(handledIn == null ? "" : " Handles " + handledIn)}\nEnd Sub");
					file.Text = type.SyntaxTree.GetRoot().ReplaceNode(type, DesignerSourceLayout.AddMember(type, member, blankLineBefore: true)).ToFullString();
					return;
				}
		} else {
			foreach (var file in CodeFiles())
				if (FormClasses(file.Text).FirstOrDefault() is { } type) {
					var list = String.Join(", ", parameters.Select((parameter, index) => TypeNameAt(type, parameter.ParameterType) + " " + (parameter.Name ?? "arg" + index)));
					var member = (MethodDeclarationSyntax)SyntaxFactory.ParseMemberDeclaration($"private void {handlerName}({list}) {{\n}}\n")!;
					file.Text = type.SyntaxTree.GetRoot().ReplaceNode(type, DesignerSourceLayout.AddMember(type, member, blankLineBefore: true)).ToFullString();
					return;
				}
		}
	}

	/// <summary>The type as Visual Studio writes it there: without its namespace where the file or the project imports that.</summary>
	string TypeNameAt(SyntaxNode place, Type type)
	{
		if (type == typeof(object)) return IsVisualBasic ? "Object" : "object";
		var fullName = (type.FullName ?? type.Name).Replace('+', '.');
		if (type.IsGenericType || type.Namespace is not { Length: > 0 } space) return fullName;
		var imported = new HashSet<string>(current!.GlobalUsingNamespaces.Concat(place.SyntaxTree.GetRoot().DescendantNodes().Select(node => node switch {
			UsingDirectiveSyntax { Alias: null, StaticKeyword.RawKind: 0, Name: { } name } => name.ToString().Replace("global::", ""),
			VbSyntax.SimpleImportsClauseSyntax { Alias: null } clause => clause.Name.ToString(),
			_ => ""
		})), NameComparer);
		if (!imported.Contains(space)) return fullName;
		var name = fullName[(space.Length + 1)..];
		// Another imported namespace can have the name too.
		return AppDomain.CurrentDomain.GetAssemblies().Any(assembly => imported.Any(other => other.Length > 0 && !NameComparer.Equals(other, space)
			&& assembly.GetType(other + "." + name, false, IsVisualBasic) is { IsPublic: true })) ? fullName : name;
	}

	/// <summary>Parses a single VB member declaration through a dummy partial class; the
	/// VisualBasic SyntaxFactory has no ParseMemberDeclaration equivalent.</summary>
	static VbSyntax.MethodBlockSyntax ParseMemberMethod(string text)
	{
		var unit = (VbSyntax.CompilationUnitSyntax)Vb.VisualBasicSyntaxTree.ParseText("Partial Class Dummy\n" + text + "\nEnd Class").GetRoot();
		return unit.DescendantNodes().OfType<VbSyntax.MethodBlockSyntax>().First();
	}

	/// <summary>Parses the sources once and indexes every "target.Event" (or bare
	/// root-shorthand "Event") handler they contain, so <see cref="DescribeEvents"/>
	/// can do an O(1) lookup per event instead of re-parsing the file and re-walking its whole
	/// syntax tree for EVERY browsable event of EVERY component - the same
	/// O(components x events x fileSize) blowup <see cref="BuildAssignedTargetIndex"/> fixes for
	/// properties, just worse here because the old code didn't even hoist the parse out of the
	/// per-event closure.</summary>
	Dictionary<string, string> BuildEventHandlerIndex()
	{
		var handlers = new Dictionary<string, string>(IsVisualBasic ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
		if (IsVisualBasic) {
			var initialize = InitializeComponentOfVisualBasic(Vb.VisualBasicSyntaxTree.ParseText(CurrentDesignerFile().Text).GetRoot());
			foreach (var statement in initialize?.DescendantNodes().OfType<VbSyntax.AddRemoveHandlerStatementSyntax>() ?? []) {
				if (statement.IsKind(Vb.SyntaxKind.AddHandlerStatement))
					handlers.TryAdd(NormalizeTarget(statement.EventExpression.ToString()),
						HandlerNameVisualBasic(statement.DelegateExpression)?.Identifier.ValueText ?? statement.DelegateExpression.ToString());
			}
			foreach (var handled in HandledEvents())
				handlers.TryAdd(handled.Target, handled.Method.Identifier.ValueText);
		} else {
			var initialize = InitializeComponentOf(CSharpSyntaxTree.ParseText(CurrentDesignerFile().Text).GetRoot());
			foreach (var assignment in initialize?.DescendantNodes().OfType<AssignmentExpressionSyntax>() ?? []) {
				if (assignment.IsKind(SyntaxKind.AddAssignmentExpression))
					handlers.TryAdd(NormalizeTarget(assignment.Left.ToString()), HandlerName(assignment.Right)?.Identifier.ValueText ?? assignment.Right.ToString());
			}
		}
		return handlers;
	}

	List<DesignerEventInfo> DescribeEvents(IComponent component, Dictionary<string, string> handlerIndex)
	{
		// The root form is conventionally emitted as "this.Load += ..." rather
		// than "Form1.Load += ...".  A component's site name is still Form1,
		// so accept the root shorthand as well as the normal component target.
		var isRootComponent = ReferenceEquals(component, GetHost().RootComponent);
		return TypeDescriptor.GetEvents(component).Cast<EventDescriptor>().Where(item => item.IsBrowsable).Select(item => {
			var target = (DesignedComponents.NameOf(component) ?? "") + "." + item.Name;
			var handler = handlerIndex.TryGetValue(target, out var direct) ? direct
				: isRootComponent && handlerIndex.TryGetValue(item.Name, out var bare) ? bare : "";
			return new DesignerEventInfo { Name = item.Name, Category = item.Category ?? "Action", HandlerTypeName = item.EventType?.FullName ?? item.EventType?.Name ?? "", Handler = handler };
		}).ToList();
	}

	bool EventTargetMatches(string normalizedTarget, string componentTarget, string eventName, bool isRootComponent)
		=> normalizedTarget.Equals(componentTarget, NameComparison) || (isRootComponent && normalizedTarget.Equals(eventName, NameComparison));
}
