using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Debugger.AddIn.Service.Dap;
using Debugger.AddIn.Visualizers;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The debugger's object source channel: the expressions it evaluates and how it reads their results.
public class EvaluatorObjectSourceChannelTests
{
	// The arguments go into AppDomain data slots, then a parameterless agent entry point runs: SharpDbg's CIL
	// interpreter cannot execute the newarr a reflection call's argument array needs.
	[Fact]
	public void Expressions_SetTheSlots_ThenCallTheAgent()
	{
		string[] transfer = EvaluatorObjectSourceChannel.TransferExpressions("/a/Agent.dll", "/x/My \"Src\".dll", "My.Source", "box.Inner", null);
		Assert.Equal(new[] {
			"System.AppDomain.CurrentDomain.SetData(@\"OpenDevelop.DebuggerVisualizers.ObjectSource.SourceAssembly\", @\"/x/My \"\"Src\"\".dll\")",
			"System.AppDomain.CurrentDomain.SetData(@\"OpenDevelop.DebuggerVisualizers.ObjectSource.SourceType\", @\"My.Source\")",
			"System.AppDomain.CurrentDomain.SetData(@\"OpenDevelop.DebuggerVisualizers.ObjectSource.Target\", (object)(box.Inner))",
			"System.AppDomain.CurrentDomain.SetData(@\"OpenDevelop.DebuggerVisualizers.ObjectSource.Message\", null)",
			"(string)System.Reflection.Assembly.LoadFrom(@\"/a/Agent.dll\").GetType(@\"OpenDevelop.DebuggerVisualizers.ObjectSourceAgent\").GetMethod(@\"TransferPending\").Invoke(null, null)",
		}, transfer);
		Assert.Equal("System.AppDomain.CurrentDomain.SetData(@\"OpenDevelop.DebuggerVisualizers.ObjectSource.Message\", @\"AQI=\")",
			EvaluatorObjectSourceChannel.TransferExpressions("/a/Agent.dll", "/s.dll", "My.Source", "box.Inner", "AQI=")[3]);
		string[] replace = EvaluatorObjectSourceChannel.ReplaceExpressions("/a/Agent.dll", "/s.dll", "My.Source", "box", "My.Box", "AQI=");
		Assert.Equal(5, replace.Length);
		Assert.Equal("box = (My.Box)System.Reflection.Assembly.LoadFrom(@\"/a/Agent.dll\").GetType(@\"OpenDevelop.DebuggerVisualizers.ObjectSourceAgent\").GetMethod(@\"ReplacePending\").Invoke(null, null)", replace[4]);
		Assert.Equal(OpenDevelop.DebuggerVisualizers.ObjectSourceAgent.SlotPrefix, EvaluatorObjectSourceChannel.SlotPrefix);
	}

	[Fact]
	public void TheTargetTypesModule_IsAskedOfTheDebugger()
	{
		Assert.Equal("(box.Inner).GetType().Module.Name", VisualizerTargetModule.NameExpression("box.Inner"));
		Assert.Equal("(box).GetType().Assembly.GetName().Version.ToString()", VisualizerTargetModule.VersionExpression("box"));
		Assert.Equal("System.Private.CoreLib.dll", VisualizerTargetModule.ReadString(" \"System.Private.CoreLib.dll\" "));
		Assert.Null(VisualizerTargetModule.ReadString("error: NullReferenceException"));
		Assert.Null(VisualizerTargetModule.ReadString("null"));
		Assert.Null(VisualizerTargetModule.ReadString("\"\""));
		Assert.Null(VisualizerTargetModule.ReadString(null!));
	}

	[Theory]
	[InlineData("\"AQID\"")]
	[InlineData("AQID")]
	[InlineData("  \"AQID\" ")]
	public void Results_AreReadQuotedOrNot(string shown)
		=> Assert.Equal(new byte[] { 1, 2, 3 }, EvaluatorObjectSourceChannel.DecodeResult(shown));

	[Fact]
	public void AnUnexpectedResult_Fails()
	{
		Assert.Throws<InvalidOperationException>(() => EvaluatorObjectSourceChannel.DecodeResult("null"));
		var failure = Assert.Throws<InvalidOperationException>(() => EvaluatorObjectSourceChannel.DecodeResult("{System.TypeLoadException: no}"));
		Assert.Contains("TypeLoadException", failure.Message);
		Assert.Empty(EvaluatorObjectSourceChannel.DecodeResult("\"\""));
	}

	[Fact]
	public async Task TheChannel_EvaluatesInTheCurrentFrame()
	{
		var evaluated = new List<string>();
		var channel = new EvaluatorObjectSourceChannel("/a/Agent.dll", "/s.dll", "My.Source", "box", "My.Box", expression => {
			evaluated.Add(expression);
			return Task.FromResult(new DapEvaluateResult { Value = "\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("ok")) + "\"" });
		});
		Assert.Equal("ok", Encoding.UTF8.GetString(await channel.TransferAsync(null!, CancellationToken.None)));
		Assert.Equal("ok", Encoding.UTF8.GetString(await channel.TransferAsync(new byte[] { 1 }, CancellationToken.None)));
		await channel.ReplaceAsync(new byte[] { 2 }, CancellationToken.None);
		Assert.Equal(15, evaluated.Count);
		Assert.EndsWith(".Message\", null)", evaluated[3]);
		Assert.EndsWith(".Message\", @\"AQ==\")", evaluated[8]);
		Assert.StartsWith("box = (My.Box)", evaluated[14]);

		// An evaluator error from the replacement step is reported.
		var failing = new EvaluatorObjectSourceChannel("/a/Agent.dll", "/s.dll", "My.Source", "box", "My.Box",
			_ => Task.FromResult(new DapEvaluateResult { Value = "error: no" }));
		await Assert.ThrowsAsync<InvalidOperationException>(() => failing.ReplaceAsync(new byte[] { 2 }, CancellationToken.None));

		// Without the object source assembly, the visualizer is told so instead of evaluating anything.
		var missing = new EvaluatorObjectSourceChannel("/a/Agent.dll", null!, "My.Source", "box", "My.Box", _ => throw new InvalidOperationException("evaluated"));
		await Assert.ThrowsAsync<System.IO.FileNotFoundException>(() => missing.TransferAsync(null!, CancellationToken.None));
	}
}
