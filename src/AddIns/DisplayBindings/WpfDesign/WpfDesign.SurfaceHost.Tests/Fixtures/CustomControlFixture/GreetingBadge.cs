namespace CustomControlFixture;

[System.ComponentModel.ToolboxItemFilter("WpfDesigner")]
[System.ComponentModel.ToolboxItemFilter("WinFormsDesigner", System.ComponentModel.ToolboxItemFilterType.Prevent)]
[System.ComponentModel.ToolboxItemFilter("WpfSurface", System.ComponentModel.ToolboxItemFilterType.Require)]
public class GreetingBadge : System.Windows.Controls.ContentControl
{
}

/// <summary>Its layout throws once <see cref="Fails"/> is set.</summary>
public class FailingBadge : System.Windows.Controls.ContentControl
{
	public static readonly System.Windows.DependencyProperty FailsProperty = System.Windows.DependencyProperty.Register(nameof(Fails), typeof(bool), typeof(FailingBadge),
		new System.Windows.FrameworkPropertyMetadata(false, System.Windows.FrameworkPropertyMetadataOptions.AffectsMeasure));

	public bool Fails { get => (bool)GetValue(FailsProperty); set => SetValue(FailsProperty, value); }

	protected override System.Windows.Size MeasureOverride(System.Windows.Size constraint)
		=> Fails ? throw new System.InvalidOperationException("no layout for this badge") : base.MeasureOverride(constraint);
}

/// <summary>Opted out of the toolbox.</summary>
[System.ComponentModel.ToolboxItem(false)]
public class HiddenBadge : System.Windows.Controls.ContentControl
{
}

/// <summary>No public parameterless constructor, so a designer cannot create it.</summary>
public class ArgumentBadge : System.Windows.Controls.ContentControl
{
	public ArgumentBadge(string text) => Content = text;
}

/// <summary>A markup extension with only a positional constructor and no default constructor, so
/// the designer must convert its argument directly rather than through a mapped property.</summary>
public class EchoExtension : System.Windows.Markup.MarkupExtension
{
	readonly string text;

	public EchoExtension(string text) => this.text = text;

	public override object ProvideValue(System.IServiceProvider serviceProvider) => text;
}

/// <summary>A view model for <c>d:DesignInstance</c>.</summary>
public class GreetingModel
{
	public string Greeting => "Hello from the view model";
}

/// <summary>A view model that only works in the running application.</summary>
public class FailingModel
{
	public FailingModel() => throw new System.InvalidOperationException("no database at design time");
}
