using System;
using System.Collections.Generic;
using System.Linq;
using ICSharpCode.Core;
using OpenDevelop.Extensibility.Hosting;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The status bar entries extensions show (<c>ShellExtensibility.SetStatusBarItemAsync</c>), in the order they were first
	/// set. The status bar draws them and asks <see cref="Run"/> on a click. Used on the main thread.
	/// </summary>
	public static class ExtensionStatusBarItems
	{
		static readonly List<StatusBarItemInfo> items = new();

		/// <summary>Raised on the main thread after an entry was added, changed or removed.</summary>
		public static event EventHandler Changed;

		public static IReadOnlyList<StatusBarItemInfo> Items => items.ToArray();

		public static void Set(StatusBarItemInfo item)
		{
			ArgumentNullException.ThrowIfNull(item);
			SD.MainThread.VerifyAccess();
			int index = items.FindIndex(existing => existing.Id == item.Id);
			if (index >= 0)
				items[index] = item;
			else
				items.Add(item);
			Changed?.Invoke(null, EventArgs.Empty);
		}

		public static void Remove(string id)
		{
			SD.MainThread.VerifyAccess();
			if (items.RemoveAll(existing => existing.Id == id) > 0)
				Changed?.Invoke(null, EventArgs.Empty);
		}

		/// <summary>Runs the extension command of the entry with this id, as its menu item would; false when there is none.</summary>
		public static bool Run(string id)
		{
			SD.MainThread.VerifyAccess();
			string commandType = items.FirstOrDefault(existing => existing.Id == id)?.CommandType;
			if (string.IsNullOrEmpty(commandType) || CommandWrapper.AddInTypeCommandCreator is not { } create)
				return false;
			Type type = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(commandType, false)).FirstOrDefault(t => t != null);
			if (type == null || create(type) is not { } command) {
				LoggingService.Warn($"Status bar entry '{id}': no extension command {commandType}");
				return false;
			}
			if (!command.CanExecute(null))
				return false;
			command.Execute(null);
			return true;
		}
	}
}
