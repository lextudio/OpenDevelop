using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Hornung.ResourceToolkit.Gui;
using Hornung.ResourceToolkit.Refactoring;
using Hornung.ResourceToolkit.Resolver;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Gui;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace Hornung.ResourceToolkit.Commands
{
    /// <summary>
    /// The resource key at the caret in the text editor's context menu: a submenu named after it, to edit or add it, find
    /// its references and rename it.
    /// </summary>
    [Contribution]
    public sealed class ResourceKeyMenuAnchor : DynamicCommandAnchor
    {
        public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Resource key") {
            Placements = [CommandPlacement.KnownPlacements.TextEditorContextMenu],
        };

        protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
        {
            ITextEditor editor = SDExtensibilityHost.CallerOf(context) as ITextEditor;
            if (editor == null) {
                return Array.Empty<DynamicMenuItem>();
            }

            ResourceResolveResult result = ResourceResolverService.Resolve(editor.FileName, editor.Document.Text, editor.Caret.Offset, null);
            if (result == null || result.ResourceFileContent == null || result.Key == null) {
                return Array.Empty<DynamicMenuItem>();
            }

            bool exists;
            try {
                exists = result.ResourceFileContent.ContainsKey(result.Key);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or InvalidDataException) {
                AddInLog.Log.Warn("ResourceToolkit: Could not read '" + result.FileName + "': " + ex.Message);
                return Array.Empty<DynamicMenuItem>();
            }

            string editTitle = exists
                ? "${res:Hornung.ResourceToolkit.TextEditorContextMenu.EditResource}"
                : "${res:Hornung.ResourceToolkit.TextEditorContextMenu.AddResource}";
            return [
                new DynamicSubmenu(result.Key, [
                    new DynamicMenuCommand(editTitle, (_, cancellationToken) => EditResourceAsync(result, cancellationToken)),
                    Item("${res:SharpDevelop.Refactoring.FindReferencesCommand}",
                        () => ResourceRefactoringService.FindReferencesAndShowInSearchPad(result.FileName, result.Key, null)),
                    Item("${res:SharpDevelop.Refactoring.RenameCommand}", () => ResourceRefactoringService.Rename(result)),
                ]),
                DynamicMenuItem.Separator,
            ];
        }

        static DynamicMenuCommand Item(string title, Action action) => new DynamicMenuCommand(title, (_, _) => SD.MainThread.InvokeAsync(action));

        async Task EditResourceAsync(ResourceResolveResult result, CancellationToken cancellationToken)
        {
            if (result.ResourceFileContent.TryGetValue(result.Key, out object value) && value is not string) {
                await Extensibility.Shell().ShowPromptAsync("${res:Hornung.ResourceToolkit.ResourceTypeNotSupported}", PromptOptions.WarningConfirm, cancellationToken);
                return;
            }
            await SD.MainThread.InvokeAsync(() => EditResource(result, value as string));
        }

        static void EditResource(ResourceResolveResult result, string svalue)
        {

            EditStringResourceDialog dialog = new EditStringResourceDialog(result.ResourceFileContent, result.Key, svalue, false);
            if (svalue == null) {
                dialog.Title = String.Format(CultureInfo.CurrentCulture, StringParser.Parse("${res:Hornung.ResourceToolkit.CodeCompletion.AddNewDescription}"), result.ResourceFileContent.FileName);
            }
            dialog.Owner = SD.Workbench.MainWindow;
            if (dialog.ShowDialog() == true) {
                ResourceRefactoringService.TryChange(result.ResourceFileContent, () => {
                    if (svalue == null) {
                        result.ResourceFileContent.Add(dialog.Key, dialog.Value);
                    } else {
                        result.ResourceFileContent.SetValue(result.Key, dialog.Value);
                    }
                });
            }
        }
    }
}
