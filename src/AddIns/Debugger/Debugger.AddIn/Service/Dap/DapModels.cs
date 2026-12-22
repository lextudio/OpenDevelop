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
using System.Text.Json.Nodes;

namespace Debugger.AddIn.Service.Dap
{
	/// <summary>
	/// Parsed subset of the DAP "initialize" response's capabilities body, plus the raw JSON for
	/// callers that need a field this class doesn't model yet - future debug adapters (this
	/// engine isn't tied to SharpDbg specifically) may support capabilities we haven't seen.
	/// </summary>
	public sealed class DapCapabilities
	{
		public bool SupportsConditionalBreakpoints { get; set; }
		public bool SupportsHitConditionalBreakpoints { get; set; }
		public bool SupportsFunctionBreakpoints { get; set; }
		public bool SupportsLogPoints { get; set; }
		/// <summary>The adapter answers "setVariable": a local or parameter in the Locals window can be given a new value.</summary>
		public bool SupportsSetVariable { get; set; }

		public JsonObject Raw { get; set; }

		/// <summary>Looks up an arbitrary boolean capability by its DAP name (e.g. "supportsDataBreakpoints").</summary>
		public bool Supports(string capabilityName)
		{
			return Raw != null && Raw[capabilityName] != null && Raw[capabilityName].GetValue<bool>();
		}
	}

	/// <summary>
	/// Lightweight, DAP-shaped replacements for the old Debugger.Core (ICorDebug) object model.
	/// Unlike Debugger.Core's Process/Thread/StackFrame/Value, these are plain snapshots fetched
	/// on demand from the adapter (SharpDbg) - there is no live, reflection-style navigation.
	/// </summary>
	public sealed class DapThreadInfo
	{
		public int Id { get; set; }
		public string Name { get; set; }
	}

	/// <summary>A task of the program that has not finished, from SharpDbg's custom "tasks" request.</summary>
	public sealed class DapTaskInfo
	{
		/// <summary>The task's Task.Id; null while the program has not asked for it.</summary>
		public int? Id { get; set; }

		/// <summary>active (a thread runs it), awaiting (an async method waits at an await) or scheduled.</summary>
		public string Status { get; set; }

		/// <summary>The async method, or the method of the task's delegate.</summary>
		public string Name { get; set; }

		/// <summary>The thread that runs an active task.</summary>
		public int? ThreadId { get; set; }

		/// <summary>Where an active task runs or an async method waits; null and 0 when not known.</summary>
		public string FilePath { get; set; }
		public int Line { get; set; }

		/// <summary>
		/// An awaiting async method's logical stack, the innermost first: the method at its await, then the async methods that wait
		/// for it. These frames have no adapter frame (Id 0). Empty for other tasks: an active task's stack is its thread's.
		/// </summary>
		public IReadOnlyList<DapStackFrameInfo> Frames { get; set; } = Array.Empty<DapStackFrameInfo>();

		/// <summary>Another task's stack already shows this one's method, as one of the async methods that wait for it.</summary>
		public bool Awaited { get; set; }
	}

	public sealed class DapStackFrameInfo
	{
		public int Id { get; set; }
		public int ThreadId { get; set; }
		public string Name { get; set; }
		public string FilePath { get; set; }

		/// <summary>The adapter's handle for the frame's source text (DAP "sourceReference"), such as the source a PDB embeds; 0 if none.</summary>
		public int SourceReference { get; set; }
		public int Line { get; set; }
		public int Column { get; set; }
		public int EndLine { get; set; }
		public int EndColumn { get; set; }

		/// <summary>True when the frame is external (non-user) code — the adapter marks it with a
		/// "subtle" presentation hint — so "Show External Code" can hide it by default.</summary>
		public bool IsExternalCode { get; set; }

		/// <summary>False for a frame the adapter returned without source because it has not yet
		/// generated symbols for the module (see <c>resolveStackFrame</c>).</summary>
		public bool IsResolved { get; set; } = true;

		/// <summary>The address of the frame's machine instruction; from the Android agent and older adapters
		/// "0x&lt;methodToken&gt;+0x&lt;ilOffset&gt;" (both numbers decimal).</summary>
		public string InstructionPointerReference { get; set; }

		/// <summary>The frame's method; 0 if absent.</summary>
		public int MethodToken { get; set; }

		/// <summary>The offset in the method's IL; -1 if absent.</summary>
		public int ILOffset { get; set; } = -1;

		/// <summary>Set by <c>resolveStackFrame</c> when the frame's code can only be shown decompiled.</summary>
		public DapDecompiledSourceInfo DecompiledSource { get; set; }

		/// <summary>The PDB the module was built with, when the IDE found it; <see cref="FilePath"/> is then the original source's.</summary>
		public string OriginalPdb { get; set; }

		/// <summary>What to show decompiled when the source <see cref="OriginalPdb"/> names cannot be had.</summary>
		public DapDecompiledSourceInfo DecompiledFallback { get; set; }
	}

	public sealed class DapDecompiledSourceInfo
	{
		public string AssemblyPath { get; set; }
		/// <summary>Metadata type name; nested types are joined with '+'.</summary>
		public string TypeFullName { get; set; }
	}

	public sealed class DapScopeInfo
	{
		public string Name { get; set; }
		public int VariablesReference { get; set; }
		public bool Expensive { get; set; }
		/// <summary>The scope holds what the calls of the last step returned (presentation hint "returnValue").</summary>
		public bool IsReturnValue { get; set; }
		/// <summary>The scope holds the registers of the frame (presentation hint "registers").</summary>
		public bool IsRegisters { get; set; }
	}

	public sealed class DapVariableInfo
	{
		public string Name { get; set; }
		public string Value { get; set; }
		public string Type { get; set; }
		public int VariablesReference { get; set; }
		public string EvaluateName { get; set; }
	}

	public sealed class DapModuleInfo
	{
		public string Id { get; set; }
		public string Name { get; set; }
		public string Path { get; set; }
		public bool IsOptimized { get; set; }
		/// <summary>DAP symbolStatus (e.g. "Symbols loaded."/"Cannot find or open the PDB file.").</summary>
		public string SymbolStatus { get; set; }
	}

	/// <summary>A call the current statement makes, for Step Into Specific.</summary>
	public sealed record DapStepInTarget(int Id, string Label);

	public sealed class DapGotoTarget
	{
		public int Id { get; set; }
		public string Label { get; set; }
		public int Line { get; set; }
		public int Column { get; set; }
	}

	public sealed class DapBreakpointLocation
	{
		public int Line { get; set; }
		public int Column { get; set; }
		public int EndLine { get; set; }
		public int EndColumn { get; set; }
	}

	public sealed class DapEvaluateResult
	{
		public string Value { get; set; }

		/// <summary>The address of the value or, for a reference, of the object; null when it has none.</summary>
		public string MemoryReference { get; set; }
		public string Type { get; set; }
		public int VariablesReference { get; set; }

		/// <summary>
		/// The adapter could not evaluate the expression and answered with its error as the value (presentation hint
		/// "failedEvaluation"), as SharpDbg does instead of failing the request.
		/// </summary>
		public bool Failed { get; set; }
	}

	public sealed class DapExceptionInfo
	{
		public string ExceptionId { get; set; }
		public string Description { get; set; }
		public string StackTrace { get; set; }
		public bool IsUnhandled { get; set; }

		/// <summary>The exception's full type name and its Message (DAP's details.fullTypeName and details.message), when the adapter gives them.</summary>
		public string FullTypeName { get; set; }
		public string Message { get; set; }

		/// <summary>The inner exceptions, outermost first, as "type: message".</summary>
		public IReadOnlyList<string> InnerExceptions { get; set; } = Array.Empty<string>();
	}

	/// <summary>One entry of a <c>setBreakpoints</c> request.</summary>
	public sealed class DapSourceBreakpoint
	{
		public int Line { get; set; }
		/// <summary>1-based column of the statement to bind to; 0 leaves the choice on the line to the adapter.</summary>
		public int Column { get; set; }
		public string Condition { get; set; }
		public string HitCondition { get; set; }
		public string LogMessage { get; set; }
		/// <summary>Record the call stack and the variables (<see cref="DapSnapshot"/>) and continue.</summary>
		public bool Snapshot { get; set; }
		/// <summary>The threads and processes it is for (<c>supportsBreakpointRules</c>).</summary>
		public string Filter { get; set; }
		/// <summary>The breakpoint's name, which keeps its hit count when it is sent again and which others can wait for.</summary>
		public string Key { get; set; }
		/// <summary>The key of the breakpoint that has to be hit first.</summary>
		public string WaitFor { get; set; }
		/// <summary>How many snapshots it takes in the session; 0 for no limit.</summary>
		public int SnapshotLimit { get; set; }
		public IReadOnlyList<string> SnapshotExpressions { get; set; } = Array.Empty<string>();
	}

	/// <summary>SharpDbg's <c>snapshotTaken</c> event: the state of a thread when it came by a breakpoint, which did not stop it.</summary>
	public sealed class DapSnapshot
	{
		public DateTime Time { get; init; } = DateTime.Now;
		public int HitCount { get; init; }
		public int ThreadId { get; init; }
		public IReadOnlyList<DapSnapshotFrame> Frames { get; init; } = Array.Empty<DapSnapshotFrame>();
		public IReadOnlyList<DapSnapshotVariable> Variables { get; init; } = Array.Empty<DapSnapshotVariable>();
		/// <summary>The values of the breakpoint's expressions, each named by its expression.</summary>
		public IReadOnlyList<DapSnapshotVariable> Expressions { get; init; } = Array.Empty<DapSnapshotVariable>();

		public string TimeText => Time.ToString("HH:mm:ss.fff");
		public string Function => Frames.Count > 0 ? Frames[0].Name : "";
		public string FilePath => Frames.Count > 0 ? Frames[0].Path : null;
		public int Line => Frames.Count > 0 ? Frames[0].Line : 0;
		public string Location => FilePath == null ? "" : System.IO.Path.GetFileName(FilePath) + ":" + Line;
	}

	/// <summary>A machine instruction. The source is only given where another line of it begins, and the file where it is another.</summary>
	public sealed class DapInstruction
	{
		public string Address { get; init; }
		public string Text { get; init; }
		/// <summary>The method that begins here.</summary>
		public string Symbol { get; init; }
		public string FilePath { get; init; }
		public int Line { get; init; }
		public int EndLine { get; init; }
	}

	public sealed class DapSnapshotFrame
	{
		public string Name { get; init; }
		public string Path { get; init; }
		public int Line { get; init; }
	}

	public sealed class DapSnapshotVariable
	{
		public string Name { get; init; }
		public string Value { get; init; }
		public string Type { get; init; }
		/// <summary>The members, as far as they were recorded.</summary>
		public IReadOnlyList<DapSnapshotVariable> Variables { get; init; } = Array.Empty<DapSnapshotVariable>();
		/// <summary>There are members that were not recorded.</summary>
		public bool IsIncomplete { get; init; }
	}

	public sealed class DapBreakpointVerification
	{
		/// <summary>The adapter's id for the breakpoint, which its later <c>breakpoint</c> events refer to.</summary>
		public int? Id { get; set; }
		public int Line { get; set; }
		/// <summary>Where the adapter bound the breakpoint; 0 when it did not say.</summary>
		public int Column { get; set; }
		public int EndLine { get; set; }
		public int EndColumn { get; set; }
		public bool Verified { get; set; }
		public string Message { get; set; }
	}

	/// <summary>A module without a PDB needs symbols (the adapter's <c>symbolsNeeded</c> event).</summary>
	public sealed class DapSymbolsNeededEventArgs
	{
		public string ModuleName { get; set; }
		public string ModulePath { get; set; }
		public Guid Mvid { get; set; }
	}

	public sealed class DapStoppedEventArgs
	{
		public int ThreadId { get; set; }
		public string Reason { get; set; }
		public IReadOnlyList<int> HitBreakpointIds { get; set; }

		/// <summary>How long the program ran since the continue or step that ended in this stop; null when none did.</summary>
		public TimeSpan? Elapsed { get; set; }
	}
}
