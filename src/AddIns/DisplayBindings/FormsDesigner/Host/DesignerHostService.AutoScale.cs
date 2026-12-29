using System.ComponentModel;
using System.ComponentModel.Design;
using System.Drawing;
using System.Globalization;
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
/// A form that was designed with other fonts, such as one of .NET Framework with AutoScaleDimensions 6, 13, is scaled when the program shows
/// it. Visual Studio scales it in the designer already and writes the new numbers with the first change of the user.
///
/// The same here: the surface shows the form scaled, and the code of the host has the new numbers from the start. That code only goes to the
/// IDE together with an edit, so that opening alone changes no file and one Undo takes everything back.
///
/// The numbers are always those of Windows at 96 dpi, and never what this computer measures: otherwise macOS, Linux and Windows would each
/// write a file anew that comes from another one.
/// </summary>
sealed partial class DesignerHostService
{
	/// <summary>Segoe UI, 9pt, the default font since .NET Core 3.0.</summary>
	static readonly SizeF defaultFontDimensions = new(7, 15);
	static readonly SizeF defaultDpi = new(96, 96);

	/// <summary>The code with the new numbers while no edit has been made, and the file that it stands for.</summary>
	(string Given, string Text)? scaled;

	/// <summary>From which dimensions to which the form was scaled, until the user is told. That is with the edit that writes the numbers.</summary>
	string? untoldScaling;

	DesignerDiagnostic? TellScaling()
	{
		if (untoldScaling is not { } scaling || scaled is not { } form || CurrentDesignerFile().Text == form.Text) return null;
		untoldScaling = null;
		// Without a file name it is no lasting message on the surface; the IDE shows it once.
		return new DesignerDiagnostic { Severity = "Info", ResourceKey = "FormsDesigner.Scaled", Message = scaling };
	}

	/// <summary>Scales the form that was just loaded. A form that cannot be scaled as a whole stays as it is in the file.</summary>
	void ScaleLoadedForm()
	{
		scaled = null;
		untoldScaling = null;
		if (designSurface?.IsLoaded != true || GetHost().RootComponent is not ContainerControl root) return;
		var file = CurrentDesignerFile();
		var source = ParseDesignerSource(file.Text);
		if (InitializeComponent(source) is not { } method) return;
		var statements = StatementsOf(method);
		if (DesignDimensions(root, statements) is not { } target || rootAutoScaleDimensions == target) return;
		try {
			var changes = rootAutoScaleDimensions is { Width: > 0, Height: > 0 } saved ? Scale(root, saved, target, statements) : new ScaledValues();
			changes.Values[("", nameof(ContainerControl.AutoScaleDimensions))] = target;
			WriteScaled(statements, changes);
			file.Text = source.ReplaceNode(method, WithStatements(method, statements)).ToDesignerSourceText();
			scaled = (designerText.Given, file.Text);
			// Without old numbers only the line is new, and no size has changed.
			if (rootAutoScaleDimensions is { } old) untoldScaling = $"({Numbers(old)}) → ({Numbers(target)})";
		} catch (Exception exception) {
			// Also one of a control of the project: scaling calls its code.
			Trace($"The form is not scaled: {exception.Message}");
			CreateDesignSurface(current!);
		}
		rootDesignSize = ReadRootDesignSize(current!);
		rootAutoScaleDimensions = ReadRootAutoScaleDimensions(current!);
	}

	static string Numbers(SizeF size) => $"{size.Width.ToString(CultureInfo.InvariantCulture)}, {size.Height.ToString(CultureInfo.InvariantCulture)}";

	/// <summary>The AutoScaleDimensions that Visual Studio writes for the form today; null when the numbers of the form are not touched.</summary>
	SizeF? DesignDimensions(ContainerControl root, List<SyntaxNode> statements)
	{
		// The numbers of a derived form belong to its base form as well, and those of a localizable one are in its .resx files.
		if (root.GetType() != typeof(Form) && root.GetType() != typeof(UserControl)) return null;
		if (snapshotLoader is not { InheritanceProblem: null, MissingComponents.Count: 0, FailedComponents.Count: 0 }) return null;
		var targets = statements.Select(statement => NormalizeTarget(TargetOf(statement))).ToHashSet(NameComparer);
		// Something else than a size with two numbers.
		if (rootAutoScaleDimensions == null && targets.Contains(nameof(ContainerControl.AutoScaleDimensions))) return null;
		if (!IsOfDotNetCore(current!.TargetFramework) || IsLocalizableForm(CurrentDesignerFile().Text)) return null;
		return root.AutoScaleMode switch {
			AutoScaleMode.Dpi => defaultDpi,
			// A font of its own, or another default font of the project, has its own numbers.
			AutoScaleMode.Font when !targets.Contains(nameof(Control.Font)) && String.IsNullOrWhiteSpace(current.ApplicationDefaultFont) => defaultFontDimensions,
			_ => null
		};
	}

	/// <summary>The default font of .NET Framework is still the old one. "net48" has no dot, "net8.0-windows" has.</summary>
	internal static bool IsOfDotNetCore(string targetFramework)
	{
		var name = targetFramework.Trim().Split('-')[0];
		return name.StartsWith("netcoreapp", StringComparison.OrdinalIgnoreCase)
			|| name.StartsWith("net", StringComparison.OrdinalIgnoreCase) && Version.TryParse(name[3..], out var version) && version.Major >= 5;
	}

	sealed class ScaledValues
	{
		/// <summary>By the name of the component, empty for the form, and that of the property.</summary>
		public readonly Dictionary<(string Component, string Property), object?> Values = [];
		public readonly List<(string Table, bool IsRow, List<(SizeType Type, float Value)> Styles)> Styles = [];
	}

	/// <summary>Has Windows Forms scale the form, as it does when a program shows it.</summary>
	/// <returns>What has changed and is written in the code.</returns>
	ScaledValues Scale(ContainerControl root, SizeF saved, SizeF target, List<SyntaxNode> statements)
	{
		// What is measured here is for the font of this system.
		var current = typeof(ContainerControl).GetField("_currentAutoScaleDimensions", BindingFlags.Instance | BindingFlags.NonPublic)
			?? throw new NotSupportedException("Windows Forms keeps the dimensions in another field.");
		var assigned = statements.Where(statement => !IsHookup(statement)).Select(statement => NormalizeTarget(TargetOf(statement))).ToHashSet(NameComparer);
		var created = statements.SelectMany(CreatedBy).ToHashSet(NameComparer);
		var controls = DesignedComponents.All(GetHost()).OfType<Control>()
			.Select(control => (Control: control, Name: control == root ? "" : DesignedComponents.NameOf(control) ?? ""))
			.Where(item => item.Control == root || created.Contains(item.Name.Split('.')[0])).ToList();
		var before = controls.ToDictionary(item => item.Control, item => MeasuresOf(item.Control));
		var tables = controls.Where(item => item.Control is TableLayoutPanel).SelectMany(item => new[] { false, true }.Select(isRow => (item.Name, IsRow: isRow,
			Styles: StylesOf((TableLayoutPanel)item.Control, isRow), Old: StylesOf((TableLayoutPanel)item.Control, isRow).Select(StyleLength).ToList()))).ToList();
		var location = root.Location;

		current.SetValue(root, target);
		root.AutoScaleDimensions = saved;
		if (root.AutoScaleDimensions != target) throw new InvalidOperationException("Windows Forms has not scaled the form.");
		current.SetValue(root, SizeF.Empty);
		root.AutoScaleDimensions = root.CurrentAutoScaleDimensions;
		// It stands in the view of the designer.
		root.Location = location;

		var result = new ScaledValues();
		var factor = new SizeF(target.Width / saved.Width, target.Height / saved.Height);
		foreach (var (name, isRow, styles, old) in tables) {
			// Windows Forms takes the last one as wide as it is shown, but in a program nothing has been shown at that time.
			for (var index = 0; index < styles.Count; index++)
				if (styles[index].SizeType == SizeType.Absolute) {
					var length = (float)Math.Round(old[index] * (isRow ? factor.Height : factor.Width));
					if (styles[index] is RowStyle row) row.Height = length;
					else ((ColumnStyle)styles[index]).Width = length;
				}
			if (!styles.Select(StyleLength).SequenceEqual(old)) result.Styles.Add((name, isRow, styles.Select(style => (style.SizeType, StyleLength(style))).ToList()));
		}
		root.PerformLayout();

		foreach (var (control, name) in controls)
			foreach (var (property, (value, isWritten)) in MeasuresOf(control)) {
				if (before[control].TryGetValue(property, out var old) && Equals(old.Value, value)) continue;
				// The place and size of a docked control may not be in the code. The form has one of the two sizes there.
				var isInCode = assigned.Contains(name.Length == 0 ? property : name + "." + property);
				if (property is "Location" or "Size" || control == root && property == "ClientSize" ? isInCode : isInCode || isWritten)
					result.Values[(name, property)] = value;
			}
		if (!assigned.Contains("Size") && !assigned.Contains("ClientSize"))
			result.Values[("", root is Form ? "ClientSize" : "Size")] = root is Form form ? form.ClientSize : root.Size;
		return result;
	}

	static List<TableLayoutStyle> StylesOf(TableLayoutPanel table, bool isRow)
		=> (isRow ? table.RowStyles.Cast<TableLayoutStyle>() : table.ColumnStyles.Cast<TableLayoutStyle>()).ToList();

	/// <summary>The properties that scaling can change.</summary>
	Dictionary<string, (object? Value, bool IsWritten)> MeasuresOf(Control control)
	{
		var result = new Dictionary<string, (object?, bool)>(StringComparer.Ordinal);
		foreach (PropertyDescriptor property in TypeDescriptor.GetProperties(control)) {
			if (property.PropertyType != typeof(Size) && property.PropertyType != typeof(Point) && property.PropertyType != typeof(Padding) && property.PropertyType != typeof(int)
				|| property.IsReadOnly || property.SerializationVisibility != DesignerSerializationVisibility.Visible || property.Name is "TabIndex"
				|| ExtenderSetter(property) != null || !IsInSource(control, property)) continue;
			try {
				result[property.Name] = (property.GetValue(control), property.ShouldSerializeValue(control));
			} catch (Exception exception) {
				Trace($"{control.GetType().FullName}.{property.Name} has no value: {exception.GetBaseException().Message}");
			}
		}
		return result;
	}

	void WriteScaled(List<SyntaxNode> statements, ScaledValues changes)
	{
		foreach (var (table, isRow, styles) in changes.Styles) {
			var target = $"{table}.{(isRow ? "RowStyles" : "ColumnStyles")}";
			var lines = Enumerable.Range(0, statements.Count).Where(index => NormalizeTarget(TargetOf(statements[index])).StartsWith(target, NameComparison)).ToList();
			var isPlain = lines.Count == styles.Count && lines.All(index => NameComparer.Equals(NormalizeTarget(TargetOf(statements[index])), target + ".Add"));
			if (!isPlain) throw new NotSupportedException($"{target} is not written as one line for each style.");
			for (var index = 0; index < styles.Count; index++)
				if (styles[index].Type == SizeType.Absolute)
					statements[lines[index]] = StyleStatement(table, isRow, styles[index].Type, styles[index].Value).WithTriviaFrom(statements[lines[index]]);
		}

		foreach (var ((component, property), value) in changes.Values) {
			var target = component.Length == 0 ? property : component + "." + property;
			var index = statements.FindLastIndex(statement => !IsHookup(statement) && NameComparer.Equals(NormalizeTarget(TargetOf(statement)), target));
			if (index >= 0) statements[index] = WithValue(statements[index], value);
			else InsertInOrder(statements, component, property, IsVisualBasic ? Vb.SyntaxFactory.ParseExecutableStatement($"Me.{target} = {SerializeValueVisualBasic(value)}")
				: SyntaxFactory.ParseStatement($"this.{target} = {SerializeValue(value)};"));
		}
	}

	static SyntaxNode WithValue(SyntaxNode statement, object? value) => statement switch {
		ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax set } => statement.ReplaceNode(set.Right, SerializeValue(value).WithTriviaFrom(set.Right)),
		VbSyntax.AssignmentStatementSyntax set => statement.ReplaceNode(set.Right, SerializeValueVisualBasic(value).WithTriviaFrom(set.Right)),
		_ => throw new NotSupportedException(statement + " sets no value.")
	};

	/// <summary>Among the lines of the component, which Visual Studio writes in the order of their names.</summary>
	void InsertInOrder(List<SyntaxNode> statements, string component, string property, SyntaxNode added)
	{
		var prefix = component.Length == 0 ? "" : component + ".";
		var lines = Enumerable.Range(0, statements.Count).Where(index => !IsHookup(statements[index]) && !IsEnd(statements[index])
			&& PropertyOf(NormalizeTarget(TargetOf(statements[index]))) != null).ToList();
		if (lines.Count == 0) throw new NotSupportedException($"{prefix}{property} has no place in the code.");
		var next = lines.FindIndex(index => String.CompareOrdinal(PropertyOf(NormalizeTarget(TargetOf(statements[index]))), property) > 0);
		if (next < 0) {
			statements.Insert(lines[^1] + 1, added);
			return;
		}
		// The comment above the lines of a component stays above them.
		var place = lines[next];
		if (HasComment(statements[place])) {
			added = added.WithLeadingTrivia(statements[place].GetLeadingTrivia());
			statements[place] = statements[place].WithoutLeadingTrivia();
		}
		statements.Insert(place, added);

		string? PropertyOf(string target)
			=> !target.StartsWith(prefix, NameComparison) || target.IndexOf('.', prefix.Length) >= 0 || component.Length == 0 && !IsPropertyOfForm(target) ? null : target[prefix.Length..];
	}
}
