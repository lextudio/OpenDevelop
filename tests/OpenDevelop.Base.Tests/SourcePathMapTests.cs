using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Debugger.AddIn.Service.Dap;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Source paths the debug adapter reports, in a project opened through a symbolic link.</summary>
public sealed class SourcePathMapTests : IDisposable
{
	// Windows lets only privileged users create links, and the temp folder itself goes through one on macOS
	readonly string root = Directory.CreateTempSubdirectory("od-source-path-").FullName;
	readonly string realFile;
	readonly string linkFolder;

	public SourcePathMapTests()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a symbolic link needs a privilege on Windows");
		if (OperatingSystem.IsMacOS() && root.StartsWith("/var/", StringComparison.Ordinal))
			root = "/private" + root;
		string realFolder = Directory.CreateDirectory(Path.Combine(root, "real", "App")).FullName;
		realFile = Path.Combine(realFolder, "Program.cs");
		File.WriteAllText(realFile, "");
		Directory.CreateSymbolicLink(Path.Combine(root, "link"), "real");
		linkFolder = Path.Combine(root, "link", "App");
	}

	public void Dispose() => Directory.Delete(root, recursive: true);

	[Fact]
	public void AFileInALinkedFolder_GetsTheFoldersOwnName()
	{
		var map = new SourcePathMap(new[] { linkFolder });
		string linkFile = Path.Combine(linkFolder, "Program.cs");

		Assert.Equal(linkFile, map.ToIdePath(realFile));
		Assert.Equal(linkFile, map.ToIdePath(linkFile));
	}

	[Fact]
	public void AFolderWithoutLinks_KeepsThePath()
	{
		var map = new SourcePathMap(new[] { Path.GetDirectoryName(realFile)!, linkFolder });
		map.AddFile(Path.Combine(linkFolder, "Program.cs"));

		Assert.Equal(realFile, map.ToIdePath(realFile));
	}

	[Fact]
	public void PathsOutsideTheFolder_AreKept()
	{
		var map = new SourcePathMap(new[] { linkFolder });

		foreach (string? path in new[] { null, "", "Program.cs", "/_/src/Library.cs", Path.Combine(root, "real", "App2", "Program.cs"), Path.Combine(root, "real", "App", "Gone.cs") })
			Assert.Equal(path, map.ToIdePath(path!));
	}

	[Fact]
	public void ALinkedFile_GetsTheNameItsBreakpointHas()
	{
		string shared = Path.Combine(root, "Shared.cs");
		File.CreateSymbolicLink(shared, realFile);
		var map = new SourcePathMap(new[] { Path.Combine(root, "other") });
		Assert.Equal(realFile, map.ToIdePath(realFile));

		map.AddFile(shared);

		Assert.Equal(shared, map.ToIdePath(realFile));
	}

	[Fact]
	public async Task StackFramesAndLoadedSources_UseTheIdesPath()
	{
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		var server = Task.Run(async () => {
			using var peer = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
			using var stream = peer.GetStream();
			using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
			int sequence = 0;
			while (await reader.ReadLineAsync() is string header) {
				var chars = new char[int.Parse(header["Content-Length:".Length..].Trim())];
				await reader.ReadLineAsync();
				await reader.ReadBlockAsync(chars, 0, chars.Length);
				var request = JsonNode.Parse(new string(chars))!.AsObject();
				string command = request["command"]!.GetValue<string>();
				JsonObject Source() => new() { ["path"] = realFile };
				var body = command switch {
					"stackTrace" => new JsonObject { ["stackFrames"] = new JsonArray(new JsonObject { ["id"] = 1, ["name"] = "Main", ["line"] = 1, ["source"] = Source() }) },
					"loadedSources" => new JsonObject { ["sources"] = new JsonArray(Source()) },
					_ => new JsonObject()
				};
				byte[] bytes = Encoding.UTF8.GetBytes(new JsonObject {
					["seq"] = ++sequence, ["type"] = "response", ["request_seq"] = request["seq"]!.GetValue<int>(),
					["success"] = true, ["command"] = command, ["body"] = body
				}.ToJsonString());
				await stream.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n"));
				await stream.WriteAsync(bytes);
			}
		}, TestContext.Current.CancellationToken);
		using var session = new DapSession { SourcePaths = new SourcePathMap(new[] { linkFolder }) };
		await session.StartRemoteAsync("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, null!, TestContext.Current.CancellationToken);
		string expected = Path.Combine(linkFolder, "Program.cs");

		Assert.Equal(expected, Assert.Single(await session.GetStackFramesAsync(1)).FilePath);
		Assert.Equal(expected, Assert.Single(await session.GetLoadedSourcesAsync()));
	}
}
