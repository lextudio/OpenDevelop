// Copyright (c) AlphaSierraPapa for the SharpDevelop Team (for details please see \doc\copyright.txt)
// This code is distributed under the GNU LGPL (for details please see \doc\license.txt)

using System;
using System.Linq;
using System.Text.Json;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.SharpDevelop.DevFlow
{
	[DevFlowUIThread]
	public static class ExtensibilityDevFlowActions
	{
		[DevFlowAction("od.menu.invoke-path", Description = "Run the MenuItem with this id under this AddInTree path through the menu's own command creation (CommandWrapper, including the OpenDevelop.Extensibility hook). An extension command is awaited to completion with JoinableTaskFactory.Run; a legacy command is executed. Returns the kind and type of the command that ran")]
		public static string InvokeMenuItem(string path, string id)
		{
			try {
				Codon codon = SD.AddInTree.GetTreeNode(path, throwOnNotFound: false)?.Codons.FirstOrDefault(c => c.Id == id);
				if (codon == null)
					return JsonSerializer.Serialize(new { success = false, error = "No codon '" + id + "' under " + path });
				System.Windows.Input.ICommand command = CommandWrapper.CreateLazyCommand(codon, Array.Empty<ICondition>());
				if (CommandWrapper.Unwrap(command) is ExtensionCommandAdapter adapter) {
					SD.JoinableTaskFactory.Run(() => adapter.ExecuteAsync());
					return JsonSerializer.Serialize(new { success = true, kind = "extension", type = adapter.Command.GetType().FullName });
				}
				command.Execute(null);
				return JsonSerializer.Serialize(new { success = true, kind = "legacy", type = CommandWrapper.Unwrap(command)?.GetType().FullName });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}
	}
}
