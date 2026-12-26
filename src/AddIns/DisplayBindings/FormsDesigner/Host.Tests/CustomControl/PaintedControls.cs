using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace FormsDesigner.CustomControlFixture;

/// <summary>A control that draws itself.</summary>
[ToolboxItem(false)]
public class PaintedPanel : UserControl
{
	protected override void OnPaint(PaintEventArgs e) => e.Graphics.FillRectangle(Brushes.Blue, 10, 10, 30, 20);
}

/// <summary>A control whose code to draw it fails.</summary>
[ToolboxItem(false)]
public class FailingPanel : UserControl
{
	protected override void OnPaint(PaintEventArgs e) => throw new InvalidOperationException("No data.");
}
