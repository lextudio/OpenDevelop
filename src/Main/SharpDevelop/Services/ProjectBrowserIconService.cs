using System;
using System.IO;
using System.Linq;
using System.Windows.Media;

using ICSharpCode.Core.Presentation;

namespace ICSharpCode.SharpDevelop.Services;

internal static class ProjectBrowserIconService
{
    public static ImageSource GetIcon(ProjectBrowserNodeModel node)
    {
        return PresentationResourceService.GetBitmapSource(GetIconKey(node));
    }

    internal static string GetIconKey(ProjectBrowserNodeModel node)
    {
        return node.Kind switch
        {
            ProjectBrowserNodeKind.Solution => "Icons.16x16.SolutionIcon",
            ProjectBrowserNodeKind.Project or ProjectBrowserNodeKind.ProjectReference => GetProjectIconKey(node.FullPath),
            // Dependencies/References/Packages are all modeled as a handful of shared
            // ProjectBrowserNodeKind values (see SharpDevelopProjectTreeProvider.
            // GetDependencyGroupFlag), so "Assemblies"/"Analyzers"/"Frameworks"/etc. can only be
            // told apart by their display Name, not by Kind alone.
            ProjectBrowserNodeKind.DependenciesFolder
                or ProjectBrowserNodeKind.ReferencesFolder => GetDependencyGroupIconKey(node.Name),
            ProjectBrowserNodeKind.Reference => "Icons.16x16.Reference",
            ProjectBrowserNodeKind.ReadOnlyProject => "Icons.16x16.Assembly",
            ProjectBrowserNodeKind.PackagesFolder
                or ProjectBrowserNodeKind.PackageReference => "Icons.16x16.Library",
            ProjectBrowserNodeKind.Folder => "Icons.16x16.ClosedFolderBitmap",
            // On the disk, but not in the project (Show All Files).
            ProjectBrowserNodeKind.GhostFolder => "Icons.16x16.HiddenFolderClosed",
            ProjectBrowserNodeKind.GhostFile => "Icons.16x16.HiddenFile",
            ProjectBrowserNodeKind.File
                or ProjectBrowserNodeKind.LinkedFile
                or ProjectBrowserNodeKind.MissingFile
                or ProjectBrowserNodeKind.SolutionItem => GetFileIconKey(node.FullPath),
            ProjectBrowserNodeKind.WorkspaceFile or ProjectBrowserNodeKind.ReadOnlyFile => GetFileIconKey(node.FullPath),
            ProjectBrowserNodeKind.SolutionFolder => "Icons.16x16.ClosedFolderBitmap",
            _ => node.IsDirectory ? "Icons.16x16.ClosedFolderBitmap" : "Icons.16x16.MiscFiles"
        };
    }

    private static string GetLanguageProjectIconKey(string extension) => extension.ToLowerInvariant() switch
    {
        ".csproj" => "Icons.16x16.NewProjectIcon",
        ".vbproj" => "Icons.16x16.VBProjectNode",
        ".fsproj" => "Icons.16x16.FSProjectNode",
        ".vcxproj" => "Icons.16x16.CPPProjectNode",
        _ => null
    };

    // Another project type than those above (a Node project's .nodeproj, say) shows the ProjectIcon its language
    // registers (<Icon language="..."> under /Workspace/Icons), rather than passing for a C# project.
    internal static string GetProjectIconKey(string projectPath)
    {
        const string defaultIcon = "Icons.16x16.NewProjectIcon";
        string extension = Path.GetExtension(projectPath ?? "");
        if (extension.Length == 0)
            return defaultIcon;
        if (GetLanguageProjectIconKey(extension) is { } known)
            return known;
        var bindings = SD.ProjectService?.ProjectBindings;
        var language = bindings?.FirstOrDefault(binding => string.Equals(binding.ProjectFileExtension, extension, StringComparison.OrdinalIgnoreCase))?.Language;
        if (string.IsNullOrEmpty(language))
            return defaultIcon;
        // IconService answers the solution icon for a language without a ProjectIcon.
        string icon = IconService.GetImageForProjectType(language);
        return icon == "Icons.16x16.SolutionIcon" ? defaultIcon : icon;
    }

    private static string GetDependencyGroupIconKey(string name)
    {
        return name switch
        {
            "Assemblies" => "Icons.16x16.Assembly",
            "Analyzers" => "Icons.16x16.Analyzers",
            "Frameworks" or "SDKs" => "Icons.16x16.Frameworks",
            "Projects" => "Icons.16x16.Application",
            "COM" => "Icons.16x16.Component",
            _ => "Icons.16x16.Reference"
        };
    }

    internal static string GetFileIconKey(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        return GetLanguageProjectIconKey(extension) ?? extension switch
        {
            ".sln" or ".slnx" => "Icons.16x16.SolutionFolderSwitch",
            ".cs" => "Icons.16x16.CSSourceFile",
            // VS's own Solution Explorer shows .xaml files with the MarkupXML icon, not the
            // plain XML one (VS2017 Image Library MarkupXML/MarkupXML_16x.xaml).
            ".xaml" => "Icons.16x16.MarkupXML",
            ".json" => "Icons.16x16.JSONFile",
            ".xml" or ".config" => "Icons.16x16.XMLFile",
            ".htm" or ".html" => "Icons.16x16.HTMLFile",
            ".css" => "Icons.16x16.StyleSheet",
            ".js" => "Icons.16x16.JSScript",
            ".md" or ".markdown" => "Icons.16x16.MarkdownFile",
            ".sql" => "Icons.16x16.SQLFile",
            ".resx" => "Icons.16x16.ResourceSymbols",
            ".settings" => "Icons.16x16.SettingsFile",
            ".txt" => "Icons.16x16.TextFile",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".ico" or ".cur" or ".bmp" or ".svg" => "Icons.16x16.Image",
            ".cshtml" or ".razor" => "Icons.16x16.CSRazorFile",
            ".vbhtml" => "Icons.16x16.VBRazorFile",
            ".aspx" or ".ascx" => "Icons.16x16.ASPXFile",
            ".master" => "Icons.16x16.MasterPage",
            ".skin" => "Icons.16x16.SkinFile",
            ".manifest" => "Icons.16x16.Manifest",
            ".dll" or ".exe" => "Icons.16x16.BinaryFile",
            ".vb" => "Icons.16x16.VBFile",
            ".fs" => "Icons.16x16.FSFile",
            ".fsi" => "Icons.16x16.FSSignatureFile",
            ".fsx" => "Icons.16x16.FSScript",
            ".cpp" or ".c" => "Icons.16x16.CPPSourceFile",
            ".h" or ".hpp" => "Icons.16x16.CPPHeaderFile",
            _ => "Icons.16x16.MiscFiles"
        };
    }
}
