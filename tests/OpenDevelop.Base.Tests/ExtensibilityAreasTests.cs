using System.Threading;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Shell;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The Documents() and Views().Output areas of OpenDevelop.Extensibility over a recording host: argument checks
// happen in the contracts, calls reach the host unchanged, and an output channel's writer forwards in order.
public class ExtensibilityAreasTests
{
	sealed class Host : IExtensibilityHost, IOutputChannelSink
	{
		public readonly List<string> Calls = new();
		public readonly List<string> Written = new();

		public Task<bool> ShowPromptAsync(string message, PromptOptions options, CancellationToken cancellationToken) => Task.FromResult(true);

		public Task OpenDocumentAsync(string path, CancellationToken cancellationToken)
		{
			Calls.Add("open:" + path);
			return Task.CompletedTask;
		}

		public Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken) => Task.FromResult("text of " + path);

		public Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken) =>
			Task.FromResult<IReadOnlyList<string>>(new[] { Full("a.cs") });

		public Task<IOutputChannelSink> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken)
		{
			Calls.Add("channel:" + displayName);
			return Task.FromResult<IOutputChannelSink>(this);
		}

		public void Write(string text)
		{
			lock (Written) Written.Add(text);
		}
	}

	static string Full(string name) => Path.Combine(Path.GetTempPath(), name);

	[Fact]
	public async Task Documents_ForwardFullPaths_AndRejectRelativeOnes()
	{
		var host = new Host();
		var documents = ExtensibilityHosting.CreateExtensibility(host).Documents();

		await documents.OpenDocumentAsync(Full("a.cs"), CancellationToken.None);
		Assert.Equal(new[] { "open:" + Full("a.cs") }, host.Calls);
		Assert.Equal("text of " + Full("a.cs"), await documents.GetDocumentTextAsync(Full("a.cs"), CancellationToken.None));
		Assert.Equal(new[] { Full("a.cs") }, await documents.GetOpenDocumentsAsync(CancellationToken.None));

		await Assert.ThrowsAsync<ArgumentException>(() => documents.OpenDocumentAsync("a.cs", CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentNullException>(() => documents.GetDocumentTextAsync(null!, CancellationToken.None));
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => documents.OpenDocumentAsync(Full("a.cs"), new CancellationToken(true)));
	}

	[Fact]
	public async Task OutputChannel_WritesInOrder_AndStopsAfterDispose()
	{
		var host = new Host();
		var channel = await ExtensibilityHosting.CreateExtensibility(host).Views().Output.CreateOutputChannelAsync("Sample", CancellationToken.None);
		Assert.Equal("Sample", channel.DisplayName);
		Assert.Equal(new[] { "channel:Sample" }, host.Calls);

		channel.Writer.Write("a");
		channel.Writer.WriteLine("b");
		await channel.Writer.WriteLineAsync("c");
		Assert.Equal("ab\nc\n", string.Concat(host.Written));

		channel.Dispose();
		Assert.Throws<ObjectDisposedException>(() => channel.Writer.Write("d"));
		await Assert.ThrowsAsync<ArgumentException>(() => ExtensibilityHosting.CreateExtensibility(host).Views().Output.CreateOutputChannelAsync(" ", CancellationToken.None));
	}
}
