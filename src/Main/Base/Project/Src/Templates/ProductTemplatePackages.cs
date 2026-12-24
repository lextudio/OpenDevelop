#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.TemplatePackage;

namespace ICSharpCode.SharpDevelop.Templates
{
    /// <summary>
    /// Gives the template engine the packages that come with the SDK, the IDE and its extensions, as <c>dotnet new</c> does with the
    /// SDK's. They are not installed: the engine's store keeps what was installed after the SDK or the extension is gone, and to
    /// write to it takes a thread and a system-wide mutex, which a web page does not have.
    /// </summary>
    sealed class ProductTemplatePackages : ITemplatePackageProviderFactory, IPrioritizedComponent
    {
        readonly Func<IEnumerable<string>> _find;

        /// <param name="find">Gives the paths of the packages: .nupkg files, and folders with templates.</param>
        public ProductTemplatePackages(Func<IEnumerable<string>> find) => _find = find;

        public Guid Id { get; } = new("8B4E5D0C-2C0B-4C58-9C55-3F0B8D7E2A61");

        public string DisplayName => "OpenDevelop";

        /// <summary>The last package with a template's identity wins. The store (1000) may have an older one of an earlier OpenDevelop.</summary>
        public int Priority => 2000;

        public ITemplatePackageProvider CreateProvider(IEngineEnvironmentSettings settings) => new Provider(this);

        sealed class Provider(ProductTemplatePackages factory) : ITemplatePackageProvider
        {
            public ITemplatePackageProviderFactory Factory => factory;

            public event Action? TemplatePackagesChanged { add { } remove { } }

            public Task<IReadOnlyList<ITemplatePackage>> GetAllTemplatePackagesAsync(CancellationToken cancellationToken) =>
                Task.FromResult<IReadOnlyList<ITemplatePackage>>(factory._find().Distinct()
                    .Select(path => new TemplatePackage(this, path, LastChange(path))).ToArray());

            /// <summary>The engine reads a package again when this has changed.</summary>
            static DateTime LastChange(string path) => File.Exists(path) ? File.GetLastWriteTime(path)
                : Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Select(File.GetLastWriteTime).DefaultIfEmpty().Max();
        }
    }
}
