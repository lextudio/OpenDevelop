#nullable enable
using System;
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

        public ProjectBindSource(IProject project)
            : this(name => (project as MSBuildBasedProject)?.GetEvaluatedProperty(name))
        {
            RootNamespaceFallback = project.Name;
        }

        /// <summary>The name of the project, whose namespace it is if the project sets none.</summary>
        internal string RootNamespaceFallback { get; init; } = "";

        public Guid Id { get; } = new("5D3C1A52-6C0E-4B7B-9C0D-2E9B8A3F7C14");

        public int Priority => 100;

        public string DisplayName => "OpenDevelop";

        public string SourcePrefix => "msbuild";

        public bool RequiresPrefixMatch => true;

        public Task<string?> GetBoundValueAsync(IEngineEnvironmentSettings settings, string bindName, CancellationToken cancellationToken)
        {
            var value = _property(bindName);
            // The SDK takes the name of the project as it is, also "My-App", which is no namespace.
            if (string.Equals(bindName, "RootNamespace", StringComparison.OrdinalIgnoreCase))
                value = NamespaceNameGenerator.GenerateValidClassOrNamespaceName(string.IsNullOrWhiteSpace(value) ? RootNamespaceFallback : value, allowDot: true);
            return Task.FromResult(string.IsNullOrEmpty(value) ? null : value);
        }
    }
}
