using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using RoslynProjectId = Microsoft.CodeAnalysis.ProjectId;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
    /// <summary>
    /// C# file-based apps (<c>dotnet run app.cs</c>, doc/technotes/file-based-apps.md) opened as loose files. Each gets a
    /// project of its own, shaped like the SDK's implicit project as far as this service can tell without building it:
    /// an executable (its top-level statements are the entry point), the <c>FileBasedProgram</c> parser feature (so
    /// <c>#!</c> and <c>#:</c> lines are directives, not CS9314/CS9298), the SDK's implicit usings and nullable
    /// annotations. It holds the app alone, as the SDK compiles only the entry file. Until the app has been built its
    /// references are the .NET this host runs on; once <c>dotnet build</c> or <c>dotnet run</c> has built it, the project
    /// takes the compiler arguments that build used (<see cref="ApplyFileBasedProgramBuild"/>), so the packages, projects
    /// and SDKs its <c>#:</c> directives name resolve.
    /// </summary>
    public sealed partial class CSharpVBLanguageService
    {
        /// <summary>The <c>ImplicitUsings</c> of Microsoft.NET.Sdk, which the implicit project of a file-based app enables.</summary>
        static readonly string[] FileBasedProgramImplicitUsings =
        {
            "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks",
        };

        /// <summary>How many leading lines are read looking for a directive: they must all come before the code.</summary>
        const int FileBasedProgramMaxLeadingLines = 200;

        const string FileBasedProgramProjectKeyPrefix = "C# file-based app|";

        /// <summary>The compiler arguments of each open app's last build that its project has taken. Guarded by _documentLock.</summary>
        readonly Dictionary<string, FileBasedProgramBuild> _fileBasedProgramBuilds = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Where the SDK leaves an app's compiler arguments, and the write time of the copy its project took (0: none yet).</summary>
        sealed class FileBasedProgramBuild
        {
            public string? ResponseFile;
            public long AppliedWriteTicks;
        }

        /// <summary>
        /// Whether the text of <paramref name="fileName"/> is a file-based app: a real .cs file with directives at its top
        /// (<see cref="StartsWithFileBasedProgramDirectives"/>), or one that is a program (<see cref="HasEntryPoint"/>) and has no
        /// C# project in its folder or above, to which it would belong. <c>dotnet run file.cs</c> runs both.
        /// </summary>
        public static bool IsFileBasedProgram(string fileName, string text)
            => fileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !IsSyntheticDocumentPath(fileName)
                && (StartsWithFileBasedProgramDirectives(text) || !IsBelowCSharpProject(fileName) && HasEntryPoint(text));

        /// <summary>
        /// Whether C# code has top-level statements or a static method named Main. An unfinished statement counts, so a new file is
        /// a program, with the implicit usings, from its first word.
        /// </summary>
        public static bool HasEntryPoint(string text)
        {
            var root = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
            return root.Members.OfType<GlobalStatementSyntax>().Any()
                || root.DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax)
                    .OfType<MethodDeclarationSyntax>()
                    .Any(method => method.Identifier.ValueText == "Main" && method.Modifiers.Any(SyntaxKind.StaticKeyword));
        }

        /// <summary>Whether the folder of <paramref name="fileName"/> or one above it holds a C# project.</summary>
        public static bool IsBelowCSharpProject(string fileName)
        {
            for (string? folder = Path.GetDirectoryName(fileName); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            {
                try
                {
                    if (Directory.Exists(folder) && (Directory.EnumerateFiles(folder, "*.csproj").Any() || Directory.EnumerateFiles(folder, "*.shproj").Any()))
                        return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A folder above that cannot be listed.
                }
            }
            return false;
        }

        /// <summary>
        /// Whether C# code starts with a <c>#!</c> line or with <c>#:</c> directives, which only blank lines and <c>//</c> comments
        /// may precede. The IDE's FileBasedApps.StartsWithDirectives draws the same line on the first lines of a file.
        /// </summary>
        static bool StartsWithFileBasedProgramDirectives(string text)
        {
            using var reader = new StringReader(text);
            bool first = true;
            for (int i = 0; i < FileBasedProgramMaxLeadingLines && reader.ReadLine() is { } raw; i++)
            {
                string line = raw.Trim().TrimStart('\uFEFF');
                if (first && line.StartsWith("#!", StringComparison.Ordinal))
                    return true;
                first = false;
                if (line.StartsWith("#:", StringComparison.Ordinal))
                    return true;
                if (line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))
                    return false;
            }
            return false;
        }

        static string FileBasedProgramProjectKey(string fileName) => FileBasedProgramProjectKeyPrefix + fileName;

        /// <summary>Whether <paramref name="projectId"/> is the project of a file-based app. Callers hold _documentLock.</summary>
        bool IsFileBasedProgramProject(RoslynProjectId projectId)
            => _projectsByLanguage.Any(pair => pair.Key.StartsWith(FileBasedProgramProjectKeyPrefix, StringComparison.Ordinal) && pair.Value == projectId);

        /// <summary>The project of the file-based app <paramref name="fileName"/>, created on first use. Callers hold _documentLock.</summary>
        RoslynProjectId EnsureFileBasedProgramProject(string fileName)
        {
            var key = FileBasedProgramProjectKey(fileName);
            if (_projectsByLanguage.TryGetValue(key, out var projectId))
                return projectId;

            var name = Path.GetFileNameWithoutExtension(fileName);
            projectId = RoslynProjectId.CreateNewId(key);
            var compilationOptions = new CSharpCompilationOptions(OutputKind.ConsoleApplication)
                .WithNullableContextOptions(NullableContextOptions.Enable);
            var parseOptions = CSharpParseOptions.Default
                .WithFeatures(new[] { new KeyValuePair<string, string>("FileBasedProgram", "true") });
            // Under the app's own folder, like a project's obj output; never written to disk.
            var globalUsingsPath = Path.Combine(Path.GetDirectoryName(fileName) ?? string.Empty, "obj", name + ".GlobalUsings.g.cs");
            var globalUsings = "// <auto-generated/>" + Environment.NewLine
                + string.Concat(FileBasedProgramImplicitUsings.Select(ns => "global using global::" + ns + ";" + Environment.NewLine));
            var projectInfo = ProjectInfo.Create(
                projectId,
                VersionStamp.Create(),
                name,
                AssemblyNameOf(name),
                LanguageNames.CSharp,
                metadataReferences: CreateDefaultMetadataReferences(),
                compilationOptions: compilationOptions,
                parseOptions: parseOptions,
                documents: new[] {
                    DocumentInfo.Create(Microsoft.CodeAnalysis.DocumentId.CreateNewId(projectId, globalUsingsPath),
                        Path.GetFileName(globalUsingsPath), filePath: globalUsingsPath, isGenerated: true,
                        loader: TextLoader.From(TextAndVersion.Create(SourceText.From(globalUsings, Encoding.UTF8), VersionStamp.Create()))),
                });
            _workspace.AddProject(projectInfo);
            _projectsByLanguage[key] = projectId;
            var build = new FileBasedProgramBuild { ResponseFile = FindFileBasedProgramResponseFile(fileName) };
            _fileBasedProgramBuilds[fileName] = build;
            ApplyFileBasedProgramBuild(projectId, fileName, build);
            return projectId;
        }

        /// <summary>
        /// The folder the SDK builds a file-based app in: <c>dotnet/runfile/&lt;name&gt;-&lt;hash&gt;</c> under the temporary folder on
        /// Windows and the local application data folder elsewhere, where the hash is the SHA-256 of the app's full path in
        /// upper case (Microsoft.DotNet.FileBasedPrograms.VirtualProjectBuilder.GetArtifactsPath).
        /// </summary>
        public static string? GetFileBasedProgramArtifactsPath(string fileName)
        {
            string root = OperatingSystem.IsWindows() ? Path.GetTempPath() : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(root))
                return null;
            string fullPath = Path.GetFullPath(fileName);
            string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath.ToUpperInvariant())));
            return Path.Combine(root, "dotnet", "runfile", Path.GetFileNameWithoutExtension(fullPath) + "-" + hash);
        }

        /// <summary>
        /// The <c>csc.rsp</c> the SDK writes for <paramref name="fileName"/>, whether it exists yet or not. When the folder named
        /// by today's rule does not hold one but a sibling <c>&lt;name&gt;-*</c> folder holds one compiling this very file (an SDK
        /// that names the folder differently), that one.
        /// </summary>
        static string? FindFileBasedProgramResponseFile(string fileName)
        {
            string? artifacts = GetFileBasedProgramArtifactsPath(fileName);
            if (artifacts == null)
                return null;
            string expected = Path.Combine(artifacts, "csc.rsp");
            if (File.Exists(expected))
                return expected;
            try
            {
                string? runfile = Path.GetDirectoryName(artifacts);
                if (runfile != null && Directory.Exists(runfile))
                {
                    foreach (var directory in Directory.EnumerateDirectories(runfile, Path.GetFileNameWithoutExtension(fileName) + "-*"))
                    {
                        string candidate = Path.Combine(directory, "csc.rsp");
                        if (File.Exists(candidate) && ParseFileBasedProgramResponseFile(candidate, fileName) != null)
                            return candidate;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            return expected;
        }

        /// <summary>The compiler arguments in <paramref name="responseFile"/>, or null when it cannot be read or does not compile <paramref name="fileName"/>.</summary>
        internal static CSharpCommandLineArguments? ParseFileBasedProgramResponseFile(string responseFile, string fileName)
        {
            try
            {
                var arguments = CSharpCommandLineParser.Default.Parse(new[] { "@" + responseFile }, Path.GetDirectoryName(fileName)!, sdkDirectory: null);
                string fullPath = Path.GetFullPath(fileName);
                return arguments.SourceFiles.Any(source => string.Equals(Path.GetFullPath(source.Path), fullPath, StringComparison.OrdinalIgnoreCase))
                    ? arguments : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return null;
            }
        }

        /// <summary>
        /// Takes the compiler arguments of the app's latest build into its project when they changed since it last did: the
        /// references (packages included), parse and compilation options, analyzers and generators with their configuration,
        /// and the sources the build generated (its global usings among them). The editor's own document of the app stays.
        /// Without a build the project keeps the defaults it was created with. Callers hold _documentLock.
        /// </summary>
        void ApplyFileBasedProgramBuild(RoslynProjectId projectId, string fileName, FileBasedProgramBuild build)
        {
            if (build.ResponseFile == null)
                return;
            long writeTicks;
            try
            {
                writeTicks = File.Exists(build.ResponseFile) ? File.GetLastWriteTimeUtc(build.ResponseFile).Ticks : 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }
            if (writeTicks == 0 || writeTicks == build.AppliedWriteTicks)
                return;
            var arguments = ParseFileBasedProgramResponseFile(build.ResponseFile, fileName);
            var project = _workspace.CurrentSolution.GetProject(projectId);
            if (arguments == null || project == null)
                return;
            build.AppliedWriteTicks = writeTicks;

            var solution = project.Solution
                .WithProjectCompilationOptions(projectId, arguments.CompilationOptions)
                .WithProjectParseOptions(projectId, arguments.ParseOptions)
                .WithProjectMetadataReferences(projectId, arguments.MetadataReferences
                    .Select(reference => reference.Reference)
                    .Where(File.Exists)
                    .Select(GetMetadataReference))
                .WithProjectAnalyzerReferences(projectId, CreateAnalyzerReferences(arguments.AnalyzerReferences
                    .Select(reference => reference.FilePath)
                    .Where(File.Exists)
                    .ToArray()));

            // Everything but the app itself came from a build, or stood in for one: replace it with this build's.
            string fullPath = Path.GetFullPath(fileName);
            foreach (var document in project.Documents.Where(document => !string.Equals(document.FilePath, fullPath, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(document.FilePath, fileName, StringComparison.OrdinalIgnoreCase)).ToArray())
                solution = solution.RemoveDocument(document.Id);
            foreach (var document in project.AnalyzerConfigDocuments.ToArray())
                solution = solution.RemoveAnalyzerConfigDocument(document.Id);
            foreach (var source in arguments.SourceFiles)
            {
                if (string.Equals(Path.GetFullPath(source.Path), fullPath, StringComparison.OrdinalIgnoreCase))
                    continue;
                var text = TryReadText(source.Path);
                if (text != null)
                    solution = solution.AddDocument(DocumentInfo.Create(Microsoft.CodeAnalysis.DocumentId.CreateNewId(projectId, source.Path),
                        Path.GetFileName(source.Path), filePath: source.Path, isGenerated: true,
                        loader: TextLoader.From(TextAndVersion.Create(text, VersionStamp.Create()))));
            }
            foreach (var path in arguments.AnalyzerConfigPaths)
            {
                var text = TryReadText(path);
                if (text != null)
                    solution = solution.AddAnalyzerConfigDocument(Microsoft.CodeAnalysis.DocumentId.CreateNewId(projectId, path),
                        Path.GetFileName(path), text, filePath: path);
            }
            AdvanceWorkspaceRevision();
            _workspace.TryApplyChanges(solution);
        }

        /// <summary>Takes a newer build of the file-based app <paramref name="fileName"/> into its project, if it is one.</summary>
        void RefreshFileBasedProgramBuild(string fileName)
        {
            lock (_documentLock)
            {
                if (!_fileBasedProgramBuilds.TryGetValue(fileName, out var build)
                    || !_projectsByLanguage.TryGetValue(FileBasedProgramProjectKey(fileName), out var projectId))
                    return;
                ApplyFileBasedProgramBuild(projectId, fileName, build);
            }
        }

        /// <summary>An assembly name from a file name the way the SDK makes one valid: what is not a letter, digit, '.', '-' or '_' becomes '_'.</summary>
        static string AssemblyNameOf(string name)
        {
            var builder = new StringBuilder(name.Length);
            foreach (var c in name)
                builder.Append(char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_');
            return builder.Length == 0 ? "app" : builder.ToString();
        }

        /// <summary>
        /// Moves a loose document whose text became, or stopped being, a file-based app (a directive or the first statement typed
        /// or deleted) out of the project it is in, so <see cref="UpsertDocumentAsync"/> adds it to the right one.
        /// Returns true when it was removed. Callers hold _documentLock.
        /// </summary>
        bool RemoveReclassifiedLooseDocument(DocumentId documentId, string text)
        {
            if (!_documentProjectFileNames.TryGetValue(documentId, out var owner) || !string.IsNullOrEmpty(owner)
                || !_documentVariantsByTfm.TryGetValue(documentId, out var variants) || variants.Count == 0
                || GetLanguage(documentId.FileName) != LanguageNames.CSharp || !CanHostLooseDocument(documentId.FileName))
                return false;
            bool inAppProject = variants.Values.Any(id => IsFileBasedProgramProject(id.ProjectId));
            if (inAppProject == IsFileBasedProgram(documentId.FileName, text))
                return false;
            RemoveDocument(documentId.FileName);
            return true;
        }

        /// <summary>Drops the project of the file-based app <paramref name="fileName"/> once its document has gone. Callers hold _documentLock.</summary>
        void RemoveFileBasedProgramProject(string fileName)
        {
            var key = FileBasedProgramProjectKey(fileName);
            if (!_projectsByLanguage.TryGetValue(key, out var projectId))
                return;
            _projectsByLanguage.Remove(key);
            _fileBasedProgramBuilds.Remove(fileName);
            if (_workspace.CurrentSolution.GetProject(projectId) is not null)
                _workspace.TryApplyChanges(_workspace.CurrentSolution.RemoveProject(projectId));
        }
    }
}
