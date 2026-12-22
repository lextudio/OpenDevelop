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
			if (!CanBeTest(codeElement.Kind))
				return null;
			var testService = await Extensibility.Services().GetServiceAsync<ITestService>(cancellationToken).ConfigureAwait(false);
			if (testService == null)
				return null;
			var key = new TestKey(codeElement.UniqueIdentifier, codeElementContext.Document.FilePath, codeElement.ProjectGuid);
			// The test tree belongs to the UI thread.
			bool isTest = await SD.MainThread.InvokeAsync(() => ResolveTest(testService, key) != null).ConfigureAwait(false);
			return isTest ? new TestCodeLens(testService, key) : null;
		}

		sealed class TestCodeLens(ITestService testService, TestKey key) : MenuCodeLens
		{
			// The lens row shows the icon only (what it means is its tooltip), using the same "UnitTesting.Status.*" icons
			// as the Unit Tests pad. A theory shows the summary of its cases: failed if any failed, passed only if all passed.
			public override async Task<CodeLensLabel> GetLabelAsync(CodeElementContext codeElementContext, CancellationToken cancellationToken)
			{
				var (text, icon) = await SD.MainThread.InvokeAsync(() => ResolveCases(testService, key) is { Count: > 0 } cases
					? (FormatSummary(cases), IconKeyFor(Summary(cases))) : (string.Empty, null)).ConfigureAwait(false);
				return new CodeLensLabel { Tooltip = text, Image = icon };
			}

			public override async Task<IReadOnlyList<DynamicMenuItem>> GetMenuItemsAsync(CodeElementContext codeElementContext, CancellationToken cancellationToken)
			{
				var cases = await SD.MainThread.InvokeAsync(() => ResolveCases(testService, key)).ConfigureAwait(false);
				bool theory = cases.Count > 1;
				var items = new List<DynamicMenuItem> {
					new DynamicMenuCommand(theory ? "Run All Cases" : "Run Test", (_, _) => RunAsync(null, debug: false)) { Icon = "Icons.16x16.RunTest" },
					new DynamicMenuCommand(theory ? "Debug All Cases" : "Debug Test", (_, _) => RunAsync(null, debug: true)) { Icon = "Icons.16x16.DebugSelection" },
				};
				foreach (var contributor in TestLensMenuContributors.GetContributors()) {
					if (contributor.GetMenuItem(() => ResolveTest(testService, key)) is { } extra)
						items.Add(extra);
				}
				if (theory) {
					// One row per case, failed ones first: its status, its arguments and its duration; the row runs the case,
					// the button at its end debugs it.
					items.Add(DynamicMenuItem.Separator);
					foreach (var testCase in cases.OrderBy(c => c.Result == TestResultType.Failure ? 0 : 1)) {
						string uid = testCase.Uid;
						items.Add(new DynamicMenuCommand(CaseTitle(testCase), (_, _) => RunAsync(uid, debug: false)) {
							Icon = IconKeyFor(testCase.Result),
							DetailText = testCase.Duration is { } d ? $"{(int)d.TotalMilliseconds} ms" : null,
							TooltipText = FormatStatus(testCase),
							Alternate = new DynamicMenuCommand("Debug This Case", (_, _) => RunAsync(uid, debug: true)) { Icon = "Icons.16x16.DebugSelection" },
						});
					}
				}
				return items;
			}

			// uid: one case of a theory; null for all of them.
			Task RunAsync(string uid, bool debug) => SD.MainThread.InvokeAsync(() => RunTests(testService, key, uid, debug));
		}

		/// <summary>
		/// Whether a code element of <paramref name="kind"/> can be a test method. Besides methods, fields: the F# language
		/// server reports a module's let-bound functions, where F# tests usually live, as fields (its compiler's navigation
		/// items do). Only an element whose name matches a discovered test gets the lens, so a real field never does.
		/// </summary>
		internal static bool CanBeTest(CodeElementKind kind)
			=> kind == CodeElementKind.KnownValues.Method || kind == CodeElementKind.KnownValues.Field;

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

		static void RunTests(ITestService testService, TestKey key, string uid, bool debug)
		{
			var cases = ResolveCases(testService, key);
			if (uid != null)
				cases = cases.Where(c => c.Uid == uid).ToList();
			if (cases.Count == 0) {
				AddInLog.Log.Warn("Test lens: test '" + key.Name + "' not found in the test tree.");
				return;
			}
			testService.RunTestsAsync(cases.Cast<ITest>().ToArray(), new TestExecutionOptions { UseDebugger = debug }).FireAndForget();
		}

		/// <summary>
		/// Every test of the method <paramref name="key"/> names: one, or each case of a theory once the test host has run it
		/// (they share the method's file and name). Before its first run a theory is one test of the method.
		/// </summary>
		static IReadOnlyList<MtpTestMethod> ResolveCases(ITestService testService, TestKey key)
		{
			if (testService.OpenSolution == null)
				return Array.Empty<MtpTestMethod>();
			return FindCases(TestMethods(testService.OpenSolution.NestedTests)
				.Where(m => key.ProjectGuid == null || m.Project?.IdGuid == key.ProjectGuid), key);
		}

		/// <summary>
		/// The tests of the method <paramref name="key"/> names: those the test host places in the method's file, or else all
		/// of that type and method name in the first target framework that has any (a test per framework would repeat each
		/// case).
		/// </summary>
		internal static IReadOnlyList<MtpTestMethod> FindCases(IEnumerable<MtpTestMethod> methods, TestKey key)
		{
			int parameters = key.Name.IndexOf('(');
			string name = parameters < 0 ? key.Name : key.Name.Substring(0, parameters);
			var named = methods.Where(m => IsNamed(m.FullyQualifiedName, name)).ToList();
			var inFile = named.Where(m => m.Node.LocationFile is { Length: > 0 } file && FileUtility.IsEqualFileName(file, key.FilePath)).ToList();
			var chosen = inFile.Count > 0 ? inFile : named;
			string framework = chosen.FirstOrDefault()?.TargetFramework;
			return chosen.Where(m => string.Equals(m.TargetFramework, framework, StringComparison.OrdinalIgnoreCase)).ToList();
		}

		/// <summary>The cases' combined result: failed if one failed, passed if all passed (skipped ones aside), else not run.</summary>
		internal static TestResultType Summary(IReadOnlyList<MtpTestMethod> cases)
		{
			if (cases.Any(c => c.Result == TestResultType.Failure))
				return TestResultType.Failure;
			if (cases.All(c => c.Result == TestResultType.Ignored))
				return TestResultType.Ignored;
			if (cases.All(c => c.Result is TestResultType.Success or TestResultType.Ignored))
				return TestResultType.Success;
			return TestResultType.None;
		}

		static string FormatSummary(IReadOnlyList<MtpTestMethod> cases)
		{
			if (cases.Count == 1)
				return FormatStatus(cases[0]);
			int passed = cases.Count(c => c.Result == TestResultType.Success);
			int failed = cases.Count(c => c.Result == TestResultType.Failure);
			if (passed + failed == 0)
				return cases.Count + " cases, not run";
			return passed + " of " + cases.Count + " cases passed" + (failed > 0 ? ", " + failed + " failed" : "");
		}

		/// <summary>A case by its arguments: "(a: 1, b: 2)" from "Namespace.Type.Method(a: 1, b: 2)".</summary>
		internal static string CaseTitle(MtpTestMethod testCase)
		{
			string name = testCase.DisplayName ?? string.Empty;
			int open = name.IndexOf('(');
			return open >= 0 ? name.Substring(open) : name;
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
