#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Documents;

using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.WpfDesign.AddIn.OutOfProcess
{
	static class RichTextRuns
	{
		/// <summary>
		/// Brings what was typed into the document. A RichTextBox puts typed characters there only when it has time for it, so the last
		/// ones can still be missing. There is no method for it; the commands of the editor begin with it, and this one changes no text.
		/// </summary>
		public static void CompleteTyping(RichTextBox editor) => EditingCommands.MoveToDocumentEnd.Execute(null, editor);

		/// <summary>The runs that have a text, or one empty run: replacing text can leave empty ones behind.</summary>
		public static List<DesignerRichTextRun> WithoutEmpty(IEnumerable<DesignerRichTextRun> runs)
			=> runs.Where(run => !string.IsNullOrEmpty(run.Text)).DefaultIfEmpty(new DesignerRichTextRun()).ToList();

		/// <summary>Whether both show the same text in the same format, however it is cut into runs.</summary>
		public static bool AreEqual(IEnumerable<DesignerRichTextRun> first, IEnumerable<DesignerRichTextRun> second)
			=> Characters(first).SequenceEqual(Characters(second));

		static IEnumerable<object> Characters(IEnumerable<DesignerRichTextRun> runs) => runs.SelectMany(run => (run.Text ?? "")
			.Select(c => (object)(c, run.Bold, run.Italic, run.Underline, run.Strikethrough, run.Foreground, run.FontFamily, run.FontSize)));
	}
}
