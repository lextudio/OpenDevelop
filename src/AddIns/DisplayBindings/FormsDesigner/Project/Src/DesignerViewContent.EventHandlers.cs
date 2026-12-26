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
using System.Linq;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Gui;

namespace ICSharpCode.FormsDesigner
{
	/// <summary>The methods of a form that the rows of the Events view offer.</summary>
	public partial class FormsDesignerViewContent
	{
		/// <summary>Only those in the form's main file: there the design host looks for the method, and it would write a second one of the
		/// same name for a method in another part of the class.</summary>
		IReadOnlyList<string> FindEventHandlers(string handlerTypeName)
		{
			// A form can also be a single file.
			var main = SourceFiles.FirstOrDefault(item => item.Key != DesignerCodeFile);
			var file = main.Key ?? DesignerCodeFile;
			if (EventHandlerSignature.KnownEventArgsTypeName(handlerTypeName) is not { } argsType
				|| EventHandlerMethods.ClassWithMethod(DesignerCodeFile.FileName.ToString(), DesignerCodeFileContent, "InitializeComponent") is not { } form)
				return Array.Empty<string>();
			return EventHandlerMethods.Find(file.FileName.ToString(), LiveEditor(file)?.Document.Text ?? main.Value?.Text ?? DesignerCodeFileContent, form, argsType)
				.Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
		}

		sealed partial class RemoteComponentPropertyProxy : IEventHandlerCandidates
		{
			bool IEventHandlerCandidates.ListsEventHandlers => true;

			Task<IReadOnlyList<string>> IEventHandlerCandidates.GetEventHandlersAsync(string eventName)
				=> Task.FromResult(owner.FindEventHandlers(remoteEvents.FirstOrDefault(item => item.Name == eventName)?.HandlerTypeName));
		}
	}
}
