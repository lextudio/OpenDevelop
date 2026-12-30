using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hornung.ResourceToolkit.Gui;
using Hornung.ResourceToolkit.Refactoring;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace Hornung.ResourceToolkit.Commands
{
    public static class FindMissingResourceKeysHelper
    {
        public static Task RunAsync(SearchScope scope)
            => SD.MainThread.InvokeAsync(() => ResourceRefactoringService.ShowReferencesInSearchPad(
                ResourceRefactoringService.FindReferencesToMissingKeys(null, scope), StringParser.Parse("${res:Hornung.ResourceToolkit.FindMissingResourceKeys}")));
    }

    /// <summary>Tools &gt; Resource Toolkit &gt; Find Missing Resource Keys &gt; Whole Solution.</summary>
    [Contribution]
    public sealed class FindMissingResourceKeysWholeSolutionCommand : Command
    {
        public override CommandConfiguration CommandConfiguration => new("${res:Dialog.NewProject.SearchReplace.LookIn.WholeSolution}") {
            Placements = [ResourceToolkitExtension.FindMissingMenu],
            Order = 10,
            EnabledWhen = ResourceToolkitExtension.SolutionOpen,
        };

        public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
            => FindMissingResourceKeysHelper.RunAsync(SearchScope.WholeSolution);
    }

    /// <summary>Whole Project: needs a current project.</summary>
    [Contribution]
    public sealed class FindMissingResourceKeysCurrentProjectCommand : Command
    {
        public override CommandConfiguration CommandConfiguration => new("${res:Dialog.NewProject.SearchReplace.LookIn.WholeProject}") {
            Placements = [ResourceToolkitExtension.FindMissingMenu],
            Order = 20,
            EnabledWhen = ResourceToolkitExtension.ProjectCurrent,
        };

        public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
            => FindMissingResourceKeysHelper.RunAsync(SearchScope.CurrentProject);
    }

    /// <summary>All Open Documents: needs an open document window.</summary>
    [Contribution]
    public sealed class FindMissingResourceKeysOpenFilesCommand : Command
    {
        public override CommandConfiguration CommandConfiguration => new("${res:Dialog.NewProject.SearchReplace.LookIn.AllOpenDocuments}") {
            Placements = [ResourceToolkitExtension.FindMissingMenu],
            Order = 30,
            EnabledWhen = ResourceToolkitExtension.DocumentActive,
        };

        public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
            => FindMissingResourceKeysHelper.RunAsync(SearchScope.OpenFiles);
    }

    /// <summary>Current Document: needs an active document window.</summary>
    [Contribution]
    public sealed class FindMissingResourceKeysCurrentFileCommand : Command
    {
        public override CommandConfiguration CommandConfiguration => new("${res:Dialog.NewProject.SearchReplace.LookIn.CurrentDocument}") {
            Placements = [ResourceToolkitExtension.FindMissingMenu],
            Order = 40,
            EnabledWhen = ResourceToolkitExtension.DocumentActive,
        };

        public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
            => FindMissingResourceKeysHelper.RunAsync(SearchScope.CurrentFile);
    }

    /// <summary>Tools &gt; Resource Toolkit &gt; Find Unused Resource Keys.</summary>
    [Contribution]
    public sealed class FindUnusedResourceKeysCommand : Command
    {
        public override CommandConfiguration CommandConfiguration => new("${res:Hornung.ResourceToolkit.FindUnusedResourceKeys}") {
            Placements = [ResourceToolkitExtension.ToolsMenu],
            Order = 20,
            EnabledWhen = ResourceToolkitExtension.SolutionOpen,
        };

        public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
        {
            if (!await SD.MainThread.InvokeAsync(Run))
                await Extensibility.Shell().ShowPromptAsync("${res:Hornung.ResourceToolkit.UnusedResourceKeys.NotFound}", PromptOptions.InformationConfirm, cancellationToken);
        }

        /// <summary>Shows the unused keys; false when there are none.</summary>
        static bool Run()
        {
            ICollection<ResourceItem> unusedKeys;

            unusedKeys = ResourceRefactoringService.FindUnusedKeys(null);

            if (unusedKeys == null) {
                return true;
            }

            if (unusedKeys.Count == 0) {
                return false;
            }

            IWorkbench workbench = SD.Workbench;
            if (workbench != null) {
                UnusedResourceKeysViewContent vc = new UnusedResourceKeysViewContent(unusedKeys);
                workbench.ShowView(vc);
            }
            return true;
        }
    }
}
