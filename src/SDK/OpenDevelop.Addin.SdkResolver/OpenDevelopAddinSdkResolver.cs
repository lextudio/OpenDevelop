using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Build.Framework;

namespace OpenDevelop.Addin.SdkResolver;

public sealed class OpenDevelopAddinSdkResolver : Microsoft.Build.Framework.SdkResolver
{
    public override string Name => "OpenDevelop Addin SDK Resolver";
    public override int Priority => 5000;

    public override SdkResult Resolve(SdkReference sdkReference, SdkResolverContext context, SdkResultFactory factory)
    {
        if (!string.Equals(sdkReference.Name, "OpenDevelop.Addin.Sdk", StringComparison.OrdinalIgnoreCase))
            return ResolveOtherSdk(sdkReference.Name, factory);

        // Installed layout: Contents/MacOS/SdkResolvers/<this resolver>/ followed by
        // Contents/MacOS/Sdks/OpenDevelop.Addin.Sdk/Sdk.
        var resolverDirectory = Path.GetDirectoryName(typeof(OpenDevelopAddinSdkResolver).Assembly.Location)!;
        var sdkPath = Path.GetFullPath(Path.Combine(resolverDirectory, "..", "..", "Sdks", "OpenDevelop.Addin.Sdk", "Sdk"));
        if (!Directory.Exists(sdkPath))
            return factory.IndicateFailure(new[] { $"Installed OpenDevelop Addin SDK was not found at '{sdkPath}'." }, null);

        return factory.IndicateSuccess(sdkPath, null, null);
    }

    // The IDE names the folders of its enabled add-ins. A build from the command line that uses this resolver has no such list
    // and gets those of the add-ins that came with the IDE, such as LeXtudio.Translation.Sdk of the Translator.
    static SdkResult ResolveOtherSdk(string name, SdkResultFactory factory)
    {
        string roots = Environment.GetEnvironmentVariable(AddInSdksVariable);
        if (!string.IsNullOrWhiteSpace(roots))
            return ResolveAddInSdk(name, roots, factory);
        string application = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(OpenDevelopAddinSdkResolver).Assembly.Location)!, "..", ".."));
        string path = FindAddInSdk(name, FindInstalledRoots(application));
        return path != null ? factory.IndicateSuccess(path, null, null) : ResolveAddInSdk(name, null, factory);
    }

    /// <summary>The Sdks folders of the add-ins below AddIns/ of an installed IDE (AddIns/&lt;Category&gt;/&lt;AddIn&gt;/Sdks), as <see cref="AddInSdksVariable"/> lists them.</summary>
    public static string FindInstalledRoots(string application)
    {
        string addIns = Path.Combine(application, "AddIns");
        // A source build runs in src/Main/SharpDevelop/bin/<Configuration>/<framework>, and its add-ins are at the root of the checkout.
        if (!Directory.Exists(addIns))
            addIns = Path.GetFullPath(Path.Combine(application, "..", "..", "..", "..", "..", "..", "AddIns"));
        if (!Directory.Exists(addIns))
            return "";
        var roots = new List<string>();
        foreach (string category in Directory.GetDirectories(addIns))
            foreach (string addIn in Directory.GetDirectories(category))
                if (Directory.Exists(Path.Combine(addIn, "Sdks")))
                    roots.Add(Path.Combine(addIn, "Sdks"));
        roots.Sort(StringComparer.Ordinal);
        return string.Join(Path.PathSeparator.ToString(), roots);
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
        foreach (string root in roots.Split(new[] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries).Select(entry => entry.Trim())) {
            if (!IsFullyQualified(root))
                continue;
            string sdk = Path.Combine(root, name, "Sdk");
            if (File.Exists(Path.Combine(sdk, "Sdk.props")))
                return Path.GetFullPath(sdk);
        }
        return null;
    }

    // Path.IsPathFullyQualified, which .NET Framework does not have: \folder and C:folder depend on the current drive or folder.
    static bool IsFullyQualified(string path) => Path.DirectorySeparatorChar == '/' ? path.StartsWith("/")
        : path.StartsWith(@"\\") || path.Length > 2 && path[1] == ':' && path[2] is '\\' or '/';
}
