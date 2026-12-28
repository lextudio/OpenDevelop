#nullable enable
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.WpfDesign.AddIn.OutOfProcess
{
	static class RichTextRuns
	{
		/// <summary>Whether both show the same text in the same format, however it is cut into runs.</summary>
		public static bool AreEqual(IEnumerable<DesignerRichTextRun> first, IEnumerable<DesignerRichTextRun> second)
			=> Characters(first).SequenceEqual(Characters(second));

		static IEnumerable<object> Characters(IEnumerable<DesignerRichTextRun> runs) => runs.SelectMany(run => (run.Text ?? "")
			.Select(c => (object)(c, run.Bold, run.Italic, run.Underline, run.Strikethrough, run.Foreground, run.FontFamily, run.FontSize)));
	}
}
