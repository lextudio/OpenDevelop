using System.ComponentModel;
using System.ComponentModel.Design;
using System.ComponentModel.Design.Serialization;
using System.Reflection;
using System.Windows.Forms;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>
/// A form whose base class is another form, of the project or of a library. The surface's root is then an object of the built base
/// class, so its constructor makes the inherited controls; the inheritance service of Windows Forms finds them in the fields and
/// gives them their names. They are shown and can be selected, but only the base form's own designer changes them.
/// </summary>
static class InheritedForm
{
	/// <summary>Creates the root component: the base form, or an empty <see cref="Form"/> with the reason in
	/// <paramref name="problem"/> when the source names a base form that cannot be created.</summary>
	public static IComponent CreateRoot(IDesignerLoaderHost host, DesignerDocumentSnapshot snapshot, bool visualBasic, string className,
		IReadOnlyList<Assembly> assemblies, out string? problem)
	{
		var source = visualBasic ? ReadVisualBasic(snapshot, className) : ReadCSharp(snapshot, className);
		var type = FindBaseForm(source, className, assemblies, out problem);
		if (type != null) {
			try {
				var root = host.CreateComponent(type, className);
				if (root is ContainerControl form)
					DesignerHostService.ScaleBaseForm(form, snapshot);
				MakeWay(host, root, source.Fields);
				return root;
			} catch (Exception exception) {
				if (host.RootComponent is { } unfinished)
					host.DestroyComponent(unfinished);
				while (exception is TargetInvocationException or TypeInitializationException && exception.InnerException is { } inner)
					exception = inner;
				problem = $"The base form {type.FullName} could not be created, so its controls are not shown: {exception.Message}";
			}
		}
		return host.CreateComponent(typeof(Form), className);
	}

	/// <summary>The inherited components that the source of the derived form can name, which are not the private ones.</summary>
	public static IEnumerable<IComponent> Accessible(IDesignerLoaderHost host)
		=> host.Container.Components.Cast<IComponent>().Where(component => Level(component) == InheritanceLevel.Inherited).ToArray();

	public static bool IsInherited(IComponent component) => Level(component) != InheritanceLevel.NotInherited;

	/// <summary>The source of the derived form cannot name it.</summary>
	public static bool IsPrivate(IComponent component) => Level(component) == InheritanceLevel.InheritedReadOnly;

	static InheritanceLevel Level(IComponent component)
		=> component.Site is INestedSite { Container: INestedContainer { Owner: { } owner } } ? Level(owner) // a panel is as its container
			: component.Site is { } site && site.GetService(typeof(IDesignerHost)) is IDesignerHost host && host.RootComponent != component
			&& site.GetService(typeof(IInheritanceService)) is IInheritanceService service
			? service.GetInheritanceAttribute(component).InheritanceLevel : InheritanceLevel.NotInherited;

	/// <summary>A private control of the base form may have the name of one of the derived form's own fields. The names on the surface
	/// are unique and the source needs its own, so the inherited control gets another one, which only the designer shows.</summary>
	static void MakeWay(IDesignerLoaderHost host, IComponent root, HashSet<string> fields)
	{
		foreach (var component in host.Container.Components.Cast<IComponent>().ToArray()) {
			if (component != root && component.Site is { Name: { } name } site && fields.Contains(name))
				site.Name = $"{name} ({root.GetType().Name})";
		}
	}

	/// <summary>What the source says about the form's class: the names of its base types with the places to look for them, and its fields.</summary>
	sealed record ClassSource(List<(string Name, List<string> Namespaces, Dictionary<string, string> Aliases)> Bases, HashSet<string> Fields);

	/// <summary>Whether two states of the sources say the same about the form's class, so that the surface of one is right for the other.</summary>
	public static bool IsSameClass(DesignerDocumentSnapshot first, DesignerDocumentSnapshot second, bool visualBasic, string className)
	{
		var (one, other) = visualBasic ? (ReadVisualBasic(first, className), ReadVisualBasic(second, className)) : (ReadCSharp(first, className), ReadCSharp(second, className));
		return one.Fields.SetEquals(other.Fields) && one.Bases.Count == other.Bases.Count && one.Bases.Zip(other.Bases).All(pair =>
			pair.First.Name == pair.Second.Name && pair.First.Namespaces.SequenceEqual(pair.Second.Namespaces)
			&& pair.First.Aliases.Count == pair.Second.Aliases.Count && !pair.First.Aliases.Except(pair.Second.Aliases).Any());
	}

	static IEnumerable<string> Sources(DesignerDocumentSnapshot snapshot)
		=> snapshot.Files.Where(file => file.Kind is "Designer" or "Source" && !String.IsNullOrEmpty(file.Text)).Select(file => file.Text);

	static ClassSource ReadCSharp(DesignerDocumentSnapshot snapshot, string className)
	{
		var result = new ClassSource(new(), new(StringComparer.OrdinalIgnoreCase));
		foreach (var text in Sources(snapshot)) {
			foreach (var declaration in CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
				.Where(item => item.Identifier.ValueText == className)) {
				result.Fields.UnionWith(declaration.Members.OfType<FieldDeclarationSyntax>()
					.SelectMany(field => field.Declaration.Variables).Select(variable => variable.Identifier.ValueText));
				if (declaration.BaseList == null) continue;
				var namespaces = new List<string>();
				var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
				foreach (var scope in declaration.Ancestors().OfType<BaseNamespaceDeclarationSyntax>())
					AddWithParents(namespaces, String.Join(".", scope.AncestorsAndSelf().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(item => item.Name.ToString())));
				foreach (var used in declaration.SyntaxTree.GetRoot().DescendantNodes().OfType<UsingDirectiveSyntax>().Where(item => item.StaticKeyword.RawKind == 0)) {
					if (used.Alias == null) namespaces.Add(Plain(used.NamespaceOrType.ToString()));
					else aliases[used.Alias.Name.Identifier.ValueText] = Plain(used.NamespaceOrType.ToString());
				}
				result.Bases.AddRange(declaration.BaseList.Types.Select(item => (Plain(item.Type.ToString()), namespaces, aliases)));
			}
		}
		return result;
	}

	static ClassSource ReadVisualBasic(DesignerDocumentSnapshot snapshot, string className)
	{
		var result = new ClassSource(new(), new(StringComparer.OrdinalIgnoreCase));
		foreach (var text in Sources(snapshot)) {
			var root = (VbSyntax.CompilationUnitSyntax)Vb.VisualBasicSyntaxTree.ParseText(text).GetRoot();
			foreach (var declaration in root.DescendantNodes().OfType<VbSyntax.ClassBlockSyntax>()
				.Where(item => item.ClassStatement.Identifier.ValueText.Equals(className, StringComparison.OrdinalIgnoreCase))) {
				result.Fields.UnionWith(declaration.Members.OfType<VbSyntax.FieldDeclarationSyntax>()
					.SelectMany(field => field.Declarators).SelectMany(item => item.Names).Select(name => name.Identifier.ValueText));
				var namespaces = new List<string>();
				var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
				foreach (var scope in declaration.Ancestors().OfType<VbSyntax.NamespaceBlockSyntax>())
					AddWithParents(namespaces, String.Join(".", scope.AncestorsAndSelf().OfType<VbSyntax.NamespaceBlockSyntax>().Reverse().Select(item => item.NamespaceStatement.Name.ToString())));
				foreach (var used in root.Imports.SelectMany(item => item.ImportsClauses).OfType<VbSyntax.SimpleImportsClauseSyntax>()) {
					if (used.Alias == null) namespaces.Add(Plain(used.Name.ToString()));
					else aliases[used.Alias.Identifier.ValueText] = Plain(used.Name.ToString());
				}
				result.Bases.AddRange(declaration.Inherits.SelectMany(item => item.Types).Select(item => (Plain(item.ToString()), namespaces, aliases)));
			}
		}
		return result;
	}

	static string Plain(string name) => String.Concat(name.Where(character => !Char.IsWhiteSpace(character)))
		.Replace("global::", "", StringComparison.Ordinal).Replace("Global.", "", StringComparison.OrdinalIgnoreCase);

	static void AddWithParents(List<string> namespaces, string name)
	{
		for (; name.Length > 0; name = name.LastIndexOf('.') is > 0 and var dot ? name[..dot] : "")
			namespaces.Add(name);
	}

	/// <summary>The class that the code of the root derives from: Form when it names none. The surface shows a Form in place of a UserControl.</summary>
	/// <returns>Null when it was not found.</returns>
	public static Type? BaseOf(DesignerDocumentSnapshot snapshot, bool visualBasic, string className, IReadOnlyList<Assembly> assemblies)
	{
		var source = visualBasic ? ReadVisualBasic(snapshot, className) : ReadCSharp(snapshot, className);
		var types = source.Bases.Select(item => Find(item.Name, item.Namespaces, item.Aliases, className, assemblies)).ToList();
		return types.Count == 0 ? typeof(Form) : types[0] is not { } first ? null
			: types.FirstOrDefault(type => type is { IsInterface: false }) ?? (types.Contains(null) ? null : typeof(Form));
	}

	/// <summary>The base form to create, or null for a class that has none: one derived from Form itself, a user control.</summary>
	static Type? FindBaseForm(ClassSource source, string className, IReadOnlyList<Assembly> assemblies, out string? problem)
	{
		problem = null;
		string? unknown = null;
		foreach (var (name, namespaces, aliases) in source.Bases) {
			var type = Find(name, namespaces, aliases, className, assemblies);
			if (type == null) {
				// An interface that is not found looks the same, but the base class comes first in both languages.
				unknown ??= name;
				continue;
			}
			if (type.IsInterface) continue;
			if (type == typeof(Form) || !typeof(Form).IsAssignableFrom(type)) return null;
			if (!type.IsAbstract && !type.ContainsGenericParameters) return type;
			problem = $"The base form {type.FullName} is {(type.IsAbstract ? "abstract" : "generic")} and cannot be created, so its controls are not shown.";
			return null;
		}
		if (unknown != null)
			problem = $"The base class {unknown} was not found in the built project, so its controls are not shown. Build the project and open the form again.";
		return null;
	}

	static Type? Find(string name, List<string> namespaces, Dictionary<string, string> aliases, string className, IReadOnlyList<Assembly> assemblies)
	{
		if (aliases.TryGetValue(name, out var alias))
			name = alias;
		foreach (var candidate in namespaces.Select(item => item + "." + name).Prepend(name).Append("System.Windows.Forms." + name)) {
			foreach (var assembly in assemblies.Append(typeof(Form).Assembly)) {
				if (assembly.GetType(candidate, false) is { } type)
					return type;
			}
		}
		// The namespaces of the project itself, Visual Basic's root namespace and imports and C#'s global usings, are not in these files.
		// The built class knows its base; for a class that was not built yet, a name that only one type has is that type.
		var simple = name[(name.LastIndexOf('.') + 1)..];
		var types = assemblies.SelectMany(LoadableTypes).ToArray();
		return types.Where(type => type.Name.Equals(className, StringComparison.OrdinalIgnoreCase)).Select(type => type.BaseType)
				.FirstOrDefault(type => type?.Name.Equals(simple, StringComparison.OrdinalIgnoreCase) == true)
			?? (types.Where(type => type.Name.Equals(simple, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray() is [var only] ? only : null);
	}

	/// <summary>Whether a base class has a method that the derived class can use as the handler of the event. The classes are those of the
	/// surface's root and, for a base that the surface cannot show (an abstract form, a user control), those of the built class.</summary>
	public static bool HasHandler(Type root, Assembly? project, string className, string handlerName, MethodInfo invoke, bool visualBasic)
	{
		var comparison = visualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		var bases = project == null ? [] : LoadableTypes(project).Where(type => type.Name.Equals(className, comparison)).Take(2).ToArray() is [{ BaseType: { } built }] ? [built] : Array.Empty<Type>();
		for (int i = -1; i < bases.Length; i++)
			for (var type = i < 0 ? root : bases[i]; type != null; type = type.BaseType)
				if (type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Any(IsHandler))
					return true;
		return false;

		// Control.OnClick(EventArgs) is no handler for Click: the derived class can have its own method of that name.
		bool IsHandler(MethodInfo method) => method.Name.Equals(handlerName, comparison) && !method.IsGenericMethodDefinition
			&& (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly || (method.IsAssembly || method.IsFamilyAndAssembly) && method.DeclaringType!.Assembly == project)
			&& method.ReturnType == invoke.ReturnType
			&& method.GetParameters() is var taken && invoke.GetParameters() is var given && taken.Length == given.Length
			&& taken.Zip(given).All(pair => pair.First.ParameterType.IsAssignableFrom(pair.Second.ParameterType));
	}

	static IEnumerable<Type> LoadableTypes(Assembly assembly)
	{
		try {
			return assembly.GetTypes();
		} catch (ReflectionTypeLoadException exception) {
			return exception.Types.OfType<Type>();
		}
	}
}

sealed partial class DesignerHostService
{
	/// <summary>Refuses an edit of a component of the base form: the derived form's source does not own it.</summary>
	void RefuseInherited(params string?[]? elementIds)
	{
		var host = GetHost();
		foreach (var elementId in elementIds ?? []) {
			if (DesignedComponents.Find(host, elementId) is { } component && InheritedForm.IsInherited(component))
				throw new InvalidOperationException($"{elementId} comes from the base form {host.RootComponent.GetType().Name} and can only be changed there.");
		}
	}
}
