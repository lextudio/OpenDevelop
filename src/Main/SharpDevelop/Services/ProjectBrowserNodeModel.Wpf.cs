using System.Windows.Media;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;

namespace ICSharpCode.SharpDevelop.Services;

// WPF-only rendering surface for ProjectBrowserNodeModel (see ProjectBrowserNodeModel.cs).
internal sealed partial class ProjectBrowserNodeModel
{
    public ImageSource Icon => ProjectBrowserIconService.GetIcon(this);

    public ImageSource LinkedFileOverlayIcon => Kind == ProjectBrowserNodeKind.LinkedFile
        ? PresentationResourceService.GetBitmapSource("ProjectBrowser.LinkedFileOverlay")
        : null;

    public ImageSource SourceControlOverlayIcon => ServiceSingleton.ServiceProvider.GetService<IProjectBrowserOverlayService>()?.GetOverlay(FullPath, IsDirectory);

    public string OverlayStatusKey => ServiceSingleton.ServiceProvider.GetService<IProjectBrowserOverlayService>()?.GetOverlayKey(FullPath, IsDirectory) ?? string.Empty;

    /// <summary>Re-reads the Git overlay badge in place, without rebuilding the node.</summary>
    public void OnOverlayChanged()
    {
        NotifyPropertyChanged(nameof(SourceControlOverlayIcon));
        NotifyPropertyChanged(nameof(OverlayStatusKey));
    }

    public ProjectBrowserNodeContext ToContext()
    {
        return new ProjectBrowserNodeContext(Name, FullPath, IsDirectory, Kind, BoundItem, BoundProjectTree, ProjectPathHint, IncludeHint);
    }
}
