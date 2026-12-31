#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Project;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Components;

namespace ICSharpCode.SharpDevelop.Templates
{
    /// <summary>
    /// Gives item templates the evaluated properties of the project they are added to, as <c>dotnet new</c> does: the SDK's Class
    /// template takes its namespace from <c>msbuild:RootNamespace</c> and the form of its code from <c>LangVersion</c> and
    /// <c>ImplicitUsings</c>. Without a source the placeholder of the template (Company.ClassLibrary1) stays in the file.
    /// </summary>
    sealed class ProjectBindSource : IBindSymbolSource
    {
        readonly Func<string, string?> _property;

        /// <param name="property">Gives the value of a property of the project, null if it has none.</param>
        public ProjectBindSource(Func<string, string?> property) => _property = property;

        /// <param name="project">The project that gets the new files.</param>
        /// <param name="targetDirectory">Their folder, null for that of the project.</param>
        public ProjectBindSource(IProject project, string? targetDirectory = null)
            : this(name => (project as MSBuildBasedProject)?.GetEvaluatedProperty(name))
        {
            RootNamespaceFallback = project.Name;
            // A folder outside the project, a linked one or on another drive, is no part of its namespace.
            string folder = targetDirectory is null ? "" : Path.GetRelativePath(project.Directory.ToString(), targetDirectory);
            Folder = Path.IsPathRooted(folder) || folder.StartsWith("..", StringComparison.Ordinal) ? "" : folder;
            AddsFolderToRootNamespace = project.Language == "C#";
        }

        /// <summary>
        /// Whether the folder is part of what a template gets as RootNamespace: the SDK's Class, Interface and others write it as the
        /// namespace of the new file, where Visual Studio puts the folders too. Visual Basic writes no namespace.
        /// </summary>
        internal bool AddsFolderToRootNamespace { get; init; }

        /// <summary>The folder of the new files, relative to that of the project; empty or a dot for the project's own.</summary>
        internal string Folder { get; init; } = "";

        /// <summary>The name of the project, whose namespace it is if the project sets none.</summary>
        internal string RootNamespaceFallback { get; init; } = "";

        public Guid Id { get; } = new("5D3C1A52-6C0E-4B7B-9C0D-2E9B8A3F7C14");

        public int Priority => 100;

        public string DisplayName => "OpenDevelop";

        public string SourcePrefix => "msbuild";

        public bool RequiresPrefixMatch => true;

        public Task<string?> GetBoundValueAsync(IEngineEnvironmentSettings settings, string bindName, CancellationToken cancellationToken)
            => Task.FromResult(string.Equals(bindName, "RootNamespace", StringComparison.OrdinalIgnoreCase) ? NamespaceOfNewFiles : GetValue(bindName));

        /// <summary>The namespace that the templates get for the new files.</summary>
        internal string? NamespaceOfNewFiles => GetValue(AddsFolderToRootNamespace ? "ItemNamespace" : "RootNamespace");

        string? GetValue(string bindName)
        {
            // No property of the project: its root namespace followed by the folders, as Visual Studio names what it adds in C#.
            if (string.Equals(bindName, "ItemNamespace", StringComparison.OrdinalIgnoreCase))
                return string.Join('.', Folder.Split('/', '\\').Where(folder => folder is not ("" or "."))
                    .Select(folder => NamespaceNameGenerator.GenerateValidClassOrNamespaceName(folder, allowDot: true)).Prepend(GetValue("RootNamespace")));
            var value = _property(bindName);
            // The SDK takes the name of the project as it is, also "My-App", which is no namespace.
            if (string.Equals(bindName, "RootNamespace", StringComparison.OrdinalIgnoreCase))
                value = NamespaceNameGenerator.GenerateValidClassOrNamespaceName(string.IsNullOrWhiteSpace(value) ? RootNamespaceFallback : value, allowDot: true);
            return string.IsNullOrEmpty(value) ? null : value;
        }
    }
}
