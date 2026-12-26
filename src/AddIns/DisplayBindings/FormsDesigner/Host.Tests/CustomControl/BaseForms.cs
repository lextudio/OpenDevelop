using System.ComponentModel;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace FormsDesigner.CustomControlFixture;

/// <summary>A base form as Visual Studio generates it, for the tests of forms that are derived from another form.</summary>
public class BaseForm : Form
{
	private readonly IContainer components = new Container();
	private Panel panel1 = new();
	private Label titleLabel = new();
	private Button button1 = new();
	protected Label nameLabel = new();
	protected Timer refreshTimer;

	public BaseForm()
	{
		refreshTimer = new Timer(components);
		SuspendLayout();
		titleLabel.Location = new Point(4, 6);
		titleLabel.Size = new Size(100, 20);
		titleLabel.Text = "Title";
		panel1.Location = new Point(10, 10);
		panel1.Size = new Size(200, 40);
		panel1.Controls.Add(titleLabel);
		button1.Location = new Point(300, 250);
		button1.Size = new Size(80, 30);
		button1.Text = "Base OK";
		nameLabel.Location = new Point(10, 60);
		nameLabel.Size = new Size(150, 23);
		nameLabel.Text = "base name";
		ClientSize = new Size(400, 300);
		Controls.Add(panel1);
		Controls.Add(button1);
		Controls.Add(nameLabel);
		Text = "Base";
		ResumeLayout(false);
	}

	protected void SharedClick(object? sender, System.EventArgs e) { }

	private void PrivateClick(object? sender, System.EventArgs e) { }

	protected override void Dispose(bool disposing)
	{
		if (disposing) components.Dispose();
		base.Dispose(disposing);
	}
}

public class MiddleForm : BaseForm
{
	private CheckBox checkBox1 = new() { Location = new Point(10, 100), Size = new Size(120, 24), Text = "Middle" };

	public MiddleForm() => Controls.Add(checkBox1);
}

/// <summary>The members that the Visual Basic compiler makes of a <c>Friend WithEvents</c> control.</summary>
public class VisualBasicBaseForm : Form
{
	[AccessedThroughProperty("SaveButton")]
	private Button? _SaveButton;
	[DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
	internal virtual Button SaveButton { get => _SaveButton!; set => _SaveButton = value; }

	public VisualBasicBaseForm()
	{
		SaveButton = new Button { Location = new Point(20, 20), Size = new Size(90, 30), Text = "Save" };
		Controls.Add(SaveButton);
	}
}

public class ThrowingForm : Form
{
	public ThrowingForm()
	{
		Controls.Add(new Button());
		throw new System.InvalidOperationException("No connection string.");
	}
}

public abstract class AbstractForm : Form
{
}
