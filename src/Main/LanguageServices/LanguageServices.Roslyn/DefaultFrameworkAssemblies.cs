#nullable enable
using System;
using System.IO;
using System.Linq;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
    /// <summary>The framework that loose files, and projects whose references are not resolved yet, are compiled against.</summary>
    public static class DefaultFrameworkAssemblies
    {
        /// <param name="runtimeAssembly">Where the running .NET's core library is; empty when it is not a file (in an Android package).</param>
        /// <param name="dotnetRoot">The .NET SDK's folder, whose newest reference assemblies are the substitute then.</param>
        public static string[] Find(string? runtimeAssembly, string? dotnetRoot)
        {
            if (!string.IsNullOrEmpty(runtimeAssembly))
                return Directory.GetFiles(Path.GetDirectoryName(runtimeAssembly)!, "*.dll").Where(IsManagedAssembly).ToArray();
            if (string.IsNullOrEmpty(dotnetRoot))
                return Array.Empty<string>();
            var packs = new DirectoryInfo(Path.Combine(dotnetRoot, "packs", "Microsoft.NETCore.App.Ref"));
            if (!packs.Exists)
                return Array.Empty<string>();
            return packs.GetDirectories()
                .OrderByDescending(pack => Version.TryParse(pack.Name.Split('-')[0], out var version) ? version : new Version(0, 0))
                .Select(pack => new DirectoryInfo(Path.Combine(pack.FullName, "ref")))
                .Where(folder => folder.Exists)
                .SelectMany(folder => folder.GetDirectories("net*"))
                .Select(folder => Directory.GetFiles(folder.FullName, "*.dll"))
                .FirstOrDefault(files => files.Length > 0) ?? Array.Empty<string>();
        }

        // On Windows the folder also holds native DLLs, which the compiler rejects (CS0009).
        static bool IsManagedAssembly(string path)
        {
            using var stream = File.OpenRead(path);
            using var reader = new System.Reflection.PortableExecutable.PEReader(stream);
            return reader.HasMetadata;
        }
    }
}
