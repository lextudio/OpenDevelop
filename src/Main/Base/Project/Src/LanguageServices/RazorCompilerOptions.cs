#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
    /// <summary>
    /// The Razor source generator writes nothing for a file that the compiler's options do not name. The file with the
    /// options comes from the build: a new or cleaned project has none, and a new .razor file is not in it. Every component
    /// would be an unknown type in the C# of the project until the next build.
    /// </summary>
    static class RazorCompilerOptions
    {
        internal const string FileNameEnd = ".GeneratedMSBuildEditorConfig.editorconfig";

        // What the last run was for, and whether it left a file: one that did not help is not repeated.
        static readonly ConcurrentDictionary<string, (string Inputs, bool Written)> runs = new(StringComparer.Ordinal);

        /// <summary>Has the options file written when it does not name all Razor files of <paramref name="snapshot"/>.</summary>
        internal static void Ensure(IProject project, LanguageServiceProjectSnapshot snapshot)
        {
            if (project is MSBuildBasedProject { IsBuiltByDotNet: true } msbuildProject && SD.GetService<IMSBuildEngine>() is ICompilerOptionsFileWriter writer)
                Ensure(snapshot, () => writer.WriteCompilerOptionsFile(msbuildProject, snapshot.TargetFramework));
        }

        internal static void Ensure(LanguageServiceProjectSnapshot snapshot, Action write)
        {
            var razorFiles = snapshot.AdditionalFileNames.Where(LanguageServiceProjectSnapshot.IsRazorFile).ToArray();
            var optionsFile = snapshot.AnalyzerConfigFileNames.FirstOrDefault(path => path.EndsWith(FileNameEnd, StringComparison.OrdinalIgnoreCase));
            if (razorFiles.Length == 0 || optionsFile is null || NamesAll(optionsFile, razorFiles))
                return;
            // Without references the project is not restored yet; the restore makes a new snapshot.
            if (snapshot.MetadataReferenceFileNames.Count == 0)
                return;
            var assets = new FileInfo(Path.Combine(Path.GetDirectoryName(snapshot.ProjectFileName)!, "obj", "project.assets.json"));
            var inputs = string.Join("|", razorFiles) + "|" + (assets.Exists ? assets.LastWriteTimeUtc.Ticks : 0);
            if (runs.TryGetValue(optionsFile, out var last) && last.Inputs == inputs && last.Written == File.Exists(optionsFile))
                return;
            write();
            runs[optionsFile] = (inputs, File.Exists(optionsFile));
        }

        /// <summary>The sections of the file are the paths, with slashes also on Windows.</summary>
        internal static bool NamesAll(string optionsFile, IEnumerable<string> razorFiles)
        {
            if (!File.Exists(optionsFile))
                return false;
            try
            {
                var sections = File.ReadLines(optionsFile).Where(line => line.StartsWith('[') && line.EndsWith(']'))
                    .Select(line => line[1..^1].Replace("\\", "")).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return razorFiles.All(path => sections.Contains(path.Replace('\\', '/')));
            }
            catch (IOException)
            {
                return true; // a build writes it now
            }
        }
    }
}
