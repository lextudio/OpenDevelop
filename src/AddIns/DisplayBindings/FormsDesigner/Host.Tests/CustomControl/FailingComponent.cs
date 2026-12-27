using System;
using System.ComponentModel;

namespace FormsDesigner.CustomControlFixture;

/// <summary>A component that needs something the design host does not have.</summary>
[ToolboxItem(false)]
public class FailingComponent : Component
{
	public FailingComponent() => throw new InvalidOperationException("No device.");

	// The analyzer of Microsoft's Windows Forms wants to know how the designer writes it.
	[DefaultValue(0)]
	public int Speed { get; set; }
}
