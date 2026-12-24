using System;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The channels of the designers in the Output pad.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class DesignerOutputTests : IDisposable
{
	public DesignerOutputTests()
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IOutputPad), new Pad());
	}

	public void Dispose() => SD.TearDownForUnitTests();

	[Fact]
	public void A_designers_channel_does_not_take_the_pad()
	{
		// The channels stay for the process, so the name is one that no other test uses.
		var channel = Assert.IsType<MessageViewCategory>(DesignerOutput.Channel(nameof(DesignerOutputTests)));
		Assert.True(channel.IsBackground);
	}

	sealed class Pad : IOutputPad
	{
		public void BringToFront() { }
		public IOutputCategory CreateCategory(string displayName) => new MessageViewCategory(displayName);
		public IOutputCategory GetOrCreateCategory(string displayName) => CreateCategory(displayName);
		public void RemoveCategory(IOutputCategory category) { }
		public IOutputCategory CurrentCategory { get; set; }
		public IOutputCategory BuildCategory => null;
	}
}
