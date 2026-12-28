// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System;
using System.Linq;
using System.Reflection;
using ICSharpCode.Core;
using NuGet.Versioning;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>The design hosts draw every OpenAvalon project with the OpenAvalon of the IDE. That has nothing of what a newer version
/// brought, so a project that uses a newer one is not designed at all, and the user is asked to update the IDE.</summary>
public static class OpenAvalonVersion
{
	/// <summary>The version that the IDE and its design hosts are built with.</summary>
	public static string OfTheIde { get; } = typeof(OpenAvalonVersion).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
		.FirstOrDefault(item => item.Key == "OpenAvalonVersion")?.Value ?? "";

	/// <summary>The project's version when it is newer than the one of the IDE, otherwise null, also when it is not known.</summary>
	/// <param name="evaluatedProperty">Gives the value of a property of the project.</param>
	public static string? NewerThanTheIde(Func<string, string?>? evaluatedProperty) => Newer(evaluatedProperty?.Invoke("OpenAvalonSdkVersion"), OfTheIde);

	internal static string? Newer(string? project, string ide)
		=> SemanticVersion.TryParse(project?.Trim() ?? "", out var used) && SemanticVersion.TryParse(ide, out var own)
			&& VersionComparer.VersionRelease.Compare(used, own) > 0 ? used.ToNormalizedString() : null;

	/// <summary>What the design view shows for such a project.</summary>
	public static string UpdateMessage(string projectVersion)
		=> string.Format(ResourceService.GetString("Designer.OpenAvalonIsNewer"), projectVersion, OfTheIde);
}
