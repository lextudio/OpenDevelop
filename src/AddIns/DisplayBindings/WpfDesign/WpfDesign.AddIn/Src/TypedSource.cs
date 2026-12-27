// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Xml;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using OpenDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.WpfDesign.AddIn
{
	/// <summary>
	/// Follows the source of a page while it is typed: once the keys have rested for a moment, <c>show</c> is asked to bring the
	/// design up to date. Only one call runs at a time; what is typed during it leads to another one.
	/// </summary>
	sealed class TypedSource : IDisposable
	{
		static readonly TimeSpan rest = TimeSpan.FromMilliseconds(500);

		readonly Func<Task<bool>> show;
		readonly DispatcherTimer timer;
		IDocument? document;
		bool showing;

		/// <param name="show">Returns false when it could not be done now and has to be tried again.</param>
		public TypedSource(Func<Task<bool>> show, TimeSpan? pause = null)
		{
			this.show = show;
			timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = pause ?? rest };
			timer.Tick += OnRest;
		}

		public void Watch(IDocument? source)
		{
			if (document == source)
				return;
			if (document != null)
				document.TextChanged -= OnTextChanged;
			document = source;
			if (document != null)
				document.TextChanged += OnTextChanged;
		}

		void OnTextChanged(object? sender, TextChangeEventArgs e) => Restart();

		void Restart()
		{
			timer.Stop();
			if (document != null)
				timer.Start();
		}

		async void OnRest(object? sender, EventArgs e)
		{
			timer.Stop();
			if (showing) {
				timer.Start();
				return;
			}
			showing = true;
			var done = true;
			try {
				done = await show();
			} catch (Exception exception) {
				// The design stays as it is. It takes the text anyway when it becomes the active view.
				if (exception is not OperationCanceledException)
					AddInLog.Log.Warn("WPF designer: the design could not follow the source: " + exception.Message);
			} finally {
				showing = false;
			}
			if (!done)
				Restart();
		}

		public void Dispose()
		{
			Watch(null);
			timer.Stop();
		}

		/// <summary>Why this text is not even XML, as it is most of the time while a tag is typed; null when it is. The prefixes of
		/// namespaces are not checked: a project can declare them for all of its files.</summary>
		public static string? WhyNotXml(string text)
		{
			try {
				using var reader = new XmlTextReader(new StringReader(text)) { Namespaces = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
				while (reader.Read()) {
				}
				return null;
			} catch (XmlException exception) {
				return exception.Message;
			}
		}

		public static int ErrorsOf(DesignerSessionState state)
			=> state.Diagnostics.Count(diagnostic => !string.Equals(diagnostic.Severity, "Warning", StringComparison.OrdinalIgnoreCase));

		/// <summary>Why the design keeps its last picture: the host refused the text, or left out something that has an error the shown
		/// design did not have, as an element whose name is only half there. Null when the new design can be shown.</summary>
		public static string? WhyNotShown(DesignerSessionState typed, int shownErrors)
			=> !typed.Accepted ? typed.Error ?? ""
				: ErrorsOf(typed) > shownErrors ? typed.Diagnostics.Last(diagnostic => !string.Equals(diagnostic.Severity, "Warning", StringComparison.OrdinalIgnoreCase)).Message
				: null;
	}
}
