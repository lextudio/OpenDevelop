using System.Collections.Generic;
using System.Windows.Input;

namespace FormsDesigner.CustomControlFixture;

/// <summary>What a form of the project is bound to.</summary>
public class Customer
{
	public string Name { get; set; } = "";
	public bool Active { get; set; }
	public List<Order> Orders { get; } = new();
	public ICommand? Save { get; set; }
}

public class Order
{
	public string Article { get; set; } = "";
}
