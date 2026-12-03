using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ICSharpCode.AspNetCore;

/// <summary>
/// Locates and validates the Razor language-server payload deployed with OpenDevelop.
/// This deliberately knows nothing about the user's SDK installation or NuGet cache: a
/// payload is usable only when its checked-in manifest describes a file shipped beside the IDE.
/// </summary>
public sealed class RazorLanguageServerPayload
{
	public const string ManifestFileName = "razor-language-server.manifest.json";
	public const int CurrentSchemaVersion = 2;

	readonly string[] arguments;

	RazorLanguageServerPayload(string rootDirectory, string release, string artifactSha256,
		string runtimeIdentifier, string entryPoint, string[] arguments,
		string razorExtension, string designTimeTargets)
	{
		RazorExtension = razorExtension;
		DesignTimeTargets = designTimeTargets;
		RootDirectory = rootDirectory;
		Release = release;
		ArtifactSha256 = artifactSha256;
		RuntimeIdentifier = runtimeIdentifier;
		EntryPoint = entryPoint;
		this.arguments = arguments;
	}

	public string RootDirectory { get; }
	public string Release { get; }
	public string ArtifactSha256 { get; }
	public string RuntimeIdentifier { get; }
	public string EntryPoint { get; }
	public IReadOnlyList<string> Arguments => arguments;

	/// <summary>
	/// Absolute path of the Razor extension assembly, or null when the payload has none. It lives in its own
	/// <c>extensions/&lt;rid&gt;</c> directory, never beside the host assemblies: loaded from the host directory the
	/// extension's load context gets a second copy of Microsoft.CodeAnalysis, the Razor source generator then fails the
	/// host's <c>IIncrementalGenerator</c> type check ("No analyzers found") and every Razor request fails.
	/// </summary>
	public string RazorExtension { get; }

	/// <summary>Absolute path of the server's C# design-time targets (the polyfill that adds .razor files to a project), or null.</summary>
	public string DesignTimeTargets { get; }

	/// <summary>
	/// Loads the payload for <paramref name="runtimeIdentifier"/>. Failure is an expected gate
	/// outcome: callers retain lexical Razor highlighting and report <paramref name="reason"/>,
	/// rather than falling back to a global tool or an SDK directory.
	/// </summary>
	public static bool TryLoad(string rootDirectory, string runtimeIdentifier,
		out RazorLanguageServerPayload payload, out string reason)
	{
		payload = null;
		reason = string.Empty;
		if (string.IsNullOrWhiteSpace(rootDirectory)) {
			reason = "The Razor language-server payload directory is not configured.";
			return false;
		}
		if (string.IsNullOrWhiteSpace(runtimeIdentifier)) {
			reason = "The current runtime identifier is unavailable.";
			return false;
		}

		try {
			var root = Path.GetFullPath(rootDirectory);
			var manifestPath = Path.Combine(root, ManifestFileName);
			if (!File.Exists(manifestPath)) {
				reason = $"Razor language-server manifest was not found at '{manifestPath}'.";
				return false;
			}

			using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
			var manifest = document.RootElement;
			if (manifest.ValueKind != JsonValueKind.Object) {
				reason = "Razor language-server manifest must be a JSON object.";
				return false;
			}
			if (!TryGetInt32(manifest, "schemaVersion", out var schemaVersion) || (schemaVersion != 1 && schemaVersion != CurrentSchemaVersion)) {
				reason = $"Razor language-server manifest schema must be 1 or {CurrentSchemaVersion}.";
				return false;
			}
			if (!TryGetNonEmptyString(manifest, "release", out var release)) {
				reason = "Razor language-server manifest has no release identifier.";
				return false;
			}
			if (!manifest.TryGetProperty("rids", out var rids) || rids.ValueKind != JsonValueKind.Object
				|| !rids.TryGetProperty(runtimeIdentifier, out var runtime)) {
				reason = $"Razor language-server payload does not support runtime '{runtimeIdentifier}'.";
				return false;
			}
			var hashOwner = schemaVersion == 1 ? manifest : runtime;
			if (!TryGetNonEmptyString(hashOwner, "artifactSha256", out var artifactSha256) || !IsSha256(artifactSha256)) {
				reason = $"Razor language-server payload for '{runtimeIdentifier}' has no valid artifact SHA-256.";
				return false;
			}
			if (runtime.ValueKind != JsonValueKind.Object || !TryGetNonEmptyString(runtime, "entryPoint", out var relativeEntryPoint)) {
				reason = $"Razor language-server payload for '{runtimeIdentifier}' has no entry point.";
				return false;
			}
			if (!TryGetArguments(runtime, out var serverArguments, out reason))
				return false;
			if (!ValidateArguments(serverArguments, out reason))
				return false;

			var entryPoint = Path.GetFullPath(Path.Combine(root, relativeEntryPoint));
			if (!IsUnder(entryPoint, Path.Combine(root, "server", runtimeIdentifier))) {
				reason = $"Razor language-server entry point for '{runtimeIdentifier}' escapes its deployed RID directory.";
				return false;
			}
			if (!File.Exists(entryPoint)) {
				reason = $"Razor language-server entry point was not found at '{entryPoint}'.";
				return false;
			}

			string razorExtension = null, designTimeTargets = null;
			var hasExtension = TryGetOptionalString(runtime, "extension", out var relativeExtension);
			var hasTargets = TryGetOptionalString(runtime, "designTimeTargets", out var relativeTargets);
			if ((!hasExtension && runtime.TryGetProperty("extension", out _)) || (!hasTargets && runtime.TryGetProperty("designTimeTargets", out _))) {
				reason = $"Razor language-server payload for '{runtimeIdentifier}' has an 'extension' or 'designTimeTargets' field that is not a non-empty string.";
				return false;
			}
			if (hasExtension != hasTargets) {
				reason = $"Razor language-server payload for '{runtimeIdentifier}' must declare both 'extension' and 'designTimeTargets', or neither.";
				return false;
			}
			if (hasExtension) {
				razorExtension = Path.GetFullPath(Path.Combine(root, relativeExtension));
				designTimeTargets = Path.GetFullPath(Path.Combine(root, relativeTargets));
				if (!IsUnder(razorExtension, Path.Combine(root, "extensions", runtimeIdentifier))) {
					reason = $"Razor extension for '{runtimeIdentifier}' escapes its deployed extensions/{runtimeIdentifier} directory.";
					return false;
				}
				if (!IsUnder(designTimeTargets, Path.Combine(root, "server", runtimeIdentifier))) {
					reason = $"Razor design-time targets for '{runtimeIdentifier}' escape its deployed server/{runtimeIdentifier} directory.";
					return false;
				}
				if (!File.Exists(razorExtension) || !File.Exists(designTimeTargets)) {
					reason = $"Razor extension '{razorExtension}' or design-time targets '{designTimeTargets}' was not found.";
					return false;
				}
			}

			payload = new RazorLanguageServerPayload(root, release, artifactSha256, runtimeIdentifier,
				entryPoint, serverArguments, razorExtension, designTimeTargets);
			return true;
		}
		catch (JsonException ex) {
			reason = "Razor language-server manifest is invalid JSON: " + ex.Message;
			return false;
		}
		catch (IOException ex) {
			reason = "Razor language-server manifest could not be read: " + ex.Message;
			return false;
		}
		catch (UnauthorizedAccessException ex) {
			reason = "Razor language-server manifest could not be read: " + ex.Message;
			return false;
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException) {
			// A malformed path in the root or the entry point (invalid characters, device names) is a rejected payload, not a crash.
			reason = "Razor language-server payload has a malformed path: " + ex.Message;
			return false;
		}
	}

	/// <summary>Creates the isolated stdio launch contract after the caller has selected its SDK host.</summary>
	public ProcessStartInfo CreateStartInfo(string dotnetExecutable, string workspaceDirectory,
		string extensionLogDirectory, int autoLoadProjectMaximum = 500)
	{
		if (string.IsNullOrWhiteSpace(dotnetExecutable) || !Path.IsPathFullyQualified(dotnetExecutable))
			throw new ArgumentException("An absolute selected-SDK dotnet executable is required.", nameof(dotnetExecutable));
		if (!File.Exists(dotnetExecutable))
			throw new FileNotFoundException("The selected-SDK dotnet executable was not found.", dotnetExecutable);
		if (string.IsNullOrWhiteSpace(workspaceDirectory) || !Directory.Exists(workspaceDirectory))
			throw new DirectoryNotFoundException("The Razor workspace directory was not found.");
		if (string.IsNullOrWhiteSpace(extensionLogDirectory))
			throw new ArgumentException("An extension log directory is required.", nameof(extensionLogDirectory));
		if (autoLoadProjectMaximum is < 1 or > 500)
			throw new ArgumentOutOfRangeException(nameof(autoLoadProjectMaximum), "The project-autoload maximum must be between 1 and 500.");

		Directory.CreateDirectory(extensionLogDirectory);
		var info = new ProcessStartInfo(dotnetExecutable) {
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			WorkingDirectory = workspaceDirectory
		};
		info.ArgumentList.Add("exec");
		info.ArgumentList.Add(EntryPoint);
		foreach (var argument in arguments)
			info.ArgumentList.Add(argument);
		if (RazorExtension != null) {
			info.ArgumentList.Add("--extension");
			info.ArgumentList.Add(RazorExtension);
			info.ArgumentList.Add("--csharpDesignTimePath");
			info.ArgumentList.Add(DesignTimeTargets);
		}
		info.ArgumentList.Add("--autoLoadProjects");
		info.ArgumentList.Add(autoLoadProjectMaximum.ToString(System.Globalization.CultureInfo.InvariantCulture));
		info.ArgumentList.Add("--extensionLogDirectory");
		info.ArgumentList.Add(Path.GetFullPath(extensionLogDirectory));

		// The IDE's process can carry these values for its in-process MSBuild. A Razor server must
		// use the explicit selected host above, not a different inherited SDK root.
		foreach (var variable in new[] {
			"DOTNET_ROOT", "DOTNET_ROOT(x86)", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64",
			"DOTNET_HOST_PATH", "MSBuildSDKsPath", "MSBuildExtensionsPath",
			"MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET", "MSBUILD_NUGET_PATH", "MSBuildEnableWorkloadResolver"
		})
			info.Environment.Remove(variable);
		return info;
	}

	static bool TryGetArguments(JsonElement runtime, out string[] arguments, out string reason)
	{
		arguments = Array.Empty<string>();
		reason = string.Empty;
		if (!runtime.TryGetProperty("arguments", out var value) || value.ValueKind != JsonValueKind.Array) {
			reason = "Razor language-server payload has no argument list.";
			return false;
		}
		var result = new List<string>();
		foreach (var item in value.EnumerateArray()) {
			if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString())) {
				reason = "Razor language-server payload contains an invalid argument.";
				return false;
			}
			result.Add(item.GetString()!);
		}
		arguments = result.ToArray();
		return true;
	}

	static bool ValidateArguments(IReadOnlyList<string> arguments, out string reason)
	{
		reason = string.Empty;
		if (!arguments.Contains("--stdio", StringComparer.Ordinal)) {
			reason = "Razor language-server payload must use --stdio.";
			return false;
		}
		if (HasOption(arguments, "--daemon-mode") || HasOption(arguments, "--pipe")) {
			reason = "Razor language-server payload must use an IDE-owned stdio process, not daemon or pipe mode.";
			return false;
		}
		if (HasOption(arguments, "--extension") || HasOption(arguments, "--csharpDesignTimePath")) {
			reason = "Razor language-server payload must declare its extension through the manifest's 'extension' and 'designTimeTargets' fields, not raw arguments.";
			return false;
		}
		if (HasOption(arguments, "--autoLoadProjects") || HasOption(arguments, "--extensionLogDirectory")) {
			reason = "Razor language-server payload must not override IDE-owned project loading or log directories.";
			return false;
		}
		// Exactly one telemetry option: a later "--telemetryLevel all" (or the "=" form) would otherwise re-enable it.
		var telemetry = FindIndex(arguments, "--telemetryLevel");
		var telemetryOptions = arguments.Count(argument => string.Equals(argument, "--telemetryLevel", StringComparison.Ordinal)
			|| argument.StartsWith("--telemetryLevel=", StringComparison.Ordinal));
		if (telemetryOptions != 1 || telemetry < 0 || telemetry + 1 >= arguments.Count || !string.Equals(arguments[telemetry + 1], "off", StringComparison.OrdinalIgnoreCase)) {
			reason = "Razor language-server payload must disable telemetry.";
			return false;
		}
		return true;
	}

	static bool HasOption(IReadOnlyList<string> arguments, string option) =>
		arguments.Any(argument => string.Equals(argument, option, StringComparison.Ordinal)
			|| argument.StartsWith(option + "=", StringComparison.Ordinal));

	static int FindIndex(IReadOnlyList<string> values, string value)
	{
		for (var i = 0; i < values.Count; i++)
			if (string.Equals(values[i], value, StringComparison.Ordinal))
				return i;
		return -1;
	}

	static bool TryGetNonEmptyString(JsonElement objectElement, string propertyName, out string value)
	{
		value = string.Empty;
		if (!objectElement.TryGetProperty(propertyName, out var property) || property.ValueKind != JsonValueKind.String)
			return false;
		value = property.GetString() ?? string.Empty;
		return !string.IsNullOrWhiteSpace(value);
	}

	static bool TryGetOptionalString(JsonElement objectElement, string propertyName, out string value)
	{
		value = string.Empty;
		return objectElement.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
			&& !string.IsNullOrWhiteSpace(value = property.GetString() ?? string.Empty);
	}

	static bool TryGetInt32(JsonElement objectElement, string propertyName, out int value)
	{
		value = 0;
		return objectElement.TryGetProperty(propertyName, out var property) && property.TryGetInt32(out value);
	}

	static bool IsSha256(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);

	static bool IsUnder(string candidate, string root)
	{
		var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
		var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		return candidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison);
	}
}

/// <summary>
/// Mechanical inventory for the language-server closure. This is deliberately not a legal
/// conclusion: it identifies assemblies whose licenses must be reviewed before a payload can be
/// called an OpenDevelop OSS distribution.
/// </summary>
public sealed class RazorLanguageServerPayloadAudit
{
	static readonly HashSet<string> reviewRequiredAssemblyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
		"Microsoft.VisualStudio.Telemetry.dll",
		"Microsoft.VisualStudio.RemoteControl.dll",
		"Microsoft.ServiceHub.Client.dll"
	};

	RazorLanguageServerPayloadAudit(IReadOnlyList<string> reviewRequiredAssemblies)
	{
		ReviewRequiredAssemblies = reviewRequiredAssemblies;
	}

	public IReadOnlyList<string> ReviewRequiredAssemblies { get; }
	public bool RequiresLicenseReview => ReviewRequiredAssemblies.Count != 0;

	/// <summary>
	/// Inventories a declared payload directory. The result is stable and relative to the payload
	/// root, so it can be persisted in release evidence without leaking a build-machine path.
	/// </summary>
	public static RazorLanguageServerPayloadAudit Inspect(RazorLanguageServerPayload payload)
	{
		if (payload == null) throw new ArgumentNullException(nameof(payload));
		var assemblies = Directory.EnumerateFiles(payload.RootDirectory, "*.dll", SearchOption.AllDirectories)
			.Where(path => reviewRequiredAssemblyNames.Contains(Path.GetFileName(path)))
			.Select(path => Path.GetRelativePath(payload.RootDirectory, path).Replace(Path.DirectorySeparatorChar, '/'))
			.OrderBy(path => path, StringComparer.Ordinal)
			.ToArray();
		return new RazorLanguageServerPayloadAudit(assemblies);
	}
}
