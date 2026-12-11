// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.IO;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Editor
{
	/// <summary>
	/// Allows add-ins to attach language/project-specific features to ITextEditor (one instance per ITextEditor is created).
	/// </summary>
	public interface ITextEditorExtension
	{
		/// <summary>
		/// Callback function for backend bindings to add services to ITextEditor.
		/// This is called when the file name of an ITextEditor changes.
		/// </summary>
		void Attach(ITextEditor editor);
		
		/// <summary>
		/// Callback function for backend bindings to remove all added services from ITextEditor.
		/// This is called when the file name of an ITextEditor changes, to unload all added
		/// features properly.
		/// </summary>
		void Detach();
	}
	
	/// <summary>
	/// Creates ITextEditorExtension objects for the code editor.
	/// </summary>
	/// <attribute name="extensions" use="required">
	/// Semicolon-separated list of file extensions that are handled by the text editor extension (e.g. .xaml)
	/// </attribute>
	/// <attribute name="class" use="required">
	/// Name of the ITextEditorExtension class.
	/// </attribute>
	/// <usage>Only in /SharpDevelop/ViewContent/TextEditor/Extensions</usage>
	/// <returns>
	/// The ILanguageBinding object.
	/// </returns>
#pragma warning disable OD0001 // The IDE's own AddIn tree: the generated manifests are read through it.
	public class TextEditorExtensionDoozer : IDoozer
#pragma warning restore OD0001
	{
		public bool HandleConditions {
			get {
				return false;
			}
		}
		
		public object BuildItem(BuildItemArgs args)
		{
			ITextEditor editor = (ITextEditor)args.Parameter;
			string[] extensions = args.Codon["extensions"].Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
			if (CanAttach(extensions, args.Codon.Properties["fileNamePattern"], editor.FileName)) {
				// An extension's margin, CodeLens or tagger provider is told the editor's file, so an editor without one (a
				// decompiled view, say) gets none: the extension could not name its document.
				bool namesFile = ICSharpCode.SharpDevelop.Extensibility.SDExtensibilityHost.IsDocumentFile(editor.FileName);
				// An extension's margin provider (it may run out of process): the IDE renders its content in the editor.
				string margin = args.Codon.Properties["margin"];
				if (!string.IsNullOrEmpty(margin)) {
					if (!namesFile)
						return null;
					Type type = args.AddIn.FindType(args.Codon["class"])
						?? throw new InvalidOperationException("Cannot find the class of text view margin " + args.Codon.Id);
					return new ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin(type,
						OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Parse(margin)) {
						Before = (args.Codon.Properties["marginBefore"] ?? string.Empty).Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries),
						After = (args.Codon.Properties["marginAfter"] ?? string.Empty).Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries),
						Length = double.TryParse(args.Codon.Properties["marginLength"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double length) && length > 0
							? length : (double?)null,
						Star = double.TryParse(args.Codon.Properties["marginStar"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double star) && star > 0
							? star : (double?)null,
					};
				}
				// An extension's CodeLens provider (it may run out of process): the IDE shows its lenses with the OpenLens ones.
				if (string.Equals(args.Codon.Properties["codeLens"], "true", StringComparison.OrdinalIgnoreCase)) {
					if (!namesFile)
						return null;
					Type type = args.AddIn.FindType(args.Codon["class"])
						?? throw new InvalidOperationException("Cannot find the class of CodeLens provider " + args.Codon.Id);
					int.TryParse(args.Codon.Properties["priority"], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int priority);
					return new ICSharpCode.SharpDevelop.Extensibility.ExtensionCodeLensProvider(type, priority,
						string.Equals(args.Codon.Properties["createWhenVisible"], "true", StringComparison.OrdinalIgnoreCase));
				}
				// An extension's tagger provider (it may run out of process): the IDE shows its tags as text markers.
				if (string.Equals(args.Codon.Properties["tagger"], "true", StringComparison.OrdinalIgnoreCase)) {
					if (!namesFile)
						return null;
					Type type = args.AddIn.FindType(args.Codon["class"])
						?? throw new InvalidOperationException("Cannot find the class of tagger " + args.Codon.Id);
					return new ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewTagger(type);
				}
				object item = args.AddIn.CreateObject(args.Codon["class"]);
				// An OpenDevelop.Extensibility text view extension: attached through the editor as an IServiceProvider.
				if (item is OpenDevelop.Extensibility.Editor.TextViewExtension viewExtension)
					return new TextViewExtensionAdapter(viewExtension);
				return item;
			} else {
				return null;
			}
		}
		
		sealed class TextViewExtensionAdapter : ITextEditorExtension
		{
			readonly OpenDevelop.Extensibility.Editor.TextViewExtension extension;

			public TextViewExtensionAdapter(OpenDevelop.Extensibility.Editor.TextViewExtension extension)
			{
				this.extension = extension;
			}

			public void Attach(ITextEditor editor) => extension.Attach(editor);

			public void Detach() => extension.Detach();
		}

		/// <summary>
		/// Whether an extension for these file name extensions, or for files whose full path (with '/' separators) matches
		/// <paramref name="fileNamePattern"/> (a regular expression, case-insensitive), attaches to the file. With neither, it
		/// attaches to every file.
		/// </summary>
		public static bool CanAttach(string[] extensions, string fileNamePattern, string fileName)
		{
			bool hasPattern = !string.IsNullOrEmpty(fileNamePattern);
			if (extensions.Length == 0 && !hasPattern)
				return true;
			if (string.IsNullOrEmpty(fileName))
				return false;
			string fileExtension = Path.GetExtension(fileName);
			foreach (string ext in extensions) {
				if (string.Equals(ext, fileExtension, StringComparison.OrdinalIgnoreCase))
					return true;
			}
			return hasPattern && System.Text.RegularExpressions.Regex.IsMatch(fileName.Replace('\\', '/'), fileNamePattern,
				System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
		}
	}
}
