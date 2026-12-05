using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ICSharpCode.AspNetCore;

/// <summary>Finds the .NET 11 browser debugger in a project's restored WebAssembly SDK pack.</summary>
public static class BlazorDebugProxy
{
	/// <summary>How a debug start of a Blazor project proceeds.</summary>
	public enum Route
	{
		/// <summary>Not a Blazor WebAssembly start: the ordinary managed launch.</summary>
		NotBlazor,
		/// <summary>Standalone project that is not restored for .NET 10 or 11.</summary>
		UnsupportedStandalone,
		/// <summary>.NET 11 target whose restored debug proxy is missing.</summary>
		ProxyMissing,
		/// <summary>.NET 11: the restored SDK proxy drives the browser directly.</summary>
		DirectProxy,
		/// <summary>.NET 10 or an inspect-URI profile: the dev server's debug proxy or the page's JavaScript.</summary>
		DevServerProxy,
	}

	/// <summary>Chooses the debug route from the project's shape, the restored target major and the resolved proxy.</summary>
	public static Route Choose(bool standalone, int targetMajor, string proxy, bool hasInspectUri)
	{
		if (!(standalone || targetMajor != 0 || hasInspectUri)) return Route.NotBlazor;
		if (standalone && targetMajor == 0) return Route.UnsupportedStandalone;
		if (targetMajor == 11) return proxy == null ? Route.ProxyMissing : Route.DirectProxy;
		return Route.DevServerProxy;
	}

	/// <summary>Returns the restored WebAssembly target's supported major version, or zero.</summary>
	public static int TargetMajor(string projectDirectory, string targetFramework = null)
	{
		using var document = ReadAssets(projectDirectory);
		if (document == null) return 0;
		try {
			return TargetMajor(document.RootElement, targetFramework);
		} catch (InvalidOperationException) {
			return 0; // a property of the wrong JSON kind: not a usable restore
		}
	}

	static int TargetMajor(JsonElement root, string targetFramework)
	{
		if (!root.TryGetProperty("targets", out var targets) || !root.TryGetProperty("libraries", out var libraries)
			|| !libraries.EnumerateObject().Any(p => p.Name.StartsWith("Microsoft.NET.Sdk.WebAssembly.Pack/", StringComparison.OrdinalIgnoreCase)
				|| p.Name.StartsWith("Microsoft.AspNetCore.Components.WebAssembly.DevServer/", StringComparison.OrdinalIgnoreCase))) return 0;
		int major = 0;
		foreach (var target in targets.EnumerateObject()) {
			var name = target.Name.Split('/')[0];
			if (targetFramework != null && !name.Equals(targetFramework, StringComparison.OrdinalIgnoreCase)) continue;
			int candidate = name.Equals("net11.0", StringComparison.OrdinalIgnoreCase) ? 11 : name.Equals("net10.0", StringComparison.OrdinalIgnoreCase) ? 10 : 0;
			if (candidate != 0 && major != 0 && major != candidate) return 0;
			if (candidate != 0) major = candidate;
		}
		return major;
	}

	public static string Resolve(string projectDirectory)
	{
		using var document = ReadAssets(projectDirectory);
		if (document == null) return null;
		try {
			return Resolve(document.RootElement);
		} catch (InvalidOperationException) {
			return null;
		}
	}

	/// <summary>
	/// Parses obj/project.assets.json, or returns null when it is missing, unreadable or not valid JSON (a restore that was
	/// interrupted or is being rewritten): the project is then treated as not restored instead of failing F5 with an exception.
	/// </summary>
	static JsonDocument ReadAssets(string projectDirectory)
	{
		var assets = Path.Combine(projectDirectory, "obj", "project.assets.json");
		if (!File.Exists(assets)) return null;
		try {
			return JsonDocument.Parse(File.ReadAllText(assets));
		} catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException) {
			return null;
		}
	}

	static string Resolve(JsonElement root)
	{
		if (!root.TryGetProperty("targets", out var targets) || !targets.EnumerateObject().Any(t => t.Name == "net11.0" || t.Name.StartsWith("net11.0/", StringComparison.OrdinalIgnoreCase))
			|| !root.TryGetProperty("libraries", out var libraries) || !root.TryGetProperty("packageFolders", out var folders)) return null;
		var package = libraries.EnumerateObject().FirstOrDefault(p => p.Name.StartsWith("Microsoft.NET.Sdk.WebAssembly.Pack/11.", StringComparison.OrdinalIgnoreCase));
		if (package.Equals(default(JsonProperty)) || !package.Value.TryGetProperty("path", out var path)) return null;
		foreach (var folder in folders.EnumerateObject()) {
			var candidate = Path.Combine(folder.Name, path.GetString().Replace('/', Path.DirectorySeparatorChar), "WasmAppHost", "BrowserDebugHost.dll");
			if (File.Exists(candidate)) return Path.GetFullPath(candidate);
		}
		return null;
	}
}
