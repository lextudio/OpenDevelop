using System;
using System.IO;
using System.Text;
using OpenDevelop.DebuggerVisualizers;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The debuggee side of a visualizer object source, called directly here as the debugger's evaluator calls it.
public class ObjectSourceAgentTests
{
	public sealed class Box
	{
		public string Text = "";
	}

	public sealed class TextSource : VisualizerObjectSource
	{
		public override void GetData(object target, Stream outgoingData) => Write(outgoingData, ((Box)target).Text);

		public override void TransferData(object target, Stream incomingData, Stream outgoingData)
			=> Write(outgoingData, Read(incomingData) + ":" + ((Box)target).Text);

		public override object CreateReplacementObject(object target, Stream incomingData) => new Box { Text = Read(incomingData) };
	}

	public sealed class NothingSource : VisualizerObjectSource
	{
	}

	static void Write(Stream stream, string text)
	{
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		stream.Write(bytes, 0, bytes.Length);
	}

	static string Read(Stream stream) => new StreamReader(stream, Encoding.UTF8).ReadToEnd();

	static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

	static string Decode(string base64) => Encoding.UTF8.GetString(Convert.FromBase64String(base64));

	static readonly string AssemblyPath = typeof(ObjectSourceAgentTests).Assembly.Location;

	[Fact]
	public void Transfer_GetsData_OrAnswersAMessage()
	{
		var box = new Box { Text = "hello" };
		Assert.Equal("hello", Decode(ObjectSourceAgent.Transfer(AssemblyPath, typeof(TextSource).FullName!, box, null)));
		Assert.Equal("ping:hello", Decode(ObjectSourceAgent.Transfer(AssemblyPath, typeof(TextSource).FullName!, box, Encode("ping"))));
	}

	[Fact]
	public void ThePendingEntryPoints_TakeTheirArgumentsFromTheSlots()
	{
		var domain = AppDomain.CurrentDomain;
		domain.SetData(ObjectSourceAgent.SourceAssemblySlot, AssemblyPath);
		domain.SetData(ObjectSourceAgent.SourceTypeSlot, typeof(TextSource).FullName);
		domain.SetData(ObjectSourceAgent.TargetSlot, new Box { Text = "hello" });
		domain.SetData(ObjectSourceAgent.MessageSlot, Encode("ping"));
		Assert.Equal("ping:hello", Decode(ObjectSourceAgent.TransferPending()));
		Assert.Null(domain.GetData(ObjectSourceAgent.TargetSlot));
		Assert.Null(domain.GetData(ObjectSourceAgent.MessageSlot));
	}

	[Fact]
	public void Replace_CreatesTheReplacement()
	{
		var replacement = Assert.IsType<Box>(ObjectSourceAgent.Replace(AssemblyPath, typeof(TextSource).FullName!, new Box(), Encode("new")));
		Assert.Equal("new", replacement.Text);
	}

	[Fact]
	public void TheBuiltInToStringSource_SendsTheWholeText()
	{
		string agent = typeof(ObjectSourceAgent).Assembly.Location;
		string text = new string('x', 100_000);
		Assert.Equal(text, Decode(ObjectSourceAgent.Transfer(agent, typeof(ToStringObjectSource).FullName!, new System.Text.StringBuilder(text), null)));
	}

	[Fact]
	public void AWrongOrIncompleteSource_Fails()
	{
		Assert.Throws<TypeLoadException>(() => ObjectSourceAgent.Transfer(AssemblyPath, "No.Such.Source", new Box(), null));
		Assert.Throws<InvalidOperationException>(() => ObjectSourceAgent.Transfer(AssemblyPath, typeof(Box).FullName!, new Box(), null));
		Assert.Throws<NotSupportedException>(() => ObjectSourceAgent.Transfer(AssemblyPath, typeof(NothingSource).FullName!, new Box(), null));
	}
}
