using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>
/// Localizable forms. Their code calls <c>resources.ApplyResources(button1, "button1")</c>, and the values are in Form1.resx and, for
/// each language, in a file such as Form1.fr.resx. The snapshot has the .resx files from the default language to the one that the user
/// edits, so the last one hides the others and takes what is edited.
///
/// Every edit writes its values into the code as in any other form. Before the new state goes out, what the edit has added there for a
/// localizable property moves to the .resx. So all edits (typing, dragging, Toolbox, paste, smart tags) need nothing of their own.
/// What the code of the form assigned already before the edit stays in the code: it is not this designer's to move.
/// </summary>
sealed partial class DesignerHostService
{
	const string LocalizableProperty = "Localizable";

	/// <summary>The designer file as it was when the edit under way began.</summary>
	(DesignerDocumentSnapshot Document, string Source)? beforeEdit;

	void RememberSourceBeforeEdit() => beforeEdit = current == null ? null : (current, CurrentDesignerFile().Text);

	/// <summary>An assignment in InitializeComponent. <paramref name="Target"/> is without <c>this</c>.</summary>
	record SourceValue(string Target, SyntaxNode Statement, SyntaxNode Value);

	/// <summary>The form's .resx files, the one of the default language first and the one of the edited language last.</summary>
	List<DesignerSourceFileSnapshot> LanguageFiles() => current!.Files.Where(file =>
		file.Kind.Equals("Resource", StringComparison.OrdinalIgnoreCase) && file.FileName.EndsWith(".resx", StringComparison.OrdinalIgnoreCase)
		&& file.Base64.Length > 0).ToList();

	bool IsLocalizableForm(string source)
		=> ParseDesignerSource(source).DescendantNodes().Any(node => ResourceCall(node) != null)
			|| LanguageFiles().FirstOrDefault() is { } file && ResxImageResourceEditor.IsLocalizable(Convert.FromBase64String(file.Base64));

	SyntaxNode ParseDesignerSource(string source) => IsVisualBasic
		? Vb.VisualBasicSyntaxTree.ParseText(source).GetRoot() : CSharpSyntaxTree.ParseText(source).GetRoot();

	/// <summary>The name of the component and the key of an <c>ApplyResources</c> call; the form itself has no name here.</summary>
	(string Component, string Key)? ResourceCall(SyntaxNode node)
	{
		var (method, target, key) = node switch {
			InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member, ArgumentList.Arguments: [var first, var second] }
				=> (member.Name.Identifier.ValueText, first.Expression.ToString(), (SyntaxNode?)second.Expression),
			VbSyntax.InvocationExpressionSyntax { Expression: VbSyntax.MemberAccessExpressionSyntax member,
				ArgumentList.Arguments: [VbSyntax.SimpleArgumentSyntax first, VbSyntax.SimpleArgumentSyntax second] }
				=> (member.Name.Identifier.ValueText, first.Expression.ToString(), second.Expression),
			_ => ("", "", null)
		};
		return method == "ApplyResources" && key != null && snapshotLoader?.ValueOf(key, typeof(string)) is string text
			? (target is "this" or "Me" ? "" : NormalizeTarget(target), text) : null;
	}

	static SyntaxNode? InitializeComponent(SyntaxNode root) => root.DescendantNodes().FirstOrDefault(node => node switch {
		MethodDeclarationSyntax method => method.Identifier.ValueText == "InitializeComponent",
		VbSyntax.MethodBlockSyntax { BlockStatement: VbSyntax.MethodStatementSyntax method } => method.Identifier.ValueText == "InitializeComponent",
		_ => false
	});

	internal static List<SyntaxNode> StatementsOf(SyntaxNode? method) => method switch {
		MethodDeclarationSyntax { Body: { } body } => body.Statements.ToList<SyntaxNode>(),
		VbSyntax.MethodBlockSyntax block => block.Statements.ToList<SyntaxNode>(),
		_ => []
	};

	static List<SourceValue> AssignmentsOf(SyntaxNode root)
	{
		var result = new List<SourceValue>();
		foreach (var statement in StatementsOf(InitializeComponent(root)))
			if (statement is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment } && assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
				result.Add(new SourceValue(NormalizeTarget(assignment.Left.ToString()), statement, assignment.Right));
			else if (statement is VbSyntax.AssignmentStatementSyntax vbAssignment && vbAssignment.IsKind(Vb.SyntaxKind.SimpleAssignmentStatement))
				result.Add(new SourceValue(NormalizeTarget(vbAssignment.Left.ToString()), statement, vbAssignment.Right));
		return result;
	}

	/// <summary>Moves what the edit under way has added to the code of a localizable form into the .resx.</summary>
	void MoveNewValuesToResources()
	{
		if (beforeEdit is not { } before || !ReferenceEquals(before.Document, current)) return;
		beforeEdit = null;
		if (LanguageFiles().Count == 0 || CurrentDesignerFile().Text == before.Source || !IsLocalizableForm(before.Source)) return;
		var existing = AssignmentsOf(ParseDesignerSource(before.Source)).Select(item => item.Target).ToHashSet(StringComparer.Ordinal);
		// A component that the edit created has no values yet, so what it starts with is for every language.
		MoveToResources(target => !existing.Contains(target), component => component.Length > 0 && !existing.Contains(component));
		if (IsSameCode(before.Source, CurrentDesignerFile().Text))
			// Nothing but the .resx has changed, so neither has the layout of the code.
			CurrentDesignerFile().Text = before.Source;
	}

	bool IsSameCode(string first, string second) => IsVisualBasic
		? Vb.SyntaxFactory.AreEquivalent(Vb.VisualBasicSyntaxTree.ParseText(first), Vb.VisualBasicSyntaxTree.ParseText(second), false)
		: SyntaxFactory.AreEquivalent(CSharpSyntaxTree.ParseText(first), CSharpSyntaxTree.ParseText(second), false);

	void MoveToResources(Func<string, bool> isMoved, Func<string, bool> isForEveryLanguage)
	{
		var code = CurrentDesignerFile();
		var root = ParseDesignerSource(code.Text);
		var host = GetHost();
		var files = LanguageFiles();
		var calls = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var call in root.DescendantNodes().Select(ResourceCall).OfType<(string Component, string Key)>())
			calls.TryAdd(call.Component, call.Key);
		var changes = new List<(int Start, int End, string Text)>();
		var manager = "";
		foreach (var item in AssignmentsOf(root).Where(item => isMoved(item.Target))) {
			var dot = item.Target.LastIndexOf('.');
			var name = dot < 0 ? "" : item.Target[..dot];
			var component = dot < 0 ? host.RootComponent : DesignedComponents.Find(host, name);
			var property = component == null ? null : TypeDescriptor.GetProperties(component)[item.Target[(dot + 1)..]];
			if (property == null || !(property.IsLocalizable || snapshotLoader!.IsLocalized(component!, property.Name, out _)) || !CanStoreAsText(property.PropertyType)
				|| snapshotLoader!.ValueOf(item.Value, property.PropertyType) is not { } value)
				continue;
			var isNew = !calls.TryGetValue(name, out var objectKey);
			if (isNew)
				calls[name] = objectKey = name.Length == 0 ? "$this" : UnusedKey(name, calls.Values, files);
			var key = objectKey + "." + property.Name;
			var text = ResourceTextOf(value);
			var file = isForEveryLanguage(name) ? files[0] : files[^1];
			if (file == files[0] && files.Count > 1 || snapshotLoader.ResourceText(key) != text) {
				file.Base64 = Convert.ToBase64String(ResxImageResourceEditor.SetValue(Convert.FromBase64String(file.Base64), key, ResourceTypeName(property.PropertyType), text));
				snapshotLoader.SetLocalized(component!, property.Name, key, text, file.FileName);
			}
			if (isNew) {
				if (manager.Length == 0) manager = ResourceManagerName(root, changes);
				var self = IsVisualBasic ? "Me" : "this";
				changes.Add((item.Statement.Span.Start, item.Statement.Span.End,
					$"{manager}.ApplyResources({(name.Length == 0 ? self : self + "." + name)}, \"{objectKey}\"){(IsVisualBasic ? "" : ";")}"));
			} else changes.Add(LineOf(item.Statement, code.Text));
		}
		foreach (var (start, end, text) in changes.OrderByDescending(change => change.Start))
			code.Text = code.Text[..start] + text + code.Text[end..];
	}

	/// <summary>A key that no other component has. Entries of a deleted component may remain, also in languages that are not open, and
	/// a new component of that name must not take them over.</summary>
	static string UnusedKey(string name, IEnumerable<string> used, List<DesignerSourceFileSnapshot> files)
	{
		var taken = used.ToHashSet(StringComparer.Ordinal);
		for (var number = 0; ; number++) {
			var key = number == 0 ? name : name + "_" + number.ToString(CultureInfo.InvariantCulture);
			if (!taken.Contains(key) && !files.Any(file => ResxImageResourceEditor.HasValuesOf(Convert.FromBase64String(file.Base64), key)))
				return key;
		}
	}

	/// <summary>The statement with its line. A comment above it stays: it heads the statements of the component.</summary>
	static (int, int, string) LineOf(SyntaxNode statement, string source)
	{
		var (start, end) = (statement.Span.Start, statement.Span.End);
		while (start > 0 && source[start - 1] is ' ' or '\t') start--;
		if (start > 0 && source[start - 1] != '\n') return (statement.Span.Start, end, "");
		while (end < source.Length && source[end] is ' ' or '\t' or '\r') end++;
		if (end < source.Length && source[end] == '\n') return (start, end + 1, "");
		return (statement.Span.Start, statement.Span.End, "");
	}

	/// <summary>The local variable of the form's ComponentResourceManager; adds its declaration when there is none.</summary>
	string ResourceManagerName(SyntaxNode root, List<(int, int, string)> changes)
	{
		var method = InitializeComponent(root) ?? throw new InvalidOperationException("InitializeComponent was not found.");
		var locals = method.DescendantNodes().Select(node => node switch {
			VariableDeclaratorSyntax variable => (variable.Identifier.ValueText, variable.Initializer?.Value.ToString() ?? ""),
			VbSyntax.VariableDeclaratorSyntax { Names: [var variable] } declarator => (variable.Identifier.ValueText, declarator.ToString()),
			_ => (Name: "", Value: "")
		}).Where(local => local.Item1.Length > 0).ToList();
		if (locals.FirstOrDefault(local => local.Item2.Contains("ComponentResourceManager", StringComparison.Ordinal)).Item1 is { Length: > 0 } existing)
			return existing;
		var name = "resources";
		while (locals.Any(local => local.Item1.Equals(name, StringComparison.OrdinalIgnoreCase))) name = "component" + name;
		var first = StatementsOf(method).First();
		var source = root.ToFullString();
		var lineStart = source.LastIndexOf('\n', Math.Max(0, first.FullSpan.Start - 1)) + 1;
		if (lineStart < first.FullSpan.Start) lineStart = first.FullSpan.Start;
		var indent = new string(source[..first.Span.Start].Reverse().TakeWhile(character => character is ' ' or '\t').Reverse().ToArray());
		var newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
		const string type = "System.ComponentModel.ComponentResourceManager";
		var form = method.Ancestors().Select(node => node switch {
			ClassDeclarationSyntax declaration => declaration.Identifier.ValueText,
			VbSyntax.ClassBlockSyntax block => block.ClassStatement.Identifier.ValueText,
			_ => ""
		}).First(text => text.Length > 0);
		changes.Add((lineStart, lineStart, indent + (IsVisualBasic ? $"Dim {name} As {type} = New {type}(GetType({form}))"
			: $"{type} {name} = new {type}(typeof({form}));") + newline));
		return name;
	}

	/// <summary>Whether a .resx can hold a value of this type as text, so that <c>ApplyResources</c> reads it again.</summary>
	static bool CanStoreAsText(Type type) => type == typeof(string) || type == typeof(Font)
		|| !typeof(Image).IsAssignableFrom(type) && type != typeof(Icon) && TypeDescriptor.GetConverter(type) is { } converter
			&& converter.CanConvertFrom(typeof(string)) && converter.CanConvertTo(typeof(string));

	static string ResourceTextOf(object value) => value switch {
		string text => text,
		// The converter would name the substitute of a family that this machine does not have.
		Font font => string.Create(CultureInfo.InvariantCulture, $"{FontFamilyName(font)}, {font.Size}{FontUnits.First(item => item.Unit == font.Unit).Suffix}")
			+ (font.Style == FontStyle.Regular ? "" : ", style=" + font.Style),
		_ => TypeDescriptor.GetConverter(value).ConvertToInvariantString(value) ?? ""
	};

	/// <summary>The type as Visual Studio names it in a .resx: by the assembly of the .NET Framework, which every runtime forwards.</summary>
	static string ResourceTypeName(Type type)
	{
		if (type == typeof(string)) return "";
		var assembly = type.Namespace switch {
			"System" when type.Assembly == typeof(object).Assembly => "mscorlib",
			"System.Drawing" => "System.Drawing",
			"System.Windows.Forms" => "System.Windows.Forms",
			_ => type.Assembly.GetName().Name
		};
		return type.FullName + ", " + assembly;
	}

	/// <summary>In a localizable form the value of the edited language. A value that this language takes over from the default one has
	/// nothing to reset.</summary>
	bool ResetLocalized(IComponent component, string propertyName)
	{
		if (snapshotLoader?.IsLocalized(component, propertyName, out var fileName) != true) return false;
		var file = LanguageFiles().LastOrDefault();
		if (file == null || file.FileName != fileName || !snapshotLoader.TryGetResourceOrigin(component, propertyName, out _, out var key))
			throw new InvalidOperationException($"{component.Site?.Name}.{propertyName} has no value of its own in this language. It comes from {Path.GetFileName(fileName)}.");
		file.Base64 = Convert.ToBase64String(ResxImageResourceEditor.RemoveValue(Convert.FromBase64String(file.Base64), key));
		CreateDesignSurface(current!);
		return true;
	}

	/// <summary>Takes the pictures and texts of deleted components out of the form's .resx files. What the code still names stays.</summary>
	void RemoveResourcesOf(string[] elementIds)
	{
		var source = CurrentDesignerFile().Text;
		foreach (var elementId in elementIds.Where(id => !source.Contains($"\"{id}.", NameComparison)))
			foreach (var file in LanguageFiles()) {
				var bytes = Convert.FromBase64String(file.Base64);
				var without = ResxImageResourceEditor.RemoveValuesOf(bytes, elementId);
				if (without != bytes) file.Base64 = Convert.ToBase64String(without);
			}
	}

	/// <summary>Whether the edited language has a value of its own for the property.</summary>
	bool IsSetInLanguage(IComponent component, string propertyName)
		=> snapshotLoader?.IsLocalized(component, propertyName, out var fileName) == true && fileName == LanguageFiles().LastOrDefault()?.FileName;

	DesignerPropertyInfo DescribeLocalizable() => new() {
		Name = LocalizableProperty, DisplayName = LocalizableProperty, Category = "Design", Kind = "Boolean", TypeName = "System.Boolean",
		Description = "Whether the form keeps its texts and layout in a .resx file for each language.",
		Value = IsLocalizableForm(CurrentDesignerFile().Text) ? "True" : "False"
	};

	/// <summary>Makes the form localizable: what its code assigns to localizable properties moves to the .resx of the default language.</summary>
	void SetLocalizable(string value)
	{
		var localizable = Boolean.Parse(value);
		var isLocalizable = IsLocalizableForm(CurrentDesignerFile().Text);
		if (localizable == isLocalizable) return;
		if (!localizable)
			throw new NotSupportedException("The designer cannot put the texts of a localizable form back into its code. Undo takes back the change that made it localizable.");
		var files = LanguageFiles();
		if (files.Count == 0) throw new InvalidOperationException("The form has no .resx file.");
		var before = current!.Files.Select(file => (file, file.Text, file.Base64)).ToList();
		beforeEdit = null;
		try {
			files[0].Base64 = Convert.ToBase64String(ResxImageResourceEditor.SetLocalizable(Convert.FromBase64String(files[0].Base64)));
			MoveToResources(_ => true, _ => true);
			CreateDesignSurface(current!);
		} catch {
			foreach (var (file, text, base64) in before)
				(file.Text, file.Base64) = (text, base64);
			CreateDesignSurface(current!);
			throw;
		}
	}
}
