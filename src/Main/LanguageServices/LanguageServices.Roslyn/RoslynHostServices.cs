using System;
using System.Composition;
using System.Composition.Hosting;
using Microsoft.CodeAnalysis.Host;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.Storage;

// The publicizer lets the compiler see the internal services. The runtime needs this, which the package adds only to a generated AssemblyInfo.
[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("Microsoft.CodeAnalysis.Workspaces")]
[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("Microsoft.CodeAnalysis.Features")]

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
    /// <summary>The services of the workspace: Roslyn's own, except for what a platform cannot give them.</summary>
    public static class RoslynHostServices
    {
        /// <summary>
        /// Roslyn names the folder of its index on the disk after the main module of the process, and throws where there is none, which
        /// ends every search. iOS does not tell it.
        /// </summary>
        public static HostServices Default => OperatingSystem.IsIOS() ? withoutStorage.Value : MefHostServices.DefaultHost;

        static readonly Lazy<HostServices> withoutStorage = new(CreateWithoutStorage);

        /// <summary>Roslyn's services, with an index that is kept in memory only.</summary>
        public static HostServices CreateWithoutStorage() => MefHostServices.Create(new ContainerConfiguration()
            .WithAssemblies(MefHostServices.DefaultAssemblies)
            .WithPart<NoStorage>()
            .CreateContainer());

        [ExportWorkspaceService(typeof(IPersistentStorageConfiguration), ServiceLayer.Host), Shared]
        sealed class NoStorage : IPersistentStorageConfiguration
        {
            public bool ThrowOnFailure => false;
            public string? TryGetStorageLocation(SolutionKey solutionKey) => null;
        }
    }
}
