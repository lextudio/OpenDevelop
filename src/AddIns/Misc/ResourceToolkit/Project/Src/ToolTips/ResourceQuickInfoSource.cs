using System.Threading;
using System.Threading.Tasks;
using Hornung.ResourceToolkit.Resolver;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Editor;

namespace Hornung.ResourceToolkit.ToolTips
{
    /// <summary>Shows the value of the resource key at the mouse.</summary>
    [Contribution]
    public sealed class ResourceQuickInfoSource : QuickInfoSource
    {
        public override async Task<string> GetQuickInfoAsync(TextDocumentSnapshot document, int position, CancellationToken cancellationToken)
        {
            // The projects, and the cached resource files, belong to the main thread.
            await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            ResourceResolveResult result = ResourceResolverService.Resolve(document.FilePath, document.Text, position, null);
            return result?.ResourceFileContent != null && result.Key != null
                ? ResourceResolverService.FormatResourceDescription(result.ResourceFileContent, result.Key)
                : null;
        }
    }
}
