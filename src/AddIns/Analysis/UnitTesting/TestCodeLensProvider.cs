// Copyright (c) 2025 AlphaSierraPapa for the SharpDevelop Team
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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.UnitTesting.Mtp;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Editor;

namespace ICSharpCode.UnitTesting
{
	/// <summary>
	/// "Passed (12ms)" lens (doc/technotes/openlens.md §20 Phase 4) on the methods the language service reports. Clicking
	/// it opens a small menu ("Run Test" / "Debug Test", and what <see cref="TestLensMenuContributors"/> add).
	///
	/// Matches a method to a test by its project and by <see cref="CodeElement.UniqueIdentifier"/> ("Type.Method(Int32)"
	/// without the namespace, set by <c>LanguageOpenLensAnchorProvider</c>) against <see cref="MtpTestMethod.FullyQualifiedName"/>;
	/// the test's reported source file decides between types of the same name. The test is
	/// found by walking <see cref="ITestService.OpenSolution"/>'s tree, since there is no
	/// queryable-by-name lookup service (only the tree itself holds live result state). This is a
	/// per-request O(n) walk over the whole test tree, not indexed - acceptable for the tree sizes
	/// this AddIn already handles interactively (nav bar, test explorer), but a solution with a very
	/// large number of discovered tests could make this lens noticeably slower to resolve than the
	/// reference/implementation/coverage lenses, which don't need a full-tree walk per method. The
	/// menu actions re-walk the tree by symbol key at click time rather than capturing a tree node,
	/// since the tree is replaced wholesale on discovery/solution changes.
	/// </summary>
	[Contribution]
	public sealed class TestCodeLensProvider : ExtensionPart, ICodeLensProvider
	{
		public CodeLensProviderConfiguration CodeLensProviderConfiguration => new("Unit tests") { Priority = -1 }; // first in the row, before the references

		public async Task<CodeLens> TryCreateCodeLensAsync(CodeElement codeElement, CodeElementContext codeElementContext, CancellationToken cancellationToken)
		{
			if (codeElement.Kind != CodeElementKind.KnownValues.Method)
				return null;
			var testService = SD.GetService<ITestService>();
			if (testService == null)
				return null;
			var key = new TestKey(codeElement.UniqueIdentifier, codeElementContext.Document.FilePath, codeElement.ProjectGuid);
			// The test tree belongs to the UI thread.
			bool isTest = await SD.MainThread.InvokeAsync(() => ResolveTest(testService, key) != null).ConfigureAwait(false);
			return isTest ? new TestCodeLens(testService, key) : null;
		}

		sealed class TestCodeLens(ITestService testService, TestKey key) : MenuCodeLens
		{
			// The lens row shows the icon only (the text becomes its tooltip), using the same "UnitTesting.Status.*" icons
			// as the Unit Tests pad.
			public override async Task<CodeLensLabel> GetLabelAsync(CodeElementContext codeElementContext, CancellationToken cancellationToken)
			{
				var (text, icon) = await SD.MainThread.InvokeAsync(() => ResolveTest(testService, key) is { } method
					? (FormatStatus(method), IconKeyFor(method.Result)) : (string.Empty, null)).ConfigureAwait(false);
				return new CodeLensLabel { Text = text, Image = icon };
			}

			public override Task<IReadOnlyList<DynamicMenuCommand>> GetMenuItemsAsync(CodeElementContext codeElementContext, CancellationToken cancellationToken)
			{
				var items = new List<DynamicMenuCommand> {
					new("Run Test", (_, _) => RunTestAsync(debug: false)) { Icon = "Icons.16x16.RunTest" },
					new("Debug Test", (_, _) => RunTestAsync(debug: true)) { Icon = "Icons.16x16.DebugSelection" },
				};
				foreach (var contributor in TestLensMenuContributors.GetContributors()) {
					if (contributor.GetMenuItem(() => ResolveTest(testService, key)) is { } extra)
						items.Add(extra);
				}
				return Task.FromResult<IReadOnlyList<DynamicMenuCommand>>(items);
			}

			Task RunTestAsync(bool debug) => SD.MainThread.InvokeAsync(() => RunTests(testService, key, debug));
		}

		/// <summary>
		/// A method as the language service reports it: "Type.Method", with its parameter types in parentheses from C# and
		/// Visual Basic, its file, and its project if known.
		/// </summary>
		internal readonly record struct TestKey(string Name, string FilePath, Guid? ProjectGuid);

		static MtpTestMethod ResolveTest(ITestService testService, TestKey key)
		{
			if (testService.OpenSolution == null)
				return null;
			return FindTest(TestMethods(testService.OpenSolution.NestedTests)
				.Where(m => key.ProjectGuid == null || m.Project?.IdGuid == key.ProjectGuid), key);
		}

		/// <summary>
		/// The test of the method <paramref name="key"/> names: one the test host places in the method's file, or else the first
		/// of that type and method name (some hosts report no file, or the path of another machine).
		/// </summary>
		internal static MtpTestMethod FindTest(IEnumerable<MtpTestMethod> methods, TestKey key)
		{
			// The test host reports no parameters, so the overloads of a test share its lens.
			int parameters = key.Name.IndexOf('(');
			string name = parameters < 0 ? key.Name : key.Name.Substring(0, parameters);
			MtpTestMethod first = null;
			foreach (var method in methods) {
				if (!IsNamed(method.FullyQualifiedName, name))
					continue;
				if (method.Node.LocationFile is { Length: > 0 } file && FileUtility.IsEqualFileName(file, key.FilePath))
					return method;
				first ??= method;
			}
			return first;
		}

		// The full name is the key's "Type.Method" behind a namespace or a containing type ("Namespace.Outer+Type.Method").
		static bool IsNamed(string fullName, string name)
			=> fullName.EndsWith(name, StringComparison.Ordinal)
				&& (fullName.Length == name.Length || fullName[fullName.Length - name.Length - 1] is '.' or '+');

		static void RunTests(ITestService testService, TestKey key, bool debug)
		{
			var method = ResolveTest(testService, key);
			if (method == null) {
				AddInLog.Log.Warn("Test lens: test '" + key.Name + "' not found in the test tree.");
				return;
			}
			testService.RunTestsAsync(new ITest[] { method }, new TestExecutionOptions { UseDebugger = debug }).FireAndForget();
		}

		static string FormatStatus(MtpTestMethod method)
		{
			string duration = method.Duration is { } d ? $" ({(int)d.TotalMilliseconds}ms)" : "";
			return method.Result switch {
				TestResultType.Success => "Passed" + duration,
				TestResultType.Failure => "Failed" + duration,
				TestResultType.Ignored => "Ignored",
				_ => "Not run",
			};
		}

		static string IconKeyFor(TestResultType result) => result switch {
			TestResultType.Success => "UnitTesting.Status.Passed",
			TestResultType.Failure => "UnitTesting.Status.Failed",
			TestResultType.Ignored => "UnitTesting.Status.Skipped",
			_ => "UnitTesting.Status.NotRun",
		};

		static IEnumerable<MtpTestMethod> TestMethods(IEnumerable<ITest> tests)
		{
			foreach (var test in tests) {
				if (test is MtpTestMethod method)
					yield return method;
				if (test.NestedTests != null) {
					foreach (var nested in TestMethods(test.NestedTests))
						yield return nested;
				}
			}
		}
	}
}
