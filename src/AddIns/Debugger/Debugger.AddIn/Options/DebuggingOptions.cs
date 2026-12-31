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
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Xml.Serialization;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Debugging;

namespace ICSharpCode.SharpDevelop.Services
{
	public enum ShowIntegersAs { Decimal, Hexadecimal, Both };

	public class DebuggingOptions: IDebuggerOptions
	{
		public static DebuggingOptions Instance {
			get { return new DebuggingOptions(); }
		}

		public IPropertyService PS {
			get { return SD.GetService<IPropertyService>(); }
		}

		public bool EnableJustMyCode {
			get { return PS.Get<bool>("Debugger.EnableJustMyCode", true); }
			set { PS.Set<bool>("Debugger.EnableJustMyCode", value); }
		}

		/// <summary>Whether a console program being debugged runs in the Terminal window, which takes its input, rather than with its output in the Debug window. Off Windows also one that runs without the debugger.</summary>
		public bool RunConsoleProgramsInTerminal {
			// The integration tests read a program's output in the Debug window; the one about the terminal turns this on.
			get { return PS.Get<bool>("Debugger.RunConsoleProgramsInTerminal", !TestMode.IsActive); }
			set { PS.Set<bool>("Debugger.RunConsoleProgramsInTerminal", value); }
		}

		/// <summary>Whether a stop in one program being debugged stops the others too, and Continue runs them all on.</summary>
		public bool BreakAllProcesses {
			get { return PS.Get<bool>("Debugger.BreakAllProcesses", true); }
			set { PS.Set<bool>("Debugger.BreakAllProcesses", value); }
		}

		public bool SuppressJITOptimization {
			get { return PS.Get<bool>("Debugger.SuppressJITOptimization", true); }
			set { PS.Set<bool>("Debugger.SuppressJITOptimization", value); }
		}

		/// <summary>Off unless chosen: every start then compiles the framework code it uses, which takes a large program about a second more.</summary>
		public bool SuppressNGENOptimization {
			get { return PS.Get<bool>("Debugger.SuppressNGENOptimization", false); }
			set { PS.Set<bool>("Debugger.SuppressNGENOptimization", value); }
		}

		internal const string StepOnlyCurrentThreadProperty = "Debugger.StepOnlyCurrentThread";

		/// <summary>Whether a step keeps the other threads suspended.</summary>
		public bool StepOnlyCurrentThread {
			get { return PS.Get<bool>(StepOnlyCurrentThreadProperty, false); }
			set { PS.Set<bool>(StepOnlyCurrentThreadProperty, value); }
		}

		internal const string ShowPerfTipsProperty = "Debugger.ShowPerfTips";

		/// <summary>Whether the time a step or a run to a breakpoint took is shown at the end of the line it stopped on.</summary>
		public bool ShowPerfTips {
			get { return PS.Get<bool>(ShowPerfTipsProperty, true); }
			set { PS.Set<bool>(ShowPerfTipsProperty, value); }
		}

		/// <summary>Whether each line of the stopped method shows the values of its variables after its end.</summary>
		public bool ShowInlineValues {
			get { return PS.Get<bool>("Debugger.ShowInlineValues", true); }
			set { PS.Set<bool>("Debugger.ShowInlineValues", value); }
		}

		/// <summary>Whether the lines of the stopped method that this call cannot reach any more are faded.</summary>
		public bool FadeCodeThatWillNotRun {
			get { return PS.Get<bool>("Debugger.FadeCodeThatWillNotRun", true); }
			set { PS.Set<bool>("Debugger.FadeCodeThatWillNotRun", value); }
		}

		public bool StepOverDebuggerAttributes {
			get { return PS.Get<bool>("Debugger.StepOverDebuggerAttributes", true); }
			set { PS.Set<bool>("Debugger.StepOverDebuggerAttributes", value); }
		}

		public bool StepOverAllProperties {
			get { return PS.Get<bool>("Debugger.StepOverAllProperties", false); }
			set { PS.Set<bool>("Debugger.StepOverAllProperties", value); }
		}

		public bool StepOverFieldAccessProperties {
			get { return PS.Get<bool>("Debugger.StepOverFieldAccessProperties", true); }
			set { PS.Set<bool>("Debugger.StepOverFieldAccessProperties", value); }
		}

		public IEnumerable<string> SymbolsSearchPaths {
			get { return PS.GetList<string>("Debugger.SymbolsSearchPaths"); }
			set { PS.SetList<string>("Debugger.SymbolsSearchPaths", value); }
		}

		/// <summary>
		/// Whether the PDB of a library without one is looked for on <see cref="SymbolServers"/>. Off until the user asks for it: it tells
		/// the servers which libraries a program uses.
		/// </summary>
		public bool UseSymbolServers {
			get { return PS.Get<bool>("Debugger.UseSymbolServers", false); }
			set { PS.Set<bool>("Debugger.UseSymbolServers", value); }
		}

		static readonly string[] DefaultSymbolServers = { "https://msdl.microsoft.com/download/symbols", "https://symbols.nuget.org/download/symbols" };

		/// <summary>The addresses of the symbol servers, asked in this order.</summary>
		public IEnumerable<string> SymbolServers {
			get { return PS.Contains("Debugger.SymbolServers") ? PS.GetList<string>("Debugger.SymbolServers") : DefaultSymbolServers; }
			set { PS.SetList<string>("Debugger.SymbolServers", value); }
		}

		internal const string PauseOnHandledExceptionsProperty = "Debugger.PauseOnHandledExceptions";
		internal const string ExceptionFilterListProperty = "Debugger.ExceptionFilterList";

		public bool PauseOnHandledExceptions {
			get { return PS.Get<bool>(PauseOnHandledExceptionsProperty, false); }
			set { PS.Set<bool>(PauseOnHandledExceptionsProperty, value); }
		}

		public IEnumerable<ExceptionFilterEntry> ExceptionFilterList {
			get { return PS.GetList<ExceptionFilterEntry>(ExceptionFilterListProperty); }
			set { PS.SetList<ExceptionFilterEntry>(ExceptionFilterListProperty, value); }
		}
		
		public bool AskForArguments {
			get { return PS.Get<bool>("Debugger.AskForArguments", false); }
			set { PS.Set<bool>("Debugger.AskForArguments", value); }
		}
		
		public bool BreakAtBeginning {
			get { return PS.Get<bool>("Debugger.BreakAtBeginning", false); }
			set { PS.Set<bool>("Debugger.BreakAtBeginning", value); }
		}

		public bool EnableHotReload {
			get { return ICSharpCode.SharpDevelop.Project.HotReload.HotReloadService.IsEnabled; }
			set { ICSharpCode.SharpDevelop.Project.HotReload.HotReloadService.IsEnabled = value; }
		}

		public bool HotReloadOnFileSave {
			get { return ICSharpCode.SharpDevelop.Project.HotReload.HotReloadService.ApplyOnFileSave; }
			set { ICSharpCode.SharpDevelop.Project.HotReload.HotReloadService.ApplyOnFileSave = value; }
		}
		
		public ShowIntegersAs ShowIntegersAs {
			get { return PS.Get<ShowIntegersAs>("Debugger.ShowIntegersAs", ShowIntegersAs.Decimal); }
			set { PS.Set<ShowIntegersAs>("Debugger.ShowIntegersAs", value); }
		}
		
		public bool ShowArgumentNames {
			get { return PS.Get<bool>("Debugger.ShowArgumentNames", false); }
			set { PS.Set<bool>("Debugger.ShowArgumentNames", value); }
		}
		
		public bool ShowArgumentValues {
			get { return PS.Get<bool>("Debugger.ShowArgumentValues", false); }
			set { PS.Set<bool>("Debugger.ShowArgumentValues", value); }
		}
		
		public bool ShowExternalMethods {
			get { return PS.Get<bool>("Debugger.ShowExternalMethods", false); }
			set { PS.Set<bool>("Debugger.ShowExternalMethods", value); }
		}
		
		public bool ShowLineNumbers {
			get { return PS.Get<bool>("Debugger.ShowLineNumbers", false); }
			set { PS.Set<bool>("Debugger.ShowLineNumbers", value); }
		}
		
		public bool ShowModuleNames {
			get { return PS.Get<bool>("Debugger.ShowModuleNames", false); }
			set { PS.Set<bool>("Debugger.ShowModuleNames", value); }
		}
		
		public FormWindowState DebuggerEventWindowState {
			get { return PS.Get<FormWindowState>("Debugger.DebuggerEventWindowState", FormWindowState.Normal); }
			set { PS.Set<FormWindowState>("Debugger.DebuggerEventWindowState", value); }
		}
		
		public FormWindowState DebuggeeExceptionWindowState {
			get { return PS.Get<FormWindowState>("Debugger.DebuggeeExceptionWindowState", FormWindowState.Normal); }
			set { PS.Set<FormWindowState>("Debugger.DebuggeeExceptionWindowState", value); }
		}
	}
}
