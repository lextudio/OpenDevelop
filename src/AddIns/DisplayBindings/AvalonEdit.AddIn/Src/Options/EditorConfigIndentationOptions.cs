using System;
using System.ComponentModel;
using System.Reflection;

using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.EditorConfigResolver;

namespace ICSharpCode.AvalonEdit.AddIn.Options
{
	/// <summary>
	/// The per-document option layer for .editorconfig indentation (doc/technotes/editorconfig.md). It owns a private copy of
	/// the AvalonEdit options of the wrapped editor and overrides only ConvertTabsToSpaces and IndentationSize, and only
	/// for the values the document's configuration defines; everything else, including later Tools > Options changes to the
	/// properties the configuration leaves open, follows the wrapped options. Nothing here writes to a shared options object.
	/// </summary>
	sealed class EditorConfigIndentationOptions : ITextEditorOptions, INotifyPropertyChanged, IDisposable
	{
		readonly EffectiveEditorConfiguration configuration;
		readonly TextEditorOptions wrappedAvalonEdit;
		readonly ITextEditorOptions wrappedEditor;
		readonly TextEditorOptions avalonEditOptions;
		EditorConfigIndentation indentation;
		bool disposed;

		public EditorConfigIndentationOptions(EffectiveEditorConfiguration configuration, TextEditorOptions wrappedAvalonEdit, ITextEditorOptions wrappedEditor)
		{
			this.configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
			this.wrappedAvalonEdit = wrappedAvalonEdit ?? throw new ArgumentNullException(nameof(wrappedAvalonEdit));
			this.wrappedEditor = wrappedEditor ?? throw new ArgumentNullException(nameof(wrappedEditor));
			avalonEditOptions = new TextEditorOptions(wrappedAvalonEdit);
			UpdateOverriddenProperties();
			wrappedAvalonEdit.PropertyChanged += OnWrappedAvalonEditPropertyChanged;
			wrappedEditor.PropertyChanged += OnWrappedEditorPropertyChanged;
		}

		/// <summary>The AvalonEdit options to assign to the TextEditor.</summary>
		public TextEditorOptions TextEditorOptions => avalonEditOptions;

		public EditorConfigIndentation Indentation => indentation;

		/// <summary>Raised after the effective indentation was recomputed because the wrapped (baseline) options changed.</summary>
		public event EventHandler IndentationChanged;

		void UpdateOverriddenProperties()
		{
			// The baseline is whatever the wrapped options say now (Tools > Options, or the C# project policy on top of it).
			indentation = EditorConfigIndentation.From(configuration, wrappedAvalonEdit.ConvertTabsToSpaces);
			avalonEditOptions.ConvertTabsToSpaces = indentation.ConvertTabsToSpaces ?? wrappedAvalonEdit.ConvertTabsToSpaces;
			avalonEditOptions.IndentationSize = indentation.Size ?? wrappedAvalonEdit.IndentationSize;
			IndentationChanged?.Invoke(this, EventArgs.Empty);
		}

		void OnWrappedAvalonEditPropertyChanged(object sender, PropertyChangedEventArgs e)
		{
			if (disposed)
				return;
			if (e.PropertyName == nameof(TextEditorOptions.IndentationSize) || e.PropertyName == nameof(TextEditorOptions.IndentationString)
				|| e.PropertyName == nameof(TextEditorOptions.ConvertTabsToSpaces)) {
				UpdateOverriddenProperties();
			} else if (e.PropertyName != null) {
				PropertyInfo property = typeof(TextEditorOptions).GetProperty(e.PropertyName);
				if (property != null && property.CanWrite)
					property.SetValue(avalonEditOptions, property.GetValue(wrappedAvalonEdit));
			}
			OnPropertyChanged(e.PropertyName);
		}

		void OnWrappedEditorPropertyChanged(object sender, PropertyChangedEventArgs e)
		{
			if (!disposed)
				OnPropertyChanged(e.PropertyName);
		}

		public void Dispose()
		{
			if (disposed)
				return;
			disposed = true;
			wrappedAvalonEdit.PropertyChanged -= OnWrappedAvalonEditPropertyChanged;
			wrappedEditor.PropertyChanged -= OnWrappedEditorPropertyChanged;
		}

		public event PropertyChangedEventHandler PropertyChanged;

		void OnPropertyChanged(string propertyName)
		{
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
		}

		#region ITextEditorOptions
		public int IndentationSize => avalonEditOptions.IndentationSize;
		public string IndentationString => avalonEditOptions.IndentationString;
		public bool ConvertTabsToSpaces => avalonEditOptions.ConvertTabsToSpaces;
		public bool AutoInsertBlockEnd => wrappedEditor.AutoInsertBlockEnd;
		public int VerticalRulerColumn => wrappedEditor.VerticalRulerColumn;
		public bool UnderlineErrors => wrappedEditor.UnderlineErrors;
		public string FontFamily => wrappedEditor.FontFamily;
		public double FontSize => wrappedEditor.FontSize;
		#endregion
	}
}
