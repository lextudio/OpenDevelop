using ICSharpCode.SharpDevelop.Designer.Remote;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.ComponentModel.Design.Serialization;
using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;
using System.Windows.Forms;
using System.Xml.Linq;
using System.Drawing;
using System.Reflection;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>First child-owned Roslyn load path; intentionally source-in/memory-only.
/// Handles both the C# and the Visual Basic designer-file dialects.</summary>
sealed partial class SnapshotDesignerLoader : BasicDesignerLoader
{
	readonly DesignerDocumentSnapshot snapshot;
	readonly Func<string, Type?> projectTypeResolver;
	readonly IReadOnlyList<Assembly> projectAssemblies;
	readonly Dictionary<string, IComponent> components;
	/// <summary>InitializeComponent's local variables (Visual Studio declares each TreeNode as one,
	/// e.g. <c>TreeNode treeNode1 = new TreeNode("Leaf");</c>), resolved like fields.</summary>
	readonly Dictionary<string, object> locals;
	readonly Dictionary<string, ResourceValue> resources = new(StringComparer.Ordinal);
	readonly Dictionary<IComponent, Dictionary<string, ResourceOrigin>> resourceOrigins = new();
	/// <summary>The properties that <c>ApplyResources</c> sets, with the .resx file: each language has its own value there.</summary>
	readonly Dictionary<(IComponent Component, string Property), string> localized = new();

	record ResourceValue(object Value, string FileName);
	record ResourceOrigin(string FileName, string Key);

	public SnapshotDesignerLoader(DesignerDocumentSnapshot snapshot, Func<string, Type?> projectTypeResolver, IReadOnlyList<Assembly> projectAssemblies)
	{
		this.snapshot = snapshot;
		this.projectTypeResolver = projectTypeResolver;
		this.projectAssemblies = projectAssemblies;
		var names = IsVisualBasic ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
		components = new(names);
		locals = new(names);
	}

	public bool IsVisualBasic => snapshot.Language.Equals("VisualBasic", StringComparison.OrdinalIgnoreCase)
		|| snapshot.DesignerFileName.EndsWith(".vb", StringComparison.OrdinalIgnoreCase)
		|| snapshot.PrimaryFileName.EndsWith(".vb", StringComparison.OrdinalIgnoreCase);

	protected override void PerformLoad(IDesignerSerializationManager serializationManager)
	{
		LoadResources();
		LoadProjectValues();
		var source = snapshot.Files.FirstOrDefault(f => f.Kind.Equals("Designer", StringComparison.OrdinalIgnoreCase))?.Text
			?? snapshot.Files.First().Text;
		if (IsVisualBasic) {
			PerformLoadVisualBasic(source);
			return;
		}
		var root = CSharpSyntaxTree.ParseText(source).GetCompilationUnitRoot();
		var method = root.DescendantNodes().OfType<MethodDeclarationSyntax>()
			.FirstOrDefault(m => m.Identifier.ValueText == "InitializeComponent")
			?? throw new InvalidOperationException("InitializeComponent was not found.");
		var className = method.Ancestors().OfType<ClassDeclarationSyntax>().First().Identifier.ValueText;
		SetBaseComponentClassName(className);
		var form = CreateRoot(className);
		foreach (var statement in method.Body?.Statements ?? default)
			if (!ExecuteLayoutCall(statement)) Execute(statement);
		Finish();
	}

	readonly List<Action> atTheEnd = [];

	/// <summary>A table of a fixed size has no room for its controls before its RowCount, which stands after the GrowStyle in the code.</summary>
	void SetValue(PropertyDescriptor property, object? owner, object value)
	{
		property = SourceUrl.Of(property, owner);
		var converted = ConvertValue(value, property.PropertyType);
		if (owner is TableLayoutPanel && property.Name == nameof(TableLayoutPanel.GrowStyle)) atTheEnd.Add(() => property.SetValue(owner, converted));
		else property.SetValue(owner, converted);
	}

	void Finish()
	{
		foreach (var action in atTheEnd) action();
		FinishLayout();
	}

	/// <summary>The root form has a parent here, so it cannot be a top-level window; the source keeps its value.</summary>
	bool CanBeSet(PropertyDescriptor property, object? owner)
		=> !property.IsReadOnly && !(property.Name == "TopLevel" && owner is Form && ReferenceEquals(owner, components["this"]));

	/// <summary>Why the controls of the base form are not shown, or null.</summary>
	public string? InheritanceProblem { get; private set; }

	/// <summary>What the code creates of a type that is not there, for example because the package of a SerialPort is missing.</summary>
	public List<(string Name, string Type)> MissingComponents { get; } = [];

	/// <summary>Only a field of the form is a component. "Icon = new X()" sets a property.</summary>
	void NoteMissing(string target, string type)
	{
		if (TypeDescriptor.GetProperties(components["this"])[target] == null) MissingComponents.Add((target, type.Replace("global::", "", StringComparison.Ordinal)));
	}

	/// <summary>The components whose constructor failed, with the reason. The form opens without them, as without the missing ones.</summary>
	public List<(string Name, string Type, string Reason)> FailedComponents { get; } = [];

	void CreateComponent(Type type, string name)
	{
		try {
			components[name] = LoaderHost.CreateComponent(type, name);
		} catch (Exception exception) {
			// One whose designer failed is there already.
			if (LoaderHost.Container.Components[name] is { } unfinished) LoaderHost.DestroyComponent(unfinished);
			FailedComponents.Add((name, type.FullName ?? type.Name, exception.GetBaseException().Message));
		}
	}

	IComponent CreateRoot(string className)
	{
		var form = InheritedForm.CreateRoot(LoaderHost, snapshot, IsVisualBasic, className, projectAssemblies, out var problem);
		InheritanceProblem = problem;
		foreach (var inherited in InheritedForm.Accessible(LoaderHost))
			components[inherited.Site!.Name!] = inherited;
		return components["this"] = components[className] = form;
	}

	void PerformLoadVisualBasic(string source)
	{
		var root = (VbSyntax.CompilationUnitSyntax)Vb.VisualBasicSyntaxTree.ParseText(source).GetRoot();
		var method = root.DescendantNodes().OfType<VbSyntax.MethodBlockSyntax>()
			.FirstOrDefault(m => m.BlockStatement is VbSyntax.MethodStatementSyntax ms
				&& ms.DeclarationKeyword.IsKind(Vb.SyntaxKind.SubKeyword)
				&& ms.Identifier.ValueText == "InitializeComponent")
			?? throw new InvalidOperationException("InitializeComponent was not found.");
		var className = method.Ancestors().OfType<VbSyntax.ClassBlockSyntax>().First().BlockStatement.Identifier.ValueText;
		SetBaseComponentClassName(className);
		var form = CreateRoot(className);
		foreach (var statement in method.Statements)
			if (!ExecuteLayoutCall(statement)) ExecuteVisualBasic(statement);
		Finish();
	}

	void Execute(StatementSyntax statement)
	{
		if (statement is LocalDeclarationStatementSyntax local) {
			// Only values the loader can build are kept (TreeNodes and the like). A local it cannot - the
			// ComponentResourceManager every resource-using form declares, built from typeof(Form1) -
			// must never abort the load: resources are handled separately through ApplyResources.
			foreach (var variable in local.Declaration.Variables)
				if (variable.Initializer != null && TryEvaluateLocal(() => Evaluate(variable.Initializer.Value)) is { } value)
					locals[variable.Identifier.ValueText] = value;
			return;
		}
		if (statement is not ExpressionStatementSyntax expression) return;
		if (expression.Expression is AssignmentExpressionSyntax assignment) {
			var target = StripThis(assignment.Left.ToString());
			if (!target.Contains('.') && Creation(assignment.Right) is { } creation) {
				var type = ResolveType(creation.Type.ToString());
				if (type != null && typeof(IComponent).IsAssignableFrom(type)) {
					CreateComponent(type, target);
					return;
				}
				if (type == null) NoteMissing(target, creation.Type.ToString());
			}
			var separator = target.LastIndexOf('.');
			var name = separator < 0 ? target : target[(separator + 1)..];
			if (separator >= 0 && ResolveObject(target[..separator]) == null) {
				SetOnPartOfComponent(target[..separator], name, () => Evaluate(assignment.Right));
				return;
			}
			var owner = separator < 0 ? components["this"] : ResolveObject(target[..separator]);
			var property = owner == null ? null : TypeDescriptor.GetProperties(owner)[name];
			if (property != null && CanBeSet(property, owner)) {
				var value = Evaluate(assignment.Right);
				if (value != null)
					SetValue(property, owner, value);
				if (owner is IComponent component) {
					if (TryGetResourceOrigin(assignment.Right, out var origin))
						SetResourceOrigin(component, name, origin);
					else ClearResourceOrigin(component, name);
				}
			}
			return;
		}
		if (expression.Expression is InvocationExpressionSyntax invocation
			&& invocation.Expression is MemberAccessExpressionSyntax member
			&& member.Name.Identifier.ValueText == "ApplyResources") {
			var target = Evaluate(invocation.ArgumentList.Arguments[0].Expression) as IComponent;
			var key = Evaluate(invocation.ArgumentList.Arguments[1].Expression) as string;
			if (target != null && key != null) ApplyResources(target, key);
			return;
		}
		// imageList1.Images.SetKeyName(0, "a.png"): the key of an image in the stream loaded through ImageStream.
		if (expression.Expression is InvocationExpressionSyntax keyName
			&& keyName.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "SetKeyName" } keyNameMember
			&& keyName.ArgumentList.Arguments.Count == 2) {
			SetImageKeyName(Evaluate(keyNameMember.Expression), Evaluate(keyName.ArgumentList.Arguments[0].Expression), Evaluate(keyName.ArgumentList.Arguments[1].Expression));
			return;
		}
		if (expression.Expression is InvocationExpressionSyntax placement
			&& placement.Expression is MemberAccessExpressionSyntax placementMember
			&& TableLayoutPlacementMethods.Contains(placementMember.Name.Identifier.ValueText)) {
			ApplyTableLayoutPlacement(Evaluate(placementMember.Expression), placementMember.Name.Identifier.ValueText,
				placement.ArgumentList.Arguments.Select(argument => Evaluate(argument.Expression)).ToArray());
			return;
		}
		if (expression.Expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "SetChildIndex" },
			ArgumentList.Arguments: [var moved, var position] }) {
			SetChildIndex(Evaluate(moved.Expression), Evaluate(position.Expression));
			return;
		}
		if (expression.Expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax extender, ArgumentList.Arguments: [var extended, var given] }
			&& IsExtenderSetter(extender.Name.Identifier.ValueText, () => Evaluate(extender.Expression), out var provider, out var setter)) {
			SetExtenderProperty(provider, setter, Evaluate(extended.Expression), Evaluate(given.Expression));
			return;
		}
		if (expression.Expression is InvocationExpressionSyntax invocationAdd
			&& invocationAdd.Expression is MemberAccessExpressionSyntax memberAdd
			&& (memberAdd.Name.Identifier.ValueText == "Add" || memberAdd.Name.Identifier.ValueText == "AddRange")) {
			if (memberAdd.Name.Identifier.ValueText == "Add" && invocationAdd.ArgumentList.Arguments.Count == 3
				&& AddToTableLayout(ResolveCollection(memberAdd.Expression),
					invocationAdd.ArgumentList.Arguments.Select(argument => Evaluate(argument.Expression)).ToArray()))
				return;
			if (memberAdd.Name.Identifier.ValueText == "Add" && invocationAdd.ArgumentList.Arguments is [var item, var check]
				&& ResolveCollection(memberAdd.Expression) is CheckedListBox.ObjectCollection items) {
				AddChecked(items, Evaluate(item.Expression), Evaluate(check.Expression));
				return;
			}
			var added = memberAdd.Name.Identifier.ValueText == "AddRange" ? ComponentNames.AddRangeElements(invocationAdd) : [invocationAdd.ArgumentList.Arguments[0].Expression];
			AddToCollection(ResolveCollection(memberAdd.Expression), added.Select(element => Evaluate((ExpressionSyntax)element)));
		}
	}

	void ExecuteVisualBasic(VbSyntax.StatementSyntax statement)
	{
		if (statement is VbSyntax.LocalDeclarationStatementSyntax vbLocal) {
			foreach (var declarator in vbLocal.Declarators) {
				VbSyntax.ExpressionSyntax? initial = declarator.Initializer?.Value
					?? (declarator.AsClause as VbSyntax.AsNewClauseSyntax)?.NewExpression;
				if (initial != null && declarator.Names.Count == 1 && TryEvaluateLocal(() => EvaluateVisualBasic(initial)) is { } value)
					locals[declarator.Names[0].Identifier.ValueText] = value;
			}
			return;
		}
		if (statement is VbSyntax.AssignmentStatementSyntax assignment) {
			var target = StripMe(assignment.Left.ToString());
			if (!target.Contains('.') && CreationVisualBasic(assignment.Right) is { } creation) {
				var type = ResolveType(creation.Type.ToString());
				if (type != null && typeof(IComponent).IsAssignableFrom(type)) {
					CreateComponent(type, target);
					return;
				}
				if (type == null) NoteMissing(target, creation.Type.ToString());
			}
			var separator = target.LastIndexOf('.');
			var name = separator < 0 ? target : target[(separator + 1)..];
			if (separator >= 0 && ResolveObject(target[..separator]) == null) {
				SetOnPartOfComponent(target[..separator], name, () => EvaluateVisualBasic(assignment.Right));
				return;
			}
			var owner = separator < 0 ? components["this"] : ResolveObject(target[..separator]);
			var property = owner == null ? null : TypeDescriptor.GetProperties(owner)[name];
			if (property != null && CanBeSet(property, owner)) {
				var value = EvaluateVisualBasic(assignment.Right);
				if (value != null)
					SetValue(property, owner, value);
				if (owner is IComponent component) {
					if (TryGetResourceOrigin(assignment.Right, out var origin))
						SetResourceOrigin(component, name, origin);
					else ClearResourceOrigin(component, name);
				}
			}
			return;
		}
		if (statement is not VbSyntax.ExpressionStatementSyntax expression) return;
		if (expression.Expression is VbSyntax.InvocationExpressionSyntax invocation
			&& invocation.Expression is VbSyntax.MemberAccessExpressionSyntax member) {
			if (member.Name.Identifier.ValueText == "ApplyResources") {
				var target = EvaluateVisualBasic(VbArgument(invocation, 0)) as IComponent;
				var key = EvaluateVisualBasic(VbArgument(invocation, 1)) as string;
				if (target != null && key != null) ApplyResources(target, key);
				return;
			}
			if (member.Name.Identifier.ValueText == "SetKeyName" && member.Expression != null && invocation.ArgumentList?.Arguments.Count == 2) {
				SetImageKeyName(EvaluateVisualBasic(member.Expression), EvaluateVisualBasic(VbArgument(invocation, 0)), EvaluateVisualBasic(VbArgument(invocation, 1)));
				return;
			}
			if (TableLayoutPlacementMethods.Contains(member.Name.Identifier.ValueText) && member.Expression != null) {
				ApplyTableLayoutPlacement(EvaluateVisualBasic(member.Expression), member.Name.Identifier.ValueText,
					Enumerable.Range(0, invocation.ArgumentList?.Arguments.Count ?? 0).Select(index => EvaluateVisualBasic(VbArgument(invocation, index))).ToArray());
				return;
			}
			if (member.Name.Identifier.ValueText == "SetChildIndex" && invocation.ArgumentList?.Arguments.Count == 2) {
				SetChildIndex(EvaluateVisualBasic(VbArgument(invocation, 0)), EvaluateVisualBasic(VbArgument(invocation, 1)));
				return;
			}
			if (member.Expression != null && invocation.ArgumentList?.Arguments.Count == 2
				&& IsExtenderSetter(member.Name.Identifier.ValueText, () => EvaluateVisualBasic(member.Expression), out var provider, out var setter)) {
				SetExtenderProperty(provider, setter, EvaluateVisualBasic(VbArgument(invocation, 0)), EvaluateVisualBasic(VbArgument(invocation, 1)));
				return;
			}
			if (member.Name.Identifier.ValueText == "Add" && invocation.ArgumentList?.Arguments.Count == 3
				&& AddToTableLayout(ResolveCollectionVisualBasic(member.Expression),
					Enumerable.Range(0, 3).Select(index => EvaluateVisualBasic(VbArgument(invocation, index))).ToArray()))
				return;
			if (member.Name.Identifier.ValueText == "Add" && invocation.ArgumentList?.Arguments.Count == 2
				&& ResolveCollectionVisualBasic(member.Expression) is CheckedListBox.ObjectCollection items) {
				AddChecked(items, EvaluateVisualBasic(VbArgument(invocation, 0)), EvaluateVisualBasic(VbArgument(invocation, 1)));
				return;
			}
			if (member.Name.Identifier.ValueText == "Add" || member.Name.Identifier.ValueText == "AddRange") {
				var added = member.Name.Identifier.ValueText == "AddRange" ? ComponentNames.AddRangeElements(invocation) : [VbArgument(invocation, 0)];
				AddToCollection(ResolveCollectionVisualBasic(member.Expression), added.Select(element => EvaluateVisualBasic((VbSyntax.ExpressionSyntax)element)));
			}
		}
	}

	/// <summary><c>parent.Controls.SetChildIndex(control, index)</c>, the order from front to back. Bring to Front writes it, and Visual
	/// Studio does for each control of a derived form, which would else be behind the inherited ones.</summary>
	static void SetChildIndex(object? control, object? index)
	{
		if (control is Control { Parent: { } parent } child && index is int position)
			parent.Controls.SetChildIndex(child, position);
	}

	static readonly HashSet<string> TableLayoutPlacementMethods = new(StringComparer.Ordinal) {
		"SetColumn", "SetRow", "SetCellPosition", "SetColumnSpan", "SetRowSpan"
	};

	/// <summary><c>checkedListBox.Items.Add(item, true)</c>, also with a CheckState.</summary>
	static void AddChecked(CheckedListBox.ObjectCollection items, object? item, object? check)
	{
		if (item != null)
			items.Add(item, check switch { CheckState state => state, true => CheckState.Checked, _ => CheckState.Unchecked });
	}

	/// <summary><c>table.Controls.Add(control, column, row)</c>: the TableLayoutPanel overload the
	/// WinForms code generator writes for a placed child. Adding through the single-argument Add
	/// would let the control auto-flow into the next free cell instead of its authored one.</summary>
	static bool AddToTableLayout(object? collection, object?[] arguments)
	{
		if (collection is not TableLayoutControlCollection controls || arguments is not [Control control, int column, int row])
			return false;
		controls.Add(control, column, row);
		return true;
	}

	/// <summary>The table's own placement calls (<c>SetColumn/SetRow/SetCellPosition/
	/// SetColumnSpan/SetRowSpan(control, value)</c>). Anything else is left to the generic path,
	/// which ignores it, as before.</summary>
	static void ApplyTableLayoutPlacement(object? owner, string method, object?[] arguments)
	{
		if (owner is not TableLayoutPanel table)
			return;
		switch (method, arguments) {
			case ("SetColumn", [Control control, int column]): table.SetColumn(control, column); break;
			case ("SetRow", [Control control, int row]): table.SetRow(control, row); break;
			case ("SetCellPosition", [Control control, TableLayoutPanelCellPosition position]): table.SetCellPosition(control, position); break;
			case ("SetColumnSpan", [Control control, int span]): table.SetColumnSpan(control, span); break;
			case ("SetRowSpan", [Control control, int span]): table.SetRowSpan(control, span); break;
		}
	}

	/// <summary>Whether <c>owner.SetName(component, value)</c> sets a property that the owner gives to other components, as a
	/// ToolTip, an ErrorProvider or a HelpProvider does. Only a declared one is called, never just any method of a project's type.</summary>
	static bool IsExtenderSetter(string method, Func<object?> owner, [NotNullWhen(true)] out IExtenderProvider? provider, [NotNullWhen(true)] out MethodInfo? setter)
	{
		provider = null;
		setter = null;
		if (!method.StartsWith("Set", StringComparison.Ordinal) || owner() is not IExtenderProvider candidate
			|| !candidate.GetType().GetCustomAttributes<ProvidePropertyAttribute>(true).Any(provided => provided.PropertyName == method[3..]))
			return false;
		provider = candidate;
		setter = candidate.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
			.FirstOrDefault(item => item.Name == method && item.GetParameters().Length == 2);
		return setter != null;
	}

	static void SetExtenderProperty(IExtenderProvider provider, MethodInfo setter, object? component, object? value)
	{
		// A value the loader cannot read leaves the property as it is.
		if (component == null || value == null) return;
		try {
			setter.Invoke(provider, [component, ConvertValue(value, setter.GetParameters()[1].ParameterType)]);
		} catch (Exception exception) when (exception is TargetInvocationException or ArgumentException or InvalidCastException or FormatException or OverflowException) {
			Console.Error.WriteLine($"design-host: {provider.GetType().FullName}.{setter.Name} failed: {(exception.InnerException ?? exception).Message}");
		}
	}

	void LoadResources()
	{
		foreach (var file in snapshot.Files.Where(item => item.Kind.Equals("Resource", StringComparison.OrdinalIgnoreCase) && !String.IsNullOrEmpty(item.Base64))) {
			try {
				using var stream = new MemoryStream(Convert.FromBase64String(file.Base64));
				var document = XDocument.Load(stream);
				foreach (var data in document.Root?.Elements("data") ?? []) {
					// A .resx can contain obsolete or framework-specific entries beside resources the
					// current document actually uses. One malformed image must not hide every valid
					// entry after it, or an otherwise editable resource property loses its capability.
					try {
						var name = (string?)data.Attribute("name");
						if (name != null && ReadResource(data) is { } value)
							resources[name] = new ResourceValue(value, file.FileName);
					} catch {
						// Invalid/unsupported individual resource: retain all independently valid entries.
					}
				}
				LoadBinaryObjects(file.FileName, document);
			} catch { }
		}
	}

	/// <summary>The image or icon of a .resx entry, or its text.</summary>
	static object? ReadResource(XElement data)
	{
		if (data.Element("value")?.Value is not { } value) return null;
		var mimeType = (string?)data.Attribute("mimetype") ?? "";
		var typeName = (string?)data.Attribute("type") ?? "";
		var isIcon = typeName.Contains("Icon", StringComparison.OrdinalIgnoreCase);
		if (!mimeType.Contains("base64", StringComparison.OrdinalIgnoreCase)
			|| !isIcon && !typeName.Contains("Image", StringComparison.OrdinalIgnoreCase) && !typeName.Contains("Bitmap", StringComparison.OrdinalIgnoreCase))
			return value;
		var stream = new MemoryStream(Convert.FromBase64String(value));
		return isIcon ? new Icon(stream) : Image.FromStream(stream);
	}

	/// <summary>Applies <c>Images.SetKeyName(index, key)</c>. Under the designer the <c>Images</c> property the source names is the
	/// ImageListDesigner's shadow collection (a non-public type that forwards to the real list), so the call goes through reflection.</summary>
	static void SetImageKeyName(object? images, object? index, object? key)
	{
		if (images == null || index is not int position || key is not string name || position < 0)
			return;
		// A backend whose image collection has no SetKeyName cannot name images at all: say so in the host log
		// rather than drop every key silently (and without failing the whole load over it).
		var method = images.GetType().GetMethod("SetKeyName", [typeof(int), typeof(string)]);
		if (method == null) {
			Console.Error.WriteLine("design-host: the image collection " + images.GetType().FullName + " has no SetKeyName(int, string); image keys are not loaded.");
			return;
		}
		try {
			method.Invoke(images, [position, name]);
		} catch (System.Reflection.TargetInvocationException) {
			// An index past the loaded images: the designer ignores such a name, as does WinForms at run time.
		}
	}

	const string BinaryObjectMimeType = "application/x-microsoft.net.object.binary.base64";

	/// <summary>Reads the .resx entries stored as binary-formatted objects (an ImageList's <c>ImageStream</c>) through the same
	/// <c>ResXResourceReader</c> WinForms uses, one entry at a time so an unsupported one cannot hide the rest.</summary>
	void LoadBinaryObjects(string fileName, XDocument document)
	{
		if (!document.Root?.Elements("data").Any(data => (string?)data.Attribute("mimetype") == BinaryObjectMimeType) ?? true)
			return;
		var binaryNames = document.Root?.Elements("data")
			.Where(data => (string?)data.Attribute("mimetype") == BinaryObjectMimeType)
			.Select(data => (string?)data.Attribute("name")).Where(name => name != null).ToHashSet(StringComparer.Ordinal) ?? [];
		// ResXResourceReader insists on the standard resheaders; a hand-made .resx may omit them, so supply them.
		if (document.Root != null && !document.Root.Elements("resheader").Any()) {
			const string assembly = "System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
			document.Root.AddFirst(
				new XElement("resheader", new XAttribute("name", "resmimetype"), new XElement("value", "text/microsoft-resx")),
				new XElement("resheader", new XAttribute("name", "version"), new XElement("value", "2.0")),
				new XElement("resheader", new XAttribute("name", "reader"), new XElement("value", "System.Resources.ResXResourceReader, " + assembly)),
				new XElement("resheader", new XAttribute("name", "writer"), new XElement("value", "System.Resources.ResXResourceWriter, " + assembly)));
		}
		using var reader = System.Resources.ResXResourceReader.FromFileContents(document.ToString());
		reader.UseResXDataNodes = true;
		foreach (System.Collections.DictionaryEntry entry in reader) {
			try {
				if (entry.Key is not string name || !binaryNames.Contains(name) || entry.Value is not System.Resources.ResXDataNode node)
					continue;
				if (node.GetValue((System.ComponentModel.Design.ITypeResolutionService?)null) is { } value)
					resources[name] = new ResourceValue(value, fileName);
			} catch {
				// An unsupported or malformed binary entry: the entries beside it still load.
			}
		}
	}

	/// <summary>In the order of the names, as the ComponentResourceManager does: Size comes before SplitterDistance, which must fit in it.</summary>
	void ApplyResources(IComponent component, string key)
	{
		foreach (var property in TypeDescriptor.GetProperties(component).Cast<PropertyDescriptor>().OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)) {
			if (property.IsReadOnly || !resources.TryGetValue(key + "." + property.Name, out var resource)) continue;
			localized[(component, property.Name)] = resource.FileName;
			try {
				if (property.PropertyType.IsInstanceOfType(resource.Value)) property.SetValue(component, resource.Value);
				else if (resource.Value is string text && property.Converter.CanConvertFrom(typeof(string))) property.SetValue(component, property.Converter.ConvertFromInvariantString(text));
				else continue;
				SetResourceOrigin(component, property.Name, new ResourceOrigin(resource.FileName, key + "." + property.Name));
			} catch { }
		}
	}

	void SetResourceOrigin(IComponent component, string propertyName, ResourceOrigin origin)
	{
		if (!resourceOrigins.TryGetValue(component, out var properties))
			resourceOrigins[component] = properties = new Dictionary<string, ResourceOrigin>(StringComparer.Ordinal);
		properties[propertyName] = origin;
	}

	public bool IsLocalized(IComponent component, string propertyName, out string fileName)
	{
		fileName = localized.GetValueOrDefault((component, propertyName), "");
		return localized.ContainsKey((component, propertyName));
	}

	public void ClearResourceOrigin(IComponent component, string propertyName)
	{
		localized.Remove((component, propertyName));
		if (resourceOrigins.TryGetValue(component, out var properties))
			properties.Remove(propertyName);
	}

	public bool TryGetResourceOrigin(IComponent component, string propertyName, out string fileName, out string key)
	{
		if (resourceOrigins.TryGetValue(component, out var properties)
			&& properties.TryGetValue(propertyName, out var origin)) {
			fileName = origin.FileName;
			key = origin.Key;
			return true;
		}
		fileName = key = "";
		return false;
	}

	bool TryGetResourceOrigin(ExpressionSyntax expression, out ResourceOrigin origin)
	{
		if (TryGetProjectValue(expression, out var given)) {
			origin = new ResourceOrigin(given.FileName, expression.ToString());
			return true;
		}
		if (expression is CastExpressionSyntax cast)
			return TryGetResourceOrigin(cast.Expression, out origin);
		// Visual Studio writes ((Type)(resources.GetObject("key"))).
		if (expression is ParenthesizedExpressionSyntax parenthesized)
			return TryGetResourceOrigin(parenthesized.Expression, out origin);
		if (expression is InvocationExpressionSyntax invocation
			&& invocation.Expression is MemberAccessExpressionSyntax member
			&& member.Name.Identifier.ValueText == "GetObject"
			&& invocation.ArgumentList.Arguments.Count == 1
			&& Evaluate(invocation.ArgumentList.Arguments[0].Expression) is string key
			&& resources.TryGetValue(key, out var resource)) {
			origin = new ResourceOrigin(resource.FileName, key);
			return true;
		}
		origin = null!;
		return false;
	}

	bool TryGetResourceOrigin(VbSyntax.ExpressionSyntax expression, out ResourceOrigin origin)
	{
		if (TryGetProjectValue(expression, out var given)) {
			origin = new ResourceOrigin(given.FileName, expression.ToString());
			return true;
		}
		if (expression is VbSyntax.CastExpressionSyntax cast)
			return TryGetResourceOrigin(cast.Expression, out origin);
		if (expression is VbSyntax.ParenthesizedExpressionSyntax parenthesized)
			return TryGetResourceOrigin(parenthesized.Expression, out origin);
		if (expression is VbSyntax.InvocationExpressionSyntax invocation
			&& invocation.Expression is VbSyntax.MemberAccessExpressionSyntax member
			&& member.Name.Identifier.ValueText == "GetObject"
			&& invocation.ArgumentList.Arguments.Count == 1
			&& EvaluateVisualBasic(VbArgument(invocation, 0)) is string key
			&& resources.TryGetValue(key, out var resource)) {
			origin = new ResourceOrigin(resource.FileName, key);
			return true;
		}
		origin = null!;
		return false;
	}

	object? Evaluate(ExpressionSyntax expression) => expression switch {
		LiteralExpressionSyntax literal => literal.Token.Value,
		IdentifierNameSyntax identifier => ResolveObject(identifier.Identifier.ValueText),
		ThisExpressionSyntax => components["this"],
		MemberAccessExpressionSyntax access when access.Expression is ThisExpressionSyntax => ResolveObject(access.Name.Identifier.ValueText),
		MemberAccessExpressionSyntax access => TryGetProjectValue(access, out var given) ? given.Value : EvaluateMember(access),
		ObjectCreationExpressionSyntax creation => CreateValue(creation),
		CastExpressionSyntax cast => Cast(Evaluate(cast.Expression), cast.Type.ToString()),
		BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.BitwiseOrExpression) || binary.IsKind(SyntaxKind.AddExpression)
			=> Combine(Evaluate(binary.Left), Evaluate(binary.Right)),
		ParenthesizedExpressionSyntax parenthesized => Evaluate(parenthesized.Expression),
		TypeOfExpressionSyntax typeOf => ResolveType(typeOf.Type.ToString()),
		// "new string[] { ... }" (TextBox.Lines); other element types are not designer values here.
		ArrayCreationExpressionSyntax { Type.ElementType: PredefinedTypeSyntax { Keyword.ValueText: "string" } or IdentifierNameSyntax { Identifier.ValueText: "String" } or QualifiedNameSyntax { Right.Identifier.ValueText: "String" } } array
			=> array.Initializer?.Expressions.Select(item => Evaluate(item) as string ?? "").ToArray() ?? Array.Empty<string>(),
		// Any other element type that resolves (new TreeNode[] { ... } nested in a TreeNode constructor).
		ArrayCreationExpressionSyntax { Initializer: { } initializer } array when ResolveType(array.Type.ElementType.ToString()) is { } elementType
			=> TypedArray(elementType, initializer.Expressions.Select(Evaluate).ToList()),
		InvocationExpressionSyntax invocation when invocation.Expression is MemberAccessExpressionSyntax member
			&& member.Name.Identifier.ValueText == "GetObject" && invocation.ArgumentList.Arguments.Count == 1
			=> Evaluate(invocation.ArgumentList.Arguments[0].Expression) is string key && resources.TryGetValue(key, out var resource) ? resource.Value : null,
		// Visual Studio puts a long text, or one with line breaks, into the .resx of any form.
		InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetString" }, ArgumentList.Arguments: [var name] }
			=> Evaluate(name.Expression) is string key ? ResourceText(key) : null,
		// Color.FromArgb(a, r, g, b) / (r, g, b) - how the designer writes a non-named colour.
		InvocationExpressionSyntax invocation when invocation.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "FromArgb" } fromArgb
			&& IsColorType(fromArgb.Expression.ToString())
			=> FromArgb(invocation.ArgumentList.Arguments.Select(argument => Evaluate(argument.Expression)).ToArray()),
		InvocationExpressionSyntax invocation when invocation.Expression is IdentifierNameSyntax identifier
			&& identifier.Identifier.ValueText == "nameof" && invocation.ArgumentList.Arguments.Count == 1
			=> NameOf(invocation.ArgumentList.Arguments[0].Expression),
		PrefixUnaryExpressionSyntax unary when unary.IsKind(SyntaxKind.UnaryMinusExpression) => Negate(Evaluate(unary.Operand)),
		_ => null
	};

	object? EvaluateVisualBasic(VbSyntax.ExpressionSyntax expression) => expression switch {
		VbSyntax.LiteralExpressionSyntax literal => literal.Token.Value,
		VbSyntax.IdentifierNameSyntax identifier => ResolveObject(identifier.Identifier.ValueText) ?? VisualBasicCharacters(identifier),
		VbSyntax.MeExpressionSyntax => components["this"],
		VbSyntax.MemberAccessExpressionSyntax access when access.Expression is VbSyntax.MeExpressionSyntax => ResolveObject(access.Name.Identifier.ValueText),
		VbSyntax.MemberAccessExpressionSyntax access => TryGetProjectValue(access, out var given) ? given.Value : VisualBasicCharacters(access) ?? EvaluateMemberVisualBasic(access),
		VbSyntax.ObjectCreationExpressionSyntax creation => CreateValueVisualBasic(creation),
		// CType, DirectCast and TryCast.
		VbSyntax.CastExpressionSyntax cast => Cast(EvaluateVisualBasic(cast.Expression), cast.Type.ToString()),
		VbSyntax.BinaryExpressionSyntax binary when binary.IsKind(Vb.SyntaxKind.OrExpression) || binary.IsKind(Vb.SyntaxKind.ConcatenateExpression) || binary.IsKind(Vb.SyntaxKind.AddExpression)
			=> Combine(EvaluateVisualBasic(binary.Left), EvaluateVisualBasic(binary.Right)),
		VbSyntax.ParenthesizedExpressionSyntax parenthesized => EvaluateVisualBasic(parenthesized.Expression),
		VbSyntax.ArrayCreationExpressionSyntax array when array.Type.ToString() is "String" or "System.String"
			=> array.Initializer?.Initializers.Select(item => EvaluateVisualBasic(item) as string ?? "").ToArray() ?? Array.Empty<string>(),
		VbSyntax.ArrayCreationExpressionSyntax { Initializer: { } vbInitializer } vbArray when ResolveType(vbArray.Type.ToString()) is { } vbElementType
			=> TypedArray(vbElementType, vbInitializer.Initializers.Select(EvaluateVisualBasic).ToList()),
		VbSyntax.GetTypeExpressionSyntax getType => ResolveType(getType.Type.ToString()),
		VbSyntax.InvocationExpressionSyntax invocation when invocation.Expression is VbSyntax.MemberAccessExpressionSyntax member
			&& member.Name.Identifier.ValueText == "GetObject" && invocation.ArgumentList.Arguments.Count == 1
			=> EvaluateVisualBasic(VbArgument(invocation, 0)) is string key && resources.TryGetValue(key, out var resource) ? resource.Value : null,
		VbSyntax.InvocationExpressionSyntax { Expression: VbSyntax.MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetString" }, ArgumentList.Arguments: [VbSyntax.SimpleArgumentSyntax name] }
			=> EvaluateVisualBasic(name.Expression) is string key ? ResourceText(key) : null,
		VbSyntax.InvocationExpressionSyntax invocation when invocation.Expression is VbSyntax.MemberAccessExpressionSyntax { Name.Identifier.ValueText: "FromArgb" } fromArgb
			&& fromArgb.Expression != null && IsColorType(fromArgb.Expression.ToString()) && invocation.ArgumentList != null
			&& invocation.ArgumentList.Arguments.All(argument => argument is VbSyntax.SimpleArgumentSyntax { NameColonEquals: null })
			=> FromArgb(invocation.ArgumentList.Arguments.Select(argument => EvaluateVisualBasic(((VbSyntax.SimpleArgumentSyntax)argument).Expression)).ToArray()),
		VbSyntax.InvocationExpressionSyntax invocation when invocation.Expression is VbSyntax.IdentifierNameSyntax identifier
			&& identifier.Identifier.ValueText.Equals("NameOf", StringComparison.OrdinalIgnoreCase) && invocation.ArgumentList.Arguments.Count == 1
			=> NameOfVisualBasic(VbArgument(invocation, 0)),
		VbSyntax.InvocationExpressionSyntax invocation => VisualBasicCharacters(invocation),
		VbSyntax.UnaryExpressionSyntax unary when unary.IsKind(Vb.SyntaxKind.UnaryMinusExpression) => Negate(EvaluateVisualBasic(unary.Operand)),
		_ => null
	};

	/// <summary>VB argument lists are typed as the base ArgumentSyntax; unwraps the first-class
	/// SimpleArgumentSyntax that carries the expression.</summary>
	static VbSyntax.ExpressionSyntax VbArgument(VbSyntax.ArgumentListSyntax list, int index)
		=> ((VbSyntax.SimpleArgumentSyntax)list.Arguments[index]).Expression;
	static VbSyntax.ExpressionSyntax VbArgument(VbSyntax.InvocationExpressionSyntax invocation, int index)
		=> VbArgument(invocation.ArgumentList, index);

	static string NameOfVisualBasic(VbSyntax.ExpressionSyntax expression) => expression switch {
		VbSyntax.IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
		VbSyntax.MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
		_ => expression.ToString().Split('.').Last()
	};

	static string NameOf(ExpressionSyntax expression) => expression switch {
		IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
		MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
		_ => expression.ToString().Split('.').Last()
	};

	// access.Expression is often a fully-qualified static type name rather than a value-producing
	// expression - e.g. "System.Drawing.FontStyle" in "System.Drawing.FontStyle.Bold". Evaluate()
	// cannot resolve that on its own: it only recognizes a MemberAccessExpressionSyntax chain as a
	// type once it bottoms out at an owner that is already a Type, but each intermediate segment
	// ("System", "System.Drawing") is not itself a type name and evaluates to null, so the whole
	// chain silently evaluates to null instead of the enum value. A null argument in an enum
	// constructor-parameter slot doesn't just fail - it makes Activator.CreateInstance's binder
	// unable to pick between same-arity overloads that differ only in that parameter's enum type
	// (e.g. Font(string, float, FontStyle) vs Font(string, float, GraphicsUnit)), throwing
	// AmbiguousMatchException. Try the qualified name as a type first; only fall back to evaluating
	// it as a value when it isn't one (e.g. chained instance property access).
	object? EvaluateMember(MemberAccessExpressionSyntax access)
	{
		var owner = ResolveType(access.Expression.ToString()) ?? Evaluate(access.Expression);
		if (owner is Type type)
			return StaticMember(type, access.Name.Identifier.ValueText);
		return owner == null ? null : TypeDescriptor.GetProperties(owner)[access.Name.Identifier.ValueText]?.GetValue(owner);
	}

	/// <summary>An enum member, or a public static field or property: <c>SystemColors.Control</c>, <c>Color.Red</c> and
	/// <c>Cursors.Hand</c> are properties. A project's getter that throws gives no value rather than failing the load.</summary>
	static object? StaticMember(Type type, string name)
	{
		if (type.IsEnum) return Enum.Parse(type, name);
		const BindingFlags flags = BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy;
		try { return type.GetField(name, flags)?.GetValue(null) ?? type.GetProperty(name, flags)?.GetValue(null); }
		catch (TargetInvocationException) { return null; }
	}

	/// <summary>A cast to a number or an enum converts, as <c>((byte)(0))</c> picks Font's constructor; any other cast keeps the value.</summary>
	object? Cast(object? value, string typeName)
	{
		if (value is not (IConvertible and not string) || ResolveType(typeName) is not { } type || !type.IsPrimitive && !type.IsEnum && type != typeof(decimal))
			return value;
		try { return ConvertValue(value, type); }
		catch (Exception e) when (e is OverflowException or InvalidCastException or ArgumentException) { return value; }
	}

	/// <summary>The "new" of a component. Older Visual Studio versions write <c>((ColumnHeader)(new ColumnHeader()))</c>.</summary>
	static ObjectCreationExpressionSyntax? Creation(ExpressionSyntax expression) => expression switch {
		ObjectCreationExpressionSyntax creation => creation,
		ParenthesizedExpressionSyntax inner => Creation(inner.Expression),
		CastExpressionSyntax cast => Creation(cast.Expression),
		_ => null
	};

	static VbSyntax.ObjectCreationExpressionSyntax? CreationVisualBasic(VbSyntax.ExpressionSyntax expression) => expression switch {
		VbSyntax.ObjectCreationExpressionSyntax creation => creation,
		VbSyntax.ParenthesizedExpressionSyntax inner => CreationVisualBasic(inner.Expression),
		VbSyntax.CastExpressionSyntax cast => CreationVisualBasic(cast.Expression),
		_ => null
	};

	/// <summary>A constant such as vbCrLf or ControlChars.Tab, or a call of ChrW or Chr, with or without the names before it: these stand
	/// in a text with a line break. Null for anything else.</summary>
	object? VisualBasicCharacters(VbSyntax.ExpressionSyntax expression)
	{
		var name = expression is VbSyntax.InvocationExpressionSyntax call ? call.Expression : expression;
		if (name is VbSyntax.MemberAccessExpressionSyntax access
			? access.Expression?.ToString().Split('.').Last().ToLowerInvariant() is not ("visualbasic" or "constants" or "controlchars" or "strings")
			: name is not VbSyntax.IdentifierNameSyntax) return null;
		var text = name.ToString().Split('.').Last().ToLowerInvariant();
		if (expression is VbSyntax.InvocationExpressionSyntax invocation)
			return text is "chrw" or "chr" && invocation.ArgumentList?.Arguments is [VbSyntax.SimpleArgumentSyntax code] && EvaluateVisualBasic(code.Expression) is int number && number is >= 0 and < 65536
				&& (text == "chrw" || number < 128) ? (char)number : null;
		return (name is VbSyntax.MemberAccessExpressionSyntax && !text.StartsWith("vb", StringComparison.Ordinal) ? "vb" + text : text) switch {
			"vbcrlf" or "vbnewline" => "\r\n",
			"vbcr" => "\r",
			"vblf" => "\n",
			"vbtab" => "\t",
			"vbquote" => "\"",
			_ => null
		};
	}

	/// <summary>Combined flags (<c>Top | Left</c>), or a long string that was split over lines.</summary>
	static object? Combine(object? left, object? right) => (left, right) switch {
		(string or char, string or char) => left.ToString() + right,
		(Enum first, Enum second) => Enum.ToObject(first.GetType(), Convert.ToInt64(first, CultureInfo.InvariantCulture) | Convert.ToInt64(second, CultureInfo.InvariantCulture)),
		_ => null
	};

	object? EvaluateMemberVisualBasic(VbSyntax.MemberAccessExpressionSyntax access)
	{
		var owner = ResolveType(access.Expression.ToString()) ?? EvaluateVisualBasic(access.Expression);
		if (owner is Type type)
			return StaticMember(type, access.Name.Identifier.ValueText);
		return owner == null ? null : TypeDescriptor.GetProperties(owner)[access.Name.Identifier.ValueText]?.GetValue(owner);
	}

	/// <summary>Resolves the left-hand side of an Add/AddRange call - "menuStrip1.Items",
	/// "this.Controls", or a bare "Controls" (root-level statements the generator emits without a
	/// "this."/"Me." prefix, e.g. plain "Controls.Add(statusStrip1);") - as the actual mutable
	/// collection object via property access. Evaluate() cannot be reused directly here: its
	/// ThisExpressionSyntax shortcut treats "this.Foo" as "the sited component named Foo" (the
	/// common case, e.g. this.button1), which is the wrong lookup for a property access like
	/// this.Controls/this.Items.</summary>
	object? ResolveCollection(ExpressionSyntax expression)
	{
		if (expression is IdentifierNameSyntax identifier)
			return TypeDescriptor.GetProperties(components["this"])[identifier.Identifier.ValueText]?.GetValue(components["this"]);
		if (expression is not MemberAccessExpressionSyntax member) return null;
		var owner = member.Expression is ThisExpressionSyntax ? components.GetValueOrDefault("this") : Evaluate(member.Expression);
		return owner == null ? null : TypeDescriptor.GetProperties(owner)[member.Name.Identifier.ValueText]?.GetValue(owner);
	}

	object? ResolveCollectionVisualBasic(VbSyntax.ExpressionSyntax expression)
	{
		if (expression is VbSyntax.IdentifierNameSyntax identifier)
			return TypeDescriptor.GetProperties(components["this"])[identifier.Identifier.ValueText]?.GetValue(components["this"]);
		if (expression is not VbSyntax.MemberAccessExpressionSyntax member) return null;
		var owner = member.Expression is VbSyntax.MeExpressionSyntax ? components.GetValueOrDefault("this") : EvaluateVisualBasic(member.Expression);
		return owner == null ? null : TypeDescriptor.GetProperties(owner)[member.Name.Identifier.ValueText]?.GetValue(owner);
	}

	/// <summary>Adds each evaluated argument to a resolved collection property via reflection, so
	/// this works uniformly for Control.ControlCollection.Add(Control) and
	/// ToolStripItemCollection.Add(ToolStripItem)/DropDownItems alike. AddRange(new T[] { a, b, c })
	/// is unwrapped to its array-initializer elements and each is added individually - neither
	/// WinForms collection type implements a single AddRange(IEnumerable) overload that reflection
	/// could call directly, and both Control.Controls.AddRange and ToolStripItemCollection.AddRange
	/// only accept a strongly-typed array, not IEnumerable, so a generic reflective call would need
	/// to materialize that array anyway.</summary>
	void AddToCollection(object? collection, IEnumerable<object?> values)
	{
		if (collection == null) return;
		// GetMethod("Add", flags) throws AmbiguousMatchException whenever the collection type has
		// more than one public single-parameter Add overload (e.g.
		// TableLayoutColumnStyleCollection.Add(ColumnStyle) alongside its IList.Add(object)
		// explicit-interface implementation) - pick the candidate whose parameter type actually
		// matches each value instead of asking reflection to name-resolve a single method.
		var addMethods = collection.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
			.Where(m => m.Name == "Add" && m.GetParameters().Length == 1).ToArray();
		if (addMethods.Length == 0) return;
		foreach (var value in values) {
			if (value == null) continue;
			var method = addMethods.FirstOrDefault(m => m.GetParameters()[0].ParameterType.IsInstanceOfType(value)) ?? addMethods[0];
			try { method.Invoke(collection, [value]); } catch { }
		}
	}

	/// <summary>An array of <paramref name="elementType"/>; values that are no instances of it and no numbers that fit
	/// (unresolved expressions) are skipped rather than failing the whole load.</summary>
	static Array TypedArray(Type elementType, List<object?> values)
	{
		var kept = values.Select(value => Number(value, elementType)).Where(elementType.IsInstanceOfType).ToList();
		var array = Array.CreateInstance(elementType, kept.Count);
		for (var i = 0; i < kept.Count; i++)
			array.SetValue(kept[i], i);
		return array;
	}

	/// <summary>A number in another type, where the language converts it silently: -2147483648 is a Long in Visual Basic, also in an
	/// array of Integer, such as that of a negative Decimal.</summary>
	static object? Number(object? value, Type type)
	{
		if (value is null or Enum or bool or char || !value.GetType().IsPrimitive || !type.IsPrimitive) return value;
		try { return Convert.ChangeType(value, type, CultureInfo.InvariantCulture); }
		catch (Exception e) when (e is OverflowException or InvalidCastException) { return value; }
	}

	static bool IsColorType(string name) => StripGlobal(name) is "Color" or "System.Drawing.Color";

	static string StripGlobal(string name) => name.Replace("global::", "", StringComparison.Ordinal).Replace("Global.", "", StringComparison.Ordinal);

	static object? FromArgb(object?[] values)
	{
		if (values.Any(value => value is not int)) return null;
		var ints = values.Cast<int>().ToArray();
		return ints.Length switch {
			4 => System.Drawing.Color.FromArgb(ints[0], ints[1], ints[2], ints[3]),
			3 => System.Drawing.Color.FromArgb(ints[0], ints[1], ints[2]),
			1 => System.Drawing.Color.FromArgb(ints[0]),
			_ => null
		};
	}

	/// <summary>A local's initializer value, or null when it cannot be built (the exception is
	/// swallowed on purpose: an unevaluable local is skipped, not a load failure).</summary>
	static object? TryEvaluateLocal(Func<object?> evaluate)
	{
		try { return evaluate(); }
		catch (Exception) { return null; }
	}

	object? CreateValue(ObjectCreationExpressionSyntax creation)
	{
		var type = ResolveType(creation.Type.ToString());
		if (type == null) return null;
		var args = creation.ArgumentList?.Arguments.Select(a => Evaluate(a.Expression)).ToArray() ?? [];
		var instance = CreateInstance(type, args);
		// Object initializer ("new TreeNode("Leaf") { Name = "Node1" }"): simple property assignments.
		if (instance != null && creation.Initializer is { } initializer)
			foreach (var assignment in initializer.Expressions.OfType<AssignmentExpressionSyntax>())
				if (assignment.Left is IdentifierNameSyntax member)
					SetInitializedProperty(instance, member.Identifier.ValueText, Evaluate(assignment.Right));
		return instance;
	}

	static void SetInitializedProperty(object instance, string name, object? value)
	{
		var property = TypeDescriptor.GetProperties(instance)[name];
		if (property != null && !property.IsReadOnly && value != null)
			try { property.SetValue(instance, ConvertValue(value, property.PropertyType)); } catch { }
	}

	object? CreateValueVisualBasic(VbSyntax.ObjectCreationExpressionSyntax creation)
	{
		var type = ResolveType(creation.Type.ToString());
		if (type == null) return null;
		var args = creation.ArgumentList?.Arguments.Select(a => EvaluateVisualBasic(((VbSyntax.SimpleArgumentSyntax)a).Expression)).ToArray() ?? [];
		var instance = CreateInstance(type, args);
		// "New TreeNode("Leaf") With {.Name = "Node1"}".
		if (instance != null && creation.Initializer is VbSyntax.ObjectMemberInitializerSyntax initializer)
			foreach (var field in initializer.Initializers.OfType<VbSyntax.NamedFieldInitializerSyntax>())
				SetInitializedProperty(instance, field.Name.Identifier.ValueText, EvaluateVisualBasic(field.Expression));
		return instance;
	}

	/// <summary>
	/// Activator.CreateInstance(type, args) picks an overload by exact/coercible argument Type
	/// identity, which breaks when the host process has two independently loaded assemblies each
	/// defining a type with the same full name (the duplicate-System.Drawing-facade hazard;
	/// ProGPU.Wpf.Sdk.targets' _ProGpuWpfSdkRemoveNetCoreSystemDrawingFacade documents the identical
	/// problem elsewhere in this codebase): a resolved enum value's Type may not be reference-equal
	/// to the target constructor parameter's Type even though both are "the same" enum by name -
	/// e.g. resolving System.Drawing.FontStyle.Bold can hand back a FontStyle from a different
	/// loaded System.Drawing than the one Font's own constructor parameter expects, throwing
	/// MissingMethodException. Pick the constructor ourselves - matching each parameter by simple
	/// type name once exact instance matching fails - and convert every argument to that
	/// constructor's own parameter type via ConvertValue (Enum.ToObject converts across
	/// distinct-but-same-named enum Types through their shared underlying integral value).
	/// </summary>
	static object? CreateInstance(Type type, object?[] args)
	{
		var ctor = FindConstructor(type, args);
		if (ctor != null) return Invoke(ctor, args);

		// System.Drawing.Font's well-known 3-arg convenience overload - new Font(familyName,
		// emSize, style), exactly what VS/OpenDevelop's own designer-generated code and
		// hand-written .Designer.cs files commonly emit for a non-default font - is implemented by
		// real System.Drawing.Common as the 4-arg form with GraphicsUnit.Point. The portable
		// reimplementation this host runs against when the project resolves to LibreWinForms
		// (ProGPU.System.Drawing.Common) does not ship that convenience overload at all, only the
		// explicit-unit ones, so widen once with that same default unit before giving up - the GDI+
		// GraphicsUnit enum's values (World=0 ... Point=3) are stable and documented, so this does
		// not depend on which assembly's copy of the enum type is loaded.
		if (type.FullName == "System.Drawing.Font" && args.Length == 3) {
			var widerCtor = type.GetConstructors().FirstOrDefault(c => {
				var parameters = c.GetParameters();
				return parameters.Length == 4 && parameters[3].ParameterType.Name == "GraphicsUnit";
			});
			if (widerCtor != null) {
				var unit = Enum.ToObject(widerCtor.GetParameters()[3].ParameterType, 3); // GraphicsUnit.Point
				return Invoke(widerCtor, [.. args, unit]);
			}
		}
		return Activator.CreateInstance(type, args);
	}

	static ConstructorInfo? FindConstructor(Type type, object?[] args) =>
		type.GetConstructors().Where(c => c.GetParameters().Length == args.Length)
			.FirstOrDefault(c => c.GetParameters().Select((p, i) => (p, i)).All(pair =>
				args[pair.i] == null || pair.p.ParameterType.IsInstanceOfType(args[pair.i])
					|| pair.p.ParameterType.Name == args[pair.i]!.GetType().Name));

	static object Invoke(ConstructorInfo ctor, object?[] args)
	{
		var parameters = ctor.GetParameters();
		var converted = new object?[args.Length];
		for (var i = 0; i < args.Length; i++)
			converted[i] = args[i] == null ? null : ConvertValue(args[i]!, parameters[i].ParameterType);
		return ctor.Invoke(converted);
	}

	object? ResolveObject(string name) => components.TryGetValue(StripMe(name), out var component) ? component
		: locals.TryGetValue(name, out var local) ? local : (object?)ResolvePanel(name) ?? ResolveType(name);

	/// <summary><c>button1.FlatAppearance.BorderSize = 0</c>: sets a property of an object that a component, or the form itself, has. A
	/// value that such an object refuses leaves it as it is; the form opens all the same.</summary>
	void SetOnPartOfComponent(string path, string name, Func<object?> evaluate)
	{
		try {
			var parts = path.Split('.');
			object? owner = components.TryGetValue(parts[0], out var component) ? component : locals.GetValueOrDefault(parts[0]);
			var rest = owner == null ? parts : parts.Skip(1);
			owner ??= components["this"];
			foreach (var part in rest)
				owner = owner == null ? null : TypeDescriptor.GetProperties(owner)[part]?.GetValue(owner);
			if (owner != null && TypeDescriptor.GetProperties(owner)[name] is { IsReadOnly: false } property && evaluate() is { } given)
				property.SetValue(owner, ConvertValue(given, property.PropertyType));
		} catch (Exception exception) {
			Console.Error.WriteLine($"design-host: {path}.{name} is not loaded: {(exception.InnerException ?? exception).Message}");
		}
	}

	/// <summary>The panel that a path such as "splitContainer1.Panel1" names.</summary>
	Control? ResolvePanel(string path)
	{
		var parts = path.Split('.');
		if (parts.Length < 2 || !components.TryGetValue(parts[0], out var found)) return null;
		object? value = found;
		foreach (var part in parts.Skip(1))
			value = value is Control owner ? TypeDescriptor.GetProperties(owner)[part]?.GetValue(owner) : null;
		return value as Control;
	}

	internal Type? ResolveType(string name)
	{
		name = name.Replace("global::", "", StringComparison.Ordinal);
		if (IsVisualBasic && name.StartsWith("Global.", StringComparison.Ordinal)) name = name["Global.".Length..];
		if (typeAliases.TryGetValue(name, out var alias)) return alias;
		var fullName = name.Contains('.') ? name : "System.Windows.Forms." + name;
		return projectTypeResolver(fullName) ?? AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(fullName, false)).FirstOrDefault(t => t != null)
			?? ResolveNestedType(name);
	}

	/// <summary>Source separates a nested type with a dot too: <c>System.Environment.SpecialFolder</c>.</summary>
	Type? ResolveNestedType(string name)
	{
		var separator = name.LastIndexOf('.');
		if (separator < 0 || StripMe(name).Length != name.Length || !name.AsSpan(0, separator).Contains('.')) return null;
		return ResolveType(name[..separator])?.GetNestedType(name[(separator + 1)..], BindingFlags.Public);
	}

	static readonly Dictionary<string, Type> typeAliases = new(StringComparer.Ordinal) {
		["byte"] = typeof(byte), ["Byte"] = typeof(byte), ["short"] = typeof(short), ["Short"] = typeof(short),
		["int"] = typeof(int), ["Integer"] = typeof(int), ["long"] = typeof(long), ["Long"] = typeof(long),
		["float"] = typeof(float), ["Single"] = typeof(float), ["double"] = typeof(double), ["Double"] = typeof(double),
		["decimal"] = typeof(decimal), ["Decimal"] = typeof(decimal), ["char"] = typeof(char), ["Char"] = typeof(char),
		["Environment"] = typeof(Environment),
		["Form"] = typeof(Form), ["Button"] = typeof(Button), ["Label"] = typeof(Label),
		["Panel"] = typeof(Panel), ["TextBox"] = typeof(TextBox),
		["System.Drawing.Point"] = typeof(System.Drawing.Point), ["Point"] = typeof(System.Drawing.Point),
		["System.Drawing.Size"] = typeof(System.Drawing.Size), ["Size"] = typeof(System.Drawing.Size),
		["System.Drawing.SizeF"] = typeof(System.Drawing.SizeF), ["SizeF"] = typeof(System.Drawing.SizeF),
		["System.Drawing.Font"] = typeof(System.Drawing.Font), ["Font"] = typeof(System.Drawing.Font),
		["System.Windows.Forms.Padding"] = typeof(System.Windows.Forms.Padding), ["Padding"] = typeof(System.Windows.Forms.Padding)
	};

	// Enum.ToObject(Type, object) only accepts the underlying integral primitive (Int32, Byte, ...);
	// a boxed value that is itself an Enum of a different (but same-named) Type - the
	// duplicate-System.Drawing-facade hazard described on CreateInstance - is not one of those
	// primitives and throws ArgumentException, even though converting it is exactly the point.
	// Unwrap through its underlying integral value first so cross-assembly enum-to-enum conversion
	// works the same as int-to-enum.
	static object? ConvertValue(object value, Type target) => target.IsInstanceOfType(value) ? value
		: target.IsEnum ? Enum.ToObject(target, value is Enum enumValue ? Convert.ToInt64(enumValue, CultureInfo.InvariantCulture) : value)
		: target == typeof(System.Drawing.SizeF) && value is System.Drawing.Size size ? (System.Drawing.SizeF)size
		: target == typeof(System.Drawing.PointF) && value is System.Drawing.Point point ? (System.Drawing.PointF)point
		: Convert.ChangeType(value, target, CultureInfo.InvariantCulture);

	/// <summary>The smallest numbers have a positive part that fits only in an unsigned type: 2147483648 is a uint in C#. It is in the
	/// code of every negative Decimal, as of a NumericUpDown.</summary>
	static object? Negate(object? value) => value switch {
		int n => -n, uint n => n == 0x80000000 ? int.MinValue : -(long)n, long n => -n, ulong n => n == 0x8000000000000000 ? long.MinValue : value,
		float n => -n, double n => -n, decimal n => -n, _ => value
	};
	static string StripThis(string value) => value.StartsWith("this.", StringComparison.Ordinal) ? value[5..] : value;
	static string StripMe(string value) => value.StartsWith("Me.", StringComparison.Ordinal) ? value[3..]
		: value.StartsWith("this.", StringComparison.Ordinal) ? value[5..] : value;
	protected override void PerformFlush(IDesignerSerializationManager serializationManager) { }
}
