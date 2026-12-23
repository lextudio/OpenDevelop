using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Gui;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Settings;
using Xunit;

/// <summary>
/// An extension that answers late holds up neither the options page that asks it nor the options dialog. Each call here
/// is made on the UI thread and has to return while the answer is still held back.
/// </summary>
public class ExtensionPageWaitTests
{
	// A page stays registered under its provider until it is collected, and each test has a UI thread of its own, so a
	// provider shared by two tests would let one refresh the other's page.
	sealed class Held { }
	sealed class Changing { }

	static readonly string json = System.Text.Json.JsonSerializer.Serialize(new[] { new ExtensionSettingsPanel.SettingDescription("name", "String", "Name", "") });

	static IReadOnlyList<ExternalSettingValue> Name(string value) => new[] { new ExternalSettingValue("name", value, null, true, true, null) };

	[Xunit.UIFactAttribute]
	public async Task Page_ShowsAndStoresLateAnswers()
	{
		var read = new TaskCompletionSource<IReadOnlyList<ExternalSettingValue>>(TaskCreationOptions.RunContinuationsAsynchronously);
		var write = new TaskCompletionSource<IReadOnlyList<ExternalSettingWriteResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
		ExternalSettingsPage.ReadFactory = (_, _) => read.Task;
		IReadOnlyList<ExternalSettingWriteResult> none = Array.Empty<ExternalSettingWriteResult>();
		int writes = 0;
		ExternalSettingsPage.WriteFactory = (_, _, _) => ++writes == 1 ? write.Task : Task.FromResult(none);
		var warnings = new List<string>();
		ExtensionSettingsPanel panel = ExternalSettingsPage.Create(json, typeof(Held), warnings.Add);

		Task loading = panel.LoadOptionsAsync(CancellationToken.None);
		Assert.False(loading.IsCompleted);
		read.SetResult(Name("one"));
		await loading;
		var name = (TextBox)panel.Editor("name");
		Assert.Equal("one", name.Text);

		name.Text = "two";
		Task<bool> saving = panel.SaveOptionsAsync();
		Assert.False(saving.IsCompleted);
		write.SetException(new InvalidOperationException("The store is offline."));
		Assert.False(await saving);
		Assert.Equal("The store is offline.", Assert.Single(warnings));

		// The failed write changed nothing on the page, so the same edit is sent again.
		Assert.True(await panel.SaveOptionsAsync());
		Assert.Equal(2, writes);
	}

	[Xunit.UIFactAttribute]
	public async Task Page_AsksAgain_WhenTheProviderChangesWhileItAnswers()
	{
		var first = new TaskCompletionSource<IReadOnlyList<ExternalSettingValue>>(TaskCreationOptions.RunContinuationsAsynchronously);
		int reads = 0;
		ExternalSettingsPage.ReadFactory = (_, _) => ++reads == 1 ? first.Task : Task.FromResult(Name("new"));
		ExternalSettingsPage.WriteFactory = (_, _, _) => throw new InvalidOperationException();
		ExtensionSettingsPanel panel = ExternalSettingsPage.Create(json, typeof(Changing), _ => { });
		Task loading = panel.LoadOptionsAsync(CancellationToken.None);
		await ExternalSettingsPage.Refresh(typeof(Changing));
		first.SetResult(Name("old"));
		await loading;
		Assert.Equal("new", ((TextBox)panel.Editor("name")).Text);
		Assert.Equal(2, reads);
	}

	class Panel(List<string> log, string name, bool result) : IOptionPanel
	{
		public object? Owner { get; set; }
		public object? Control => null;
		public void LoadOptions() { }
		public bool SaveOptions() { log.Add(name); return result; }
	}

	sealed class LatePanel(List<string> log, Task<bool> answer) : Panel(log, "late, blocking", false), IAsyncSaveOptionPanel
	{
		readonly List<string> log = log;
		public Task<bool> SaveOptionsAsync() { log.Add("late"); return answer; }
	}

	[Fact]
	public async Task Dialog_SavesThePanelsInOrder_AndStopsAtARefusalOrWhenClosed()
	{
		var log = new List<string>();
		var answer = new TaskCompletionSource<bool>();
		var panels = new IOptionPanel[] { new Panel(log, "first", true), new LatePanel(log, answer.Task), new Panel(log, "last", true) };
		Task<bool> saving = TreeViewOptionsDialog.SaveAsync(panels, CancellationToken.None);
		Assert.False(saving.IsCompleted);
		Assert.Equal(new[] { "first", "late" }, log);
		answer.SetResult(true);
		Assert.True(await saving);
		Assert.Equal(new[] { "first", "late", "last" }, log);

		log.Clear();
		Assert.False(await TreeViewOptionsDialog.SaveAsync(new IOptionPanel[] { new LatePanel(log, Task.FromResult(false)), new Panel(log, "last", true) }, CancellationToken.None));
		Assert.Equal(new[] { "late" }, log);

		log.Clear();
		using var closed = new CancellationTokenSource();
		var held = new TaskCompletionSource<bool>();
		saving = TreeViewOptionsDialog.SaveAsync(new IOptionPanel[] { new LatePanel(log, held.Task), new Panel(log, "last", true) }, closed.Token);
		closed.Cancel();
		held.SetResult(true);
		Assert.False(await saving);
		Assert.Equal(new[] { "late" }, log);
	}
}
