using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Build.Framework;

namespace OpenDevelop.Addin.SdkResolver;

public sealed class OpenDevelopAddinSdkResolver : Microsoft.Build.Framework.SdkResolver
{
    public override string Name => "OpenDevelop Addin SDK Resolver";
    public override int Priority => 5000;

    public override SdkResult Resolve(SdkReference sdkReference, SdkResolverContext context, SdkResultFactory factory)
    {
        if (!string.Equals(sdkReference.Name, "OpenDevelop.Addin.Sdk", StringComparison.OrdinalIgnoreCase))
            return ResolveAddInSdk(sdkReference.Name, Environment.GetEnvironmentVariable(AddInSdksVariable), factory);

        // Installed layout: Contents/MacOS/SdkResolvers/<this resolver>/ followed by
        // Contents/MacOS/Sdks/OpenDevelop.Addin.Sdk/Sdk.
        var resolverDirectory = Path.GetDirectoryName(typeof(OpenDevelopAddinSdkResolver).Assembly.Location)!;
        var sdkPath = Path.GetFullPath(Path.Combine(resolverDirectory, "..", "..", "Sdks", "OpenDevelop.Addin.Sdk", "Sdk"));
        if (!Directory.Exists(sdkPath))
            return factory.IndicateFailure(new[] { $"Installed OpenDevelop Addin SDK was not found at '{sdkPath}'." }, null);

        return factory.IndicateSuccess(sdkPath, null, null);
    }

    /// <summary>
    /// The add-ins' Sdks folders, separated by the path separator, that the IDE sets (ICSharpCode.SharpDevelop.Project
    /// .AddInMSBuildSdks): an add-in ships an MSBuild SDK as Sdks/&lt;Name&gt;/Sdk/Sdk.props beside its manifest.
    /// </summary>
    public const string AddInSdksVariable = "OPENDEVELOP_ADDIN_SDKS";

    /// <summary>The first add-in SDK named <paramref name="name"/>; no result (not an error) when none ships it.</summary>
    public static SdkResult ResolveAddInSdk(string name, string roots, SdkResultFactory factory)
    {
        string path = FindAddInSdk(name, roots);
        if (path != null)
            return factory.IndicateSuccess(path, null, null);
        // Outside the IDE (no add-in folders) this resolver has nothing to say about other SDKs.
        return string.IsNullOrWhiteSpace(roots)
            ? factory.IndicateFailure(null, (IEnumerable<string>)null)
            : factory.IndicateFailure(new[] { $"No installed OpenDevelop add-in ships the SDK '{name}' (searched {roots})." }, null);
    }

    /// <summary>The Sdk folder of the first root that has &lt;name&gt;/Sdk/Sdk.props; null when none has.</summary>
    public static string FindAddInSdk(string name, string roots)
    {
        if (string.IsNullOrWhiteSpace(roots) || string.IsNullOrWhiteSpace(name)
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
            return null;
        foreach (string root in roots.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
            if (!Path.IsPathFullyQualified(root))
                continue;
            string sdk = Path.Combine(root, name, "Sdk");
            if (File.Exists(Path.Combine(sdk, "Sdk.props")))
                return Path.GetFullPath(sdk);
        }
        return null;
    }
}
