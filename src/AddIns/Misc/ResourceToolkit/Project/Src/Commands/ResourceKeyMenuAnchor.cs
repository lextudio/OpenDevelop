using System;
using System.Collections.Generic;
using System.Globalization;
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

            string editTitle = result.ResourceFileContent.ContainsKey(result.Key)
                ? "${res:Hornung.ResourceToolkit.TextEditorContextMenu.EditResource}"
                : "${res:Hornung.ResourceToolkit.TextEditorContextMenu.AddResource}";
            return [
                new DynamicSubmenu(result.Key, [
                    Item(editTitle, () => EditResource(result)),
                    Item("${res:SharpDevelop.Refactoring.FindReferencesCommand}",
                        () => ResourceRefactoringService.FindReferencesAndShowInSearchPad(result.FileName, result.Key, null)),
                    Item("${res:SharpDevelop.Refactoring.RenameCommand}", () => ResourceRefactoringService.Rename(result)),
                ]),
                DynamicMenuItem.Separator,
            ];
        }

        static DynamicMenuCommand Item(string title, Action action) => new DynamicMenuCommand(title, (_, _) => SD.MainThread.InvokeAsync(action));

        static void EditResource(ResourceResolveResult result)
        {
            object value;
            string svalue = null;
            if (result.ResourceFileContent.TryGetValue(result.Key, out value)) {
                svalue = value as string;
                if (svalue == null) {
                    SD.MessageService.ShowWarning("${res:Hornung.ResourceToolkit.ResourceTypeNotSupported}");
                    return;
                }
            }

            EditStringResourceDialog dialog = new EditStringResourceDialog(result.ResourceFileContent, result.Key, svalue, false);
            if (svalue == null) {
                dialog.Title = String.Format(CultureInfo.CurrentCulture, StringParser.Parse("${res:Hornung.ResourceToolkit.CodeCompletion.AddNewDescription}"), result.ResourceFileContent.FileName);
            }
            dialog.Owner = SD.Workbench.MainWindow;
            if (dialog.ShowDialog() == true) {
                if (svalue == null) {
                    result.ResourceFileContent.Add(dialog.Key, dialog.Value);
                } else {
                    result.ResourceFileContent.SetValue(result.Key, dialog.Value);
                }
            }
        }
    }
}
