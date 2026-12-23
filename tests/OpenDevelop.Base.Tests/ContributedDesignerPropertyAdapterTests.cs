using System;
using System.ComponentModel;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Surface;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The Properties grid sets a value and reads it again at once, but the design host answers later: a row shows the new value
// meanwhile, and the old one again when the host refuses it.
public sealed class ContributedDesignerPropertyAdapterTests
{
	readonly TaskCompletionSource<bool> answer = new();
	readonly TaskCompletionSource refused = new(TaskCreationOptions.RunContinuationsAsynchronously);
	readonly DesignerPropertyInfo label = new() { Name = "label", Kind = "String", Value = "Old", ShouldSerialize = true };
	readonly ContributedDesignerPropertyAdapter adapter;
	readonly PropertyDescriptor row;

	public ContributedDesignerPropertyAdapterTests()
	{
		var node = new DesignerElementNode { Id = "ok", Type = "Button" };
		node.Properties.Add(label);
		node.Events.Add(new DesignerEventInfo { Name = "clicked", Handler = "" });
		adapter = new(node, (_, _) => answer.Task, (_, _) => answer.Task, _ => answer.Task, refused: refused.SetResult);
		row = adapter.GetProperties().Find("label", ignoreCase: true)!;
	}

	[Fact]
	public void AnAcceptedValueShowsBeforeTheAnswerAndStays()
	{
		row.SetValue(adapter, "New");
		Assert.Equal("New", row.GetValue(adapter));
		answer.SetResult(true);
		Assert.Equal("New", row.GetValue(adapter));
		Assert.False(refused.Task.IsCompleted);
	}

	[Fact]
	public async Task ARefusedValueIsTakenBack()
	{
		row.SetValue(adapter, "New");
		answer.SetResult(false);
		await refused.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
		Assert.Equal("Old", row.GetValue(adapter));
	}

	[Fact]
	public async Task ARefusedResetLeavesTheValueSet()
	{
		row.ResetValue(adapter);
		Assert.False(row.ShouldSerializeValue(adapter));
		answer.SetResult(false);
		await refused.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
		Assert.True(row.ShouldSerializeValue(adapter));
	}

	[Fact]
	public async Task ARefusedHandlerIsTakenBack()
	{
		IPropertyGridEventSource events = adapter;
		events.SetEventHandler("clicked", "OnClicked");
		Assert.Equal("OnClicked", events.GetEventHandler("clicked"));
		answer.SetResult(false);
		await refused.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
		Assert.Equal("", events.GetEventHandler("clicked"));
	}
}
