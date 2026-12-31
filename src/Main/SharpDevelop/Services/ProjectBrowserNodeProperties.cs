#nullable enable
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.Services;

// Browsable property bag shown in the Properties pad for a selected Solution
// Explorer node. Kept separate from ProjectBrowserNodeContext so the grid
// shows only meaningful, user-facing fields (not IconUri/State/etc.).
// The categories are English here: the pad groups by them and translates its headers (DesignerText.CategoryWords).
[DisplayName("")] // The grid asks for it when there is no class name.
internal sealed class ProjectBrowserNodeProperties : CustomTypeDescriptor
{
    private readonly ProjectBrowserNodeContext _node;

    private ProjectItem? ProjectItem => ResolveProjectItem();

    public ProjectBrowserNodeProperties(ProjectBrowserNodeContext node) : this(node, null)
    {
    }

    /// <param name="project">The project of the node, when it is not to be found through the open solution.</param>
    internal ProjectBrowserNodeProperties(ProjectBrowserNodeContext node, IProject? project)
        : base(TypeDescriptor.GetProvider(typeof(ProjectBrowserNodeProperties)).GetTypeDescriptor(typeof(ProjectBrowserNodeProperties)))
    {
        _node = node;
        _project = project;
    }

    private readonly IProject? _project;

    public override object GetPropertyOwner(PropertyDescriptor? pd) => this;

    /// <summary>The head of the pad shows the name only: this class says nothing to a user.</summary>
    public override string GetClassName() => "";

    public override string GetComponentName() => Name;

    public override PropertyDescriptorCollection GetProperties(Attribute[]? attributes) => GetProperties();

    /// <summary>Rows that say nothing about the node are left out: those of a file, of a file in a project and of a reference are for these only.</summary>
    public override PropertyDescriptorCollection GetProperties()
    {
        var file = EditableFile;
        bool IsShown(string name) => name switch
        {
            nameof(ItemType) => file is null,
            nameof(BuildAction) or nameof(CopyToOutputDirectory) or nameof(CustomTool) => file is not null,
            nameof(CustomToolNamespace) => !string.IsNullOrEmpty(file?.CustomTool),
            nameof(Extension) or nameof(Size) or nameof(ReadOnly) => IsFile,
            nameof(LastModified) => IsFile
                || _node.Kind is ProjectBrowserNodeKind.Folder or ProjectBrowserNodeKind.GhostFolder or ProjectBrowserNodeKind.WorkspaceFolder,
            nameof(HintPath) or nameof(Version) or nameof(Private) => ReferenceItemType is not null,
            _ => true,
        };
        return new PropertyDescriptorCollection(TypeDescriptor.GetProperties(typeof(ProjectBrowserNodeProperties)).Cast<PropertyDescriptor>()
            .Where(property => property.ComponentType == typeof(ProjectBrowserNodeProperties) && IsShown(property.Name))
            .Select(property => property.Attributes[typeof(LocalizedPropertyAttribute)] is null ? property : new LocalizedPropertyDescriptor(property))
            .ToArray());
    }

    /// <summary>The file whose build action and the like can be changed here. Not one of a C++ project, whose items follow rules of their own.</summary>
    private FileProjectItem? EditableFile =>
        _node.Kind is ProjectBrowserNodeKind.File or ProjectBrowserNodeKind.LinkedFile or ProjectBrowserNodeKind.MissingFile
            && ProjectItem is FileProjectItem { Project: not MSBuildBasedProject { IsBuiltByDotNet: false } } file ? file : null;

    /// <summary>A solution or project is a file too.</summary>
    private bool IsFile => _node.IsFileNode
        || _node.Kind is ProjectBrowserNodeKind.Solution or ProjectBrowserNodeKind.Project or ProjectBrowserNodeKind.ReadOnlyProject;

    /// <summary>The item type behind a node that stands for a reference.</summary>
    private string? ReferenceItemType => _node.Kind switch
    {
        ProjectBrowserNodeKind.PackageReference => "PackageReference",
        ProjectBrowserNodeKind.ProjectReference => "ProjectReference",
        ProjectBrowserNodeKind.Reference => "Reference",
        _ => null,
    };

    [LocalizedProperty("${res:Global.Name}",
        Description = "${res:ProjectBrowser.Property.Name.Description}", Category = "General")]
    public string Name => _node.Name;

    [LocalizedProperty("${res:ProjectBrowser.Property.Type}",
        Description = "${res:ProjectBrowser.Property.Type.Description}", Category = "General")]
    public string Type => _node.Kind.ToString();

    [LocalizedProperty("${res:ProjectBrowser.Property.FullPath}",
        Description = "${res:ProjectBrowser.Property.FullPath.Description}", Category = "General")]
    public string FullPath => _node.FullPath;

    [LocalizedProperty("${res:ProjectBrowser.Property.Extension}",
        Description = "${res:ProjectBrowser.Property.Extension.Description}", Category = "File")]
    public string Extension =>
        IsFile ? Path.GetExtension(_node.FullPath) : string.Empty;

    [LocalizedProperty("${res:ProjectBrowser.Property.Size}",
        Description = "${res:ProjectBrowser.Property.Size.Description}", Category = "File")]
    public long Size
    {
        get
        {
            try
            {
                return IsFile && File.Exists(_node.FullPath)
                    ? new FileInfo(_node.FullPath).Length
                    : 0;
            }
            catch
            {
                return 0;
            }
        }
    }

    [LocalizedProperty("${res:ProjectBrowser.Property.LastModified}",
        Description = "${res:ProjectBrowser.Property.LastModified.Description}", Category = "File")]
    public string LastModified
    {
        get
        {
            try
            {
                if (File.Exists(_node.FullPath))
                    return File.GetLastWriteTime(_node.FullPath).ToString("g");
                if (Directory.Exists(_node.FullPath))
                    return Directory.GetLastWriteTime(_node.FullPath).ToString("g");
            }
            catch
            {
                // ignore
            }
            return string.Empty;
        }
    }

    [LocalizedProperty("${res:ProjectBrowser.Property.ReadOnly}",
        Description = "${res:ProjectBrowser.Property.ReadOnly.Description}", Category = "File")]
    public bool ReadOnly
    {
        get
        {
            try
            {
                return IsFile
                    && File.Exists(_node.FullPath)
                    && (File.GetAttributes(_node.FullPath) & System.IO.FileAttributes.ReadOnly) == System.IO.FileAttributes.ReadOnly;
            }
            catch
            {
                return false;
            }
        }
    }

    [LocalizedProperty("${res:ProjectBrowser.Property.ItemType}",
        Description = "${res:ProjectBrowser.Property.ItemType.Description}", Category = "Project Item")]
    public string ItemType => ProjectItem?.ItemType.ItemName ?? string.Empty;

    [LocalizedProperty("${res:ICSharpCode.SharpDevelop.Internal.Project.ProjectFile.BuildAction}",
        Description = "${res:ICSharpCode.SharpDevelop.Internal.Project.ProjectFile.BuildAction.Description}", Category = "Project Item")]
    [TypeConverter(typeof(ValuesConverter))]
    public string BuildAction
    {
        get => ItemType;
        set
        {
            if (!string.IsNullOrEmpty(value) && value != BuildAction)
                Change(file => SharpDevelopProjectBrowserService.SetBuildAction(file, new ItemType(value)));
        }
    }

    // As text: the project file may have a value that is newer than the three of old.
    [LocalizedProperty("${res:ICSharpCode.SharpDevelop.Internal.Project.ProjectFile.CopyToOutputDirectory}",
        Description = "${res:ICSharpCode.SharpDevelop.Internal.Project.ProjectFile.CopyToOutputDirectory.Description}", Category = "Project Item")]
    [TypeConverter(typeof(ValuesConverter))]
    public string CopyToOutputDirectory
    {
        get => ProjectItem?.GetEvaluatedMetadata("CopyToOutputDirectory") is { Length: > 0 } value ? value : NeverCopy;
        set
        {
            if (!string.IsNullOrEmpty(value) && value != CopyToOutputDirectory)
                Change(file => SharpDevelopProjectBrowserService.SetMetadata(file, "CopyToOutputDirectory", value, NeverCopy));
        }
    }

    private const string NeverCopy = nameof(Project.CopyToOutputDirectory.Never);

    [LocalizedProperty("${res:ICSharpCode.SharpDevelop.Internal.Project.ProjectFile.CustomTool}",
        Description = "${res:ICSharpCode.SharpDevelop.Internal.Project.ProjectFile.CustomTool.Description}", Category = "Project Item")]
    [RefreshProperties(RefreshProperties.All)]
    public string CustomTool
    {
        get => ProjectItem?.GetEvaluatedMetadata("Generator") ?? string.Empty;
        set
        {
            if ((value ?? string.Empty) != CustomTool)
                Change(file => SharpDevelopProjectBrowserService.SetMetadata(file, "Generator", value, string.Empty));
        }
    }

    [LocalizedProperty("${res:ICSharpCode.SharpDevelop.Internal.Project.ProjectFile.CustomToolNamespace}",
        Description = "${res:ICSharpCode.SharpDevelop.Internal.Project.ProjectFile.CustomToolNamespace.Description}", Category = "Project Item")]
    public string CustomToolNamespace
    {
        get => ProjectItem?.GetEvaluatedMetadata("CustomToolNamespace") ?? string.Empty;
        set
        {
            if ((value ?? string.Empty) == CustomToolNamespace)
                return;
            Change(file => SharpDevelopProjectBrowserService.SetMetadata(file, "CustomToolNamespace", value, string.Empty));
            if (EditableFile is { } changed && CustomToolNamespace == (value ?? string.Empty))
                CustomToolsService.RunCustomTool(changed, false);
        }
    }

    private void Change(Action<FileProjectItem> change)
    {
        if (EditableFile is not { } file)
            return;
        try
        {
            change(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ServiceSingleton.GetRequiredService<IMessageService>().ShowHandledException(ex, "${res:ProjectBrowser.ChangeProject.Failed}");
            // The row took what was chosen; it reads the value again once it is done with that.
            if (ServiceSingleton.ServiceProvider.GetService(typeof(IPropertyPadHost)) is IPropertyPadHost { Grid: { } grid })
                grid.Dispatcher.BeginInvoke(new Action(grid.Update));
        }
    }

    /// <summary>The build actions of the project, or the ways of copying, with the value of the file when it is none of them.</summary>
    private sealed class ValuesConverter : StringConverter
    {
        public override bool GetStandardValuesSupported(ITypeDescriptorContext? context) => true;

        public override bool GetStandardValuesExclusive(ITypeDescriptorContext? context) => true;

        public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext? context)
        {
            var node = context?.Instance as ProjectBrowserNodeProperties;
            bool isCopying = context?.PropertyDescriptor?.Name == nameof(CopyToOutputDirectory);
            var values = isCopying
                ? Enum.GetNames<Project.CopyToOutputDirectory>()
                : (node?.EditableFile?.Project.AvailableFileItemTypes ?? Project.ItemType.DefaultFileItems).Select(type => type.ItemName);
            var current = isCopying ? node?.CopyToOutputDirectory : node?.BuildAction;
            return new StandardValuesCollection((string.IsNullOrEmpty(current) ? values : values.Union([current])).ToArray());
        }
    }

    [LocalizedProperty("${res:ProjectBrowser.Property.Include}",
        Description = "${res:ProjectBrowser.Property.Include.Description}", Category = "Project Item")]
    public string Include => ProjectItem?.Include
        ?? (_node.Kind == ProjectBrowserNodeKind.PackageReference ? _node.PackageId : _node.IncludeHint) ?? string.Empty;

    [LocalizedProperty("${res:ProjectBrowser.Property.DependentUpon}",
        Description = "${res:ProjectBrowser.Property.DependentUpon.Description}", Category = "Project Item")]
    public string DependentUpon => ProjectItem is FileProjectItem fileItem
        ? fileItem.DependentUpon
        : ProjectItem?.GetEvaluatedMetadata("DependentUpon") ?? string.Empty;

    [LocalizedProperty("${res:ProjectBrowser.Property.Link}",
        Description = "${res:ProjectBrowser.Property.Link.Description}", Category = "Project Item")]
    public string Link => ProjectItem?.GetEvaluatedMetadata("Link") ?? string.Empty;

    [LocalizedProperty("${res:ProjectBrowser.Property.IsLinked}",
        Description = "${res:ProjectBrowser.Property.IsLinked.Description}", Category = "Project Item")]
    public bool IsLinked => ProjectItem is FileProjectItem fileItem && fileItem.IsLink;

    [LocalizedProperty("${res:ProjectBrowser.Property.HintPath}",
        Description = "${res:ProjectBrowser.Property.HintPath.Description}", Category = "Reference")]
    public string HintPath => ProjectItem?.GetEvaluatedMetadata("HintPath") ?? string.Empty;

    [LocalizedProperty("${res:ICSharpCode.SharpDevelop.Internal.Project.ProjectReference.Version}",
        Description = "${res:ICSharpCode.SharpDevelop.Internal.Project.ProjectReference.Version.Description}", Category = "Reference")]
    public string Version
    {
        get
        {
            var item = ProjectItem;
            if (item?.GetEvaluatedMetadata("Version") is { Length: > 0 } version)
            {
                return version;
            }
            return _node.Kind switch
            {
                // Not in the item with Directory.Packages.props, but in the caption: "PackageId (version)", where a version can be a range such as [1.0,2.0).
                ProjectBrowserNodeKind.PackageReference when _node.Name.Length > _node.PackageId.Length + 3
                    => _node.Name.Substring(_node.PackageId.Length + 2, _node.Name.Length - _node.PackageId.Length - 3),
                ProjectBrowserNodeKind.Reference when item is ReferenceProjectItem reference => reference.Version?.ToString() ?? string.Empty,
                _ => string.Empty,
            };
        }
    }

    [LocalizedProperty("${res:ICSharpCode.SharpDevelop.Internal.Project.ProjectReference.LocalCopy}",
        Description = "${res:ICSharpCode.SharpDevelop.Internal.Project.ProjectReference.LocalCopy.Description}", Category = "Reference")]
    public string Private => ProjectItem?.GetEvaluatedMetadata("Private") ?? string.Empty;

    private ProjectItem? ResolveProjectItem()
    {
        var project = ResolveProject();
        if (project is null)
        {
            return null;
        }

        var items = project.Items.CreateSnapshot();
        if (ReferenceItemType is { } itemType && items.FirstOrDefault(item =>
            string.Equals(item.ItemType.ItemName, itemType, StringComparison.OrdinalIgnoreCase) && IsReferenced(item)) is { } referenceItem)
        {
            return referenceItem;
        }
        if (!string.IsNullOrWhiteSpace(_node.IncludeHint))
        {
            var byInclude = items.FirstOrDefault(item =>
                string.Equals(item.Include, _node.IncludeHint, StringComparison.OrdinalIgnoreCase));
            if (byInclude is not null)
            {
                return byInclude;
            }
        }

        if (!string.IsNullOrWhiteSpace(_node.FullPath) && File.Exists(_node.FullPath))
        {
            var normalizedPath = Path.GetFullPath(_node.FullPath);
            var byPath = items.OfType<FileProjectItem>().FirstOrDefault(item =>
                string.Equals(Path.GetFullPath(item.FileName.ToString()), normalizedPath, StringComparison.OrdinalIgnoreCase));
            if (byPath is not null)
            {
                return byPath;
            }
            return project.FindFile(FileName.Create(normalizedPath)); // of a project with several target frameworks
        }

        return null;
    }

    /// <summary>IncludeHint is the path of what a reference stands for: the Include of a project, the HintPath of an assembly, and nothing
    /// that the project file knows for a package.</summary>
    private bool IsReferenced(ProjectItem item)
    {
        bool IsSame(string? name, string? other) => !string.IsNullOrEmpty(name)
            && string.Equals(name.Replace('\\', '/'), other?.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
        if (_node.Kind == ProjectBrowserNodeKind.PackageReference)
        {
            return IsSame(item.Include, _node.PackageId);
        }
        return IsSame(item.Include, _node.IncludeHint) || IsSame(item.GetEvaluatedMetadata("HintPath"), _node.IncludeHint) || IsSame(item.Include, _node.Name)
            || _node.Kind == ProjectBrowserNodeKind.Reference && item is ReferenceProjectItem reference && IsSame(reference.ShortName, _node.Name);
    }

    private IProject? ResolveProject()
    {
        if (_project is not null)
        {
            return _project;
        }

        if (_node.BoundItem is IProject directProject)
        {
            return directProject;
        }

        var solution = SD.ProjectService.CurrentSolution;
        if (solution?.Projects is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(_node.ProjectPathHint))
        {
            try
            {
                var normalizedHint = Path.GetFullPath(_node.ProjectPathHint);
                var byHint = solution.Projects.FirstOrDefault(project =>
                    string.Equals(Path.GetFullPath(project.FileName.ToString()), normalizedHint, StringComparison.OrdinalIgnoreCase));
                if (byHint is not null)
                {
                    return byHint;
                }
            }
            catch
            {
                // Ignore path normalization failures and continue.
            }
        }

        if (_node.Kind == ProjectBrowserNodeKind.Project)
        {
            return solution.Projects.FirstOrDefault(project =>
                string.Equals(project.Name, _node.Name, StringComparison.OrdinalIgnoreCase));
        }

        return null;
    }

    public override string ToString() => _node.Name;
}
