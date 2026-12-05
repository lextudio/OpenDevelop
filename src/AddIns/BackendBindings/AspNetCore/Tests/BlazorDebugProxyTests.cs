using System.Text.Json;
using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class BlazorDebugProxyTests
{
	[Fact]
	public void Resolves_only_the_restored_net11_webassembly_pack()
	{
		var root = Path.Combine(Path.GetTempPath(), "blazor-proxy-test-" + Guid.NewGuid().ToString("N"));
		try {
			var package = Path.Combine(root, "packages", "microsoft.net.sdk.webassembly.pack", "11.0.0");
			var host = Path.Combine(package, "WasmAppHost", "BrowserDebugHost.dll");
			Directory.CreateDirectory(Path.GetDirectoryName(host)!);
			File.WriteAllText(host, "");
			Directory.CreateDirectory(Path.Combine(root, "obj"));
			var assets = Path.Combine(root, "obj", "project.assets.json");
			void Write(string framework) => File.WriteAllText(assets, JsonSerializer.Serialize(new {
				targets = new Dictionary<string, object> { [framework] = new { } },
				libraries = new Dictionary<string, object> { ["Microsoft.NET.Sdk.WebAssembly.Pack/11.0.0"] = new { path = "microsoft.net.sdk.webassembly.pack/11.0.0" } },
				packageFolders = new Dictionary<string, object> { [Path.Combine(root, "packages")] = new { } }
			}));
			Write("net10.0");
			Assert.Equal(10, BlazorDebugProxy.TargetMajor(root));
			Assert.Null(BlazorDebugProxy.Resolve(root));
			Write("net11.0");
			Assert.Equal(11, BlazorDebugProxy.TargetMajor(root));
			Assert.Equal(host, BlazorDebugProxy.Resolve(root));
			File.WriteAllText(assets, JsonSerializer.Serialize(new {
				targets = new Dictionary<string, object> { ["net10.0"] = new { }, ["net11.0"] = new { } },
				libraries = new Dictionary<string, object> { ["Microsoft.NET.Sdk.WebAssembly.Pack/11.0.0"] = new { path = "microsoft.net.sdk.webassembly.pack/11.0.0" } },
				packageFolders = new Dictionary<string, object> { [Path.Combine(root, "packages")] = new { } }
			}));
			Assert.Equal(0, BlazorDebugProxy.TargetMajor(root));
			Assert.Equal(10, BlazorDebugProxy.TargetMajor(root, "net10.0"));
			Assert.Equal(11, BlazorDebugProxy.TargetMajor(root, "net11.0"));
			File.Delete(host);
			Assert.Null(BlazorDebugProxy.Resolve(root));
		} finally { Directory.Delete(root, true); }
	}

	[Theory]
	[InlineData(false, 0, null, false, BlazorDebugProxy.Route.NotBlazor)]
	[InlineData(true, 0, null, false, BlazorDebugProxy.Route.UnsupportedStandalone)]
	[InlineData(true, 0, null, true, BlazorDebugProxy.Route.UnsupportedStandalone)]
	[InlineData(true, 10, null, false, BlazorDebugProxy.Route.DevServerProxy)]
	[InlineData(false, 10, null, false, BlazorDebugProxy.Route.DevServerProxy)]
	[InlineData(false, 0, null, true, BlazorDebugProxy.Route.DevServerProxy)]
	[InlineData(true, 11, null, false, BlazorDebugProxy.Route.ProxyMissing)]
	[InlineData(false, 11, null, true, BlazorDebugProxy.Route.ProxyMissing)]
	[InlineData(true, 11, "/p/BrowserDebugHost.dll", false, BlazorDebugProxy.Route.DirectProxy)]
	[InlineData(false, 11, "/p/BrowserDebugHost.dll", true, BlazorDebugProxy.Route.DirectProxy)]
	public void TheRouteFollowsTheRestoredTargetMajor(bool standalone, int major, string? proxy, bool inspectUri, BlazorDebugProxy.Route expected)
		=> Assert.Equal(expected, BlazorDebugProxy.Choose(standalone, major, proxy, inspectUri));

	[Fact]
	public void UnsupportedTargetsAndMissingAssetsAreNotBlazorWebAssembly()
	{
		var root = Path.Combine(Path.GetTempPath(), "blazor-proxy-test-" + Guid.NewGuid().ToString("N"));
		try {
			Directory.CreateDirectory(Path.Combine(root, "obj"));
			Assert.Equal(0, BlazorDebugProxy.TargetMajor(root));
			var assets = Path.Combine(root, "obj", "project.assets.json");
			string Json(string target, string library) => JsonSerializer.Serialize(new {
				targets = new Dictionary<string, object> { [target] = new { } },
				libraries = new Dictionary<string, object> { [library] = new { path = "x" } },
				packageFolders = new Dictionary<string, object>()
			});
			File.WriteAllText(assets, Json("net9.0", "Microsoft.NET.Sdk.WebAssembly.Pack/9.0.0"));
			Assert.Equal(0, BlazorDebugProxy.TargetMajor(root));
			File.WriteAllText(assets, Json("net10.0", "Newtonsoft.Json/13.0.1"));
			Assert.Equal(0, BlazorDebugProxy.TargetMajor(root));
			File.WriteAllText(assets, Json("net10.0/browser-wasm", "Microsoft.AspNetCore.Components.WebAssembly.DevServer/10.0.0"));
			Assert.Equal(10, BlazorDebugProxy.TargetMajor(root));
		} finally { Directory.Delete(root, true); }
	}

	[Theory]
	[InlineData("")]                                   // truncated to nothing by an interrupted restore
	[InlineData("{\"targets\": {\"net11.0\": {}")]     // cut off mid-write
	[InlineData("not json")]
	[InlineData("[]")]                                  // valid JSON, wrong root kind
	[InlineData("{\"targets\": [], \"libraries\": {\"Microsoft.NET.Sdk.WebAssembly.Pack/11.0.0\": {}}, \"packageFolders\": {}}")]
	public void ACorruptAssetsFileIsTreatedAsNotRestored(string content)
	{
		var root = Path.Combine(Path.GetTempPath(), "blazor-proxy-test-" + Guid.NewGuid().ToString("N"));
		try {
			Directory.CreateDirectory(Path.Combine(root, "obj"));
			File.WriteAllText(Path.Combine(root, "obj", "project.assets.json"), content);
			Assert.Equal(0, BlazorDebugProxy.TargetMajor(root));
			Assert.Equal(0, BlazorDebugProxy.TargetMajor(root, "net11.0"));
			Assert.Null(BlazorDebugProxy.Resolve(root));
		} finally { Directory.Delete(root, true); }
	}

	[Fact]
	public void AWrongKindOfPackagePathResolvesNoProxyButKeepsTheTarget()
	{
		var root = Path.Combine(Path.GetTempPath(), "blazor-proxy-test-" + Guid.NewGuid().ToString("N"));
		try {
			Directory.CreateDirectory(Path.Combine(root, "obj"));
			File.WriteAllText(Path.Combine(root, "obj", "project.assets.json"),
				"{\"targets\": {\"net11.0\": {}}, \"libraries\": {\"Microsoft.NET.Sdk.WebAssembly.Pack/11.0.0\": {\"path\": 5}}, \"packageFolders\": {\"/x\": {}}}");
			Assert.Equal(11, BlazorDebugProxy.TargetMajor(root));
			Assert.Null(BlazorDebugProxy.Resolve(root)); // reported to the user as a missing .NET 11 proxy
		} finally { Directory.Delete(root, true); }
	}
}
