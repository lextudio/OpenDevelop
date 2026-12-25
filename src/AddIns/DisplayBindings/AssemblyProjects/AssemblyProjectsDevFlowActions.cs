#nullable enable
using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>DevFlow actions for the integration tests.</summary>
	[DevFlowUIThread]
	public static class AssemblyProjectsDevFlowActions
	{
		[DevFlowAction("od.assembly-project.open", Description = "Open an assembly as a read-only project; does not wait for the decompiling")]
		public static async Task<string> OpenAsync(string path)
		{
			await OpenAssemblies.OpenAsync(path, remember: true);
			return Status();
		}

		[DevFlowAction("od.assembly-project.navigate", Description = "Show a member of an assembly by its metadata token (hexadecimal), at an IL offset unless that is negative")]
		public static async Task<string> NavigateAsync(string path, string token, int ilOffset = -1)
			=> JsonSerializer.Serialize(new { shown = await OpenAssemblies.NavigateToAsync(path, Convert.ToInt32(token, 16), ilOffset < 0 ? null : ilOffset) });

		[DevFlowAction("od.assembly-project.status", Description = "The assemblies open as projects and how far each is decompiled")]
		public static string Status() => JsonSerializer.Serialize(new {
			assemblies = OpenAssemblies.Items.Select(entry => new {
				name = entry.Project.Name, folder = entry.Assembly.Folder, files = entry.Assembly.Files.Count, done = entry.Progress.Done,
				completed = entry.Decompiling.IsCompleted, loaded = entry.Project.Snapshot != null, failed = entry.Failures.Count,
				milliseconds = (long)entry.Elapsed.TotalMilliseconds,
			}),
		});

		[DevFlowAction("od.assembly-project.memory", Description = "Collect twice with the finalizers in between, then report the managed heap of the IDE in bytes: live, and committed by the collector")]
		public static async Task<string> MemoryAsync()
		{
			await Task.Run(() => {
				GC.Collect();
				GC.WaitForPendingFinalizers();
				GC.Collect();
			});
			var info = GC.GetGCMemoryInfo();
			return JsonSerializer.Serialize(new { live = info.HeapSizeBytes - info.FragmentedBytes, heap = info.HeapSizeBytes, committed = info.TotalCommittedBytes });
		}

		[DevFlowAction("od.assembly-project.compare", Description = "Compare the public API of two assemblies, as the command in the menu of an open assembly does")]
		public static async Task<string> CompareAsync(string path, string other)
		{
			await CompareAssembliesCommand.CompareAsync(path, other);
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.assembly-project.set-target-framework", Description = "What the dialog of that name does for an open assembly; the name is as .NETCoreApp,Version=v8.0, and an empty one resets it")]
		public static async Task<string> SetTargetFrameworkAsync(string path, string frameworkName)
		{
			await TargetFrameworks.SelectAndReopenAsync(path, frameworkName.Length == 0 ? null : frameworkName);
			return Status();
		}

		[DevFlowAction("od.assembly-project.close", Description = "Close an assembly project by its name (such as \"Newtonsoft.Json 13.0.3\")")]
		public static async Task<string> Close(string name)
			=> JsonSerializer.Serialize(new { closed = OpenAssemblies.Items.FirstOrDefault(entry => entry.Project.Name == name) is { } entry && await OpenAssemblies.CloseAsync(entry) });
	}
}
