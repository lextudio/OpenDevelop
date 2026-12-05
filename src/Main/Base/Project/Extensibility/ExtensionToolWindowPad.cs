using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Workbench;
using Microsoft.VisualStudio.Threading;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The pad of an extension tool window (doc/technotes/extensibility-v2-design.md, phase 4): it asks for the content
	/// off the UI thread, then parses the XAML on the UI thread and binds it to the session's data context. The XAML is
	/// parsed with the IDE's own XAML reader, so it may name only framework types; nothing of the extension is loaded.
	/// </summary>
	public sealed class ExtensionToolWindowPad : IPadContent
	{
		readonly ContentControl control = new ContentControl();
		ToolWindowSession session;
		bool disposed;

		public ExtensionToolWindowPad(Type toolWindowType, Func<CancellationToken, Task<ToolWindowSession>> createSession)
		{
			ToolWindowType = toolWindowType ?? throw new ArgumentNullException(nameof(toolWindowType));
			if (createSession == null)
				throw new ArgumentNullException(nameof(createSession));
			Loaded = SD.JoinableTaskFactory.RunAsync(async () => {
				await TaskScheduler.Default;
				ToolWindowSession created;
				try {
					created = await createSession(CancellationToken.None).ConfigureAwait(false);
				} catch (Exception ex) {
					await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
					ShowError(ex);
					return;
				}
				await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
				if (disposed) {
					created.Dispose();
					return;
				}
				session = created;
				try {
					var root = (FrameworkElement)XamlReader.Parse(created.Xaml);
					root.DataContext = created.DataContext;
					Root = root;
					control.Content = root;
				} catch (Exception ex) {
					ShowError(ex);
				}
			}).Task;
		}

		void ShowError(Exception ex)
		{
			LoggingService.Error("Extension tool window " + ToolWindowType.FullName + " failed to load", ex);
			control.Content = new TextBlock { Text = "The tool window failed to load: " + ex.Message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8) };
		}

		public Type ToolWindowType { get; }

		/// <summary>Completes when the content was rendered or its failure shown.</summary>
		public Task Loaded { get; }

		/// <summary>The parsed XAML root, or null until it is rendered (or when loading failed).</summary>
		public FrameworkElement Root { get; private set; }

		public object Control => control;

		public object InitiallyFocusedControl => null;

		public object GetService(Type serviceType) => null;

		public void Dispose()
		{
			disposed = true;
			session?.Dispose();
			session = null;
		}
	}
}
