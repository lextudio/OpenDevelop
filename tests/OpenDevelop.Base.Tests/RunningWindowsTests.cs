using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop.Workbench;

using Xunit;

namespace OpenDevelop.Base.Tests
{
	/// <summary>A start with files finds the open windows, and the chosen one gets the files.</summary>
	public sealed class RunningWindowsTests : IDisposable
	{
		readonly string folder = Directory.CreateTempSubdirectory("od-windows").FullName;

		public void Dispose() => Directory.Delete(folder, true);

		[Fact]
		public async Task TheChosenWindowGetsTheFiles()
		{
			var running = new RunningWindows(folder, folder);
			using var closed = new CancellationTokenSource();
			var first = new ConcurrentQueue<string>();
			var second = new ConcurrentQueue<string>();
			// Not numbers of processes: the pipes only have to differ.
			var servers = new[] {
				running.ServeAsync(1000000001, () => ("Shop - OpenDevelop", 1), files => Array.ForEach(files, first.Enqueue), closed.Token),
				running.ServeAsync(1000000002, () => ("OpenDevelop", 2), files => Array.ForEach(files, second.Enqueue), closed.Token)
			};

			var windows = await running.FindAsync(Environment.ProcessId);
			Assert.Equal(new[] { "OpenDevelop", "Shop - OpenDevelop" }, windows.Select(window => window.Title));
			Assert.True(await running.OpenAsync(1000000001, new[] { "/a b/ü.cs", "/c.txt" }));
			Assert.Equal(new[] { "/a b/ü.cs", "/c.txt" }, first);
			Assert.Empty(second);
			// Another copy of the program has windows of its own.
			Assert.Empty(await new RunningWindows(folder, folder + "2").FindAsync(Environment.ProcessId));

			closed.Cancel();
			await Task.WhenAll(servers);
			Assert.Empty(await running.FindAsync(Environment.ProcessId));
			Assert.False(await running.OpenAsync(1000000001, new[] { "/c.txt" }));
		}

		[Fact]
		public async Task AWindowThatIsGoneIsNotOffered()
		{
			var running = new RunningWindows(folder, folder);
			using var closed = new CancellationTokenSource();
			var server = running.ServeAsync(1000000003, () => ("", 0), _ => { }, closed.Token);
			closed.Cancel();
			await server;
			var file = Path.Combine(Directory.GetDirectories(folder).Single(), "1000000004");
			File.WriteAllText(file, "");

			Assert.Empty(await running.FindAsync(Environment.ProcessId));
			Assert.False(File.Exists(file));
		}
	}
}
