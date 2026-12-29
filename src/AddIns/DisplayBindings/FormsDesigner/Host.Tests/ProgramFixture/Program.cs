using System;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace FormsDesigner.ProgramFixture;

static class Program
{
	/// <summary>An initializer of the program itself, which runs in the designer too.</summary>
	[ModuleInitializer]
	internal static void Start() => BaseForm.Title = "Started";

	[STAThread]
	static void Main() => Application.Run(new BaseForm());
}

public class BaseForm : Form
{
	internal static string Title = "";
	readonly Panel header = new();

	public BaseForm()
	{
		// Padding, a type of System.Windows.Forms.Primitives
		Padding = new Padding(12);
		header.Dock = DockStyle.Top;
		header.Height = 40;
		ClientSize = new Size(400, 300);
		Controls.Add(header);
		Text = Title;
	}
}
