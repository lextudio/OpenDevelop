using System;
using System.ComponentModel;

namespace FormsDesigner.CustomControlFixture;

/// <summary>A component that needs something the design host does not have.</summary>
[ToolboxItem(false)]
public class FailingComponent : Component
{
	public FailingComponent() => throw new InvalidOperationException("No device.");

	public int Speed { get; set; }
}
