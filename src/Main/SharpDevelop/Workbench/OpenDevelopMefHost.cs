using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using ICSharpCode.Core;

using Microsoft.Extensions.DependencyInjection;

using TomsToolbox.Composition;
using TomsToolbox.Composition.MicrosoftExtensions;

namespace ICSharpCode.SharpDevelop.Workbench;

// TomsToolbox composition migration (doc/technotes/ilspy.md "Immediate next actions" #6,
// 2026-08-02): OpenDevelop's own MEF usage was always narrow (this host, plus
// ProjectBrowserViewModel as the one real [Export]-attributed part), so replacing
// Microsoft.VisualStudio.Composition here is the whole migration, not step one of a larger
// sweep - no [ImportingConstructor]/[Import] graph existed anywhere to untangle.
internal static class OpenDevelopMefHost
{
    private static readonly Lazy<IExportProvider> LazyExportProvider = new(BuildExportProvider);

    public static IExportProvider ExportProvider => LazyExportProvider.Value;

    private static IExportProvider BuildExportProvider()
    {
        var services = new ServiceCollection();

        // BindExports scans the given assembly's System.Composition-attributed types
        // ([Export]/[Shared]) - the same attributes ProjectBrowserViewModel already carries
        // (it was written against System.Composition from the start, so no attribute changes were
        // needed on that class for this migration).
        services.BindExports(ShellProduct.SupportsProjects ? Assembly.GetExecutingAssembly() : new LoadableTypes(Assembly.GetExecutingAssembly()));

        IExportProvider exportProvider = null;
        // Parts can ask for the export provider itself.
        services.AddSingleton(_ => exportProvider);

        var serviceProvider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = false });

        exportProvider = new ExportProviderAdapter(serviceProvider);

        return exportProvider;
    }

    /// <summary>
    /// The types of an assembly that load: a Keystone Shell product ships neither MSBuild nor Roslyn, and one type that needs
    /// them would otherwise fail the whole scan.
    /// </summary>
    sealed class LoadableTypes(Assembly assembly) : Assembly
    {
        public override string FullName => assembly.FullName;

        public override AssemblyName GetName() => assembly.GetName();

        public override IEnumerable<TypeInfo> DefinedTypes {
            get {
                try {
                    return assembly.DefinedTypes;
                } catch (ReflectionTypeLoadException ex) {
                    return ex.Types.Where(t => t != null).Select(t => t.GetTypeInfo());
                }
            }
        }
    }
}
