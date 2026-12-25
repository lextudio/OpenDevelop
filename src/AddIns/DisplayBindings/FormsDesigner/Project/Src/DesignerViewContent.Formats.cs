// Copyright (c) 2026 OpenDevelop contributors
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.

using System;
using System.Collections.Generic;

using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner
{
	/// <summary>The rows of the Properties pad whose text has a dialog of its own: the format of a list's items and the mask of a box.</summary>
	public partial class FormsDesignerViewContent
	{
		static Type FormatEditorFor(DesignerPropertyInfo property) => property.IsReadOnly || property.TypeName != "System.String" ? null : property.Name switch {
			"FormatString" => typeof(FormatStringEditor), "Mask" => typeof(MaskEditor), _ => null
		};

		/// <summary>Sets the format of a list. The list uses it only when its FormattingEnabled is true, so that is part of the same step.</summary>
		internal System.Threading.Tasks.Task SetFormatStringAsync(string componentName, string format)
			=> ReplaceRemoteDocumentsAsync(target => {
				var sourceName = DesignerCodeFile.FileName.ToString();
				var (source, component) = (target.SourceTexts[sourceName], NameInCode(componentName));
				if (format.Length > 0)
					source = ResourceImageSourceBinding.SetAssignment(source, IsVisualBasicForm, component, "FormattingEnabled", IsVisualBasicForm ? "True" : "true");
				target.SourceTexts[sourceName] = ResourceImageSourceBinding.SetAssignment(source, IsVisualBasicForm, component, "FormatString", format.Length == 0 ? ""
					: IsVisualBasicForm ? "\"" + format.Replace("\"", "\"\"") + "\"" : Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(format, quote: true));
			});

		/// <summary>A mask can differ in each language of a form, so the design host decides where it goes.</summary>
		internal async System.Threading.Tasks.Task SetMaskAsync(string componentName, string mask)
		{
			var outcome = await SetRemotePropertyAsync(componentName, "Mask", mask);
			if (!outcome.Accepted) throw new FormsDesignerLoadException(outcome.Error);
		}
	}
}
