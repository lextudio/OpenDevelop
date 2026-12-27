using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Surface;
using ICSharpCode.SharpDevelop.Gui;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class SharedToolboxTests : IClassFixture<SharedToolboxThreadFixture>
{
	readonly SharedToolboxThreadFixture toolboxThread;

	public SharedToolboxTests(SharedToolboxThreadFixture toolboxThread)
	{
		this.toolboxThread = toolboxThread;
	}

	[Fact]
	public void CategoryPriority_ReordersCategoriesButPreservesItemRegistrationOrder()
	{
		toolboxThread.Invoke(() => {
		var toolbox = SharedToolbox.Instance;
		const string scope = "base-test-category-priority";
		toolbox.AddItems(new[] {
			new SharedToolboxItem("Inputs", "First input", scope),
			new SharedToolboxItem("Containers", "First container", scope),
			new SharedToolboxItem("Inputs", "Second input", scope)
		});

		toolbox.SetActiveScopes(owner: new object(), selectFirst: false,
			categoryPriorities: new Dictionary<string, int> { ["Containers"] = 0 }, scopes: new[] { scope });
		var visible = toolbox.VisibleItems.Where(item => item.Scope == scope).ToArray();

		Assert.Equal(new[] { "First container", "First input", "Second input" }, visible.Select(item => item.DisplayName));
		});
	}

	/// <summary>The control that a double click has added must not stay chosen, or the next click on the design adds another one.</summary>
	[Fact]
	public void ThePointer_IsShownAndChosenInAFilteredList()
	{
		toolboxThread.Invoke(() => {
		var toolbox = SharedToolbox.Instance;
		const string scope = "base-test-filtered-pointer";
		var button = new SharedToolboxItem("Common", "Button", scope, payload: "Button");
		var panel = new SharedToolboxItem("Containers", "Panel", scope, payload: "Panel");
		toolbox.AddItems(new[] {
			new SharedToolboxItem("Common", "Pointer", scope), button, new SharedToolboxItem("Common", "RadioButton", scope, payload: "RadioButton"),
			new SharedToolboxItem("Containers", "Pointer", scope), new SharedToolboxItem("Containers", "FlowLayoutPanel", scope, payload: "Flow"), panel
		});
		toolbox.SetActiveScopes(owner: new object(), selectFirst: true, scopes: new[] { scope });
		string[] Shown() => toolbox.VisibleItems.Select(item => item.CategoryName + " " + item.DisplayName).ToArray();
		try {
			foreach (var (text, item, rows) in new[] {
				("panel", panel, new[] { "Containers Pointer", "Containers Panel", "Containers FlowLayoutPanel" }),
				("butt", button, new[] { "Common Pointer", "Common Button", "Common RadioButton" })
			}) {
				toolbox.Filter(text);
				Assert.Equal(rows, Shown());
				toolbox.Select(item);
				Assert.Same(item, toolbox.SelectedItem);
				toolbox.ResetSelection();
				Assert.Equal((rows[0], false), (toolbox.SelectedItem.CategoryName + " " + toolbox.SelectedItem.DisplayName, toolbox.SelectedItem.IsDraggable));
			}
			toolbox.Filter("nothing");
			Assert.Empty(Shown());
		} finally {
			toolbox.Filter("");
		}
		Assert.Equal(6, Shown().Length);
		});
	}

	[Fact]
	public void ANameTypedInFull_ComesFirst()
	{
		toolboxThread.Invoke(() => {
		var toolbox = SharedToolbox.Instance;
		const string scope = "base-test-typed-name";
		toolbox.AddItems(new[] {
			new SharedToolboxItem("Common", "FlowLayoutPanel", scope),
			new SharedToolboxItem("Containers", "FlowLayoutPanel", scope),
			new SharedToolboxItem("Containers", "Panel", scope)
		});
		toolbox.SetActiveScopes(owner: new object(), selectFirst: false, scopes: new[] { scope });
		string[] Shown() => toolbox.VisibleItems.Select(item => item.CategoryName + " " + item.DisplayName).ToArray();
		try {
			toolbox.Filter("panel");
			Assert.Equal(new[] { "Containers Panel", "Containers FlowLayoutPanel", "Common FlowLayoutPanel" }, Shown());
		} finally {
			toolbox.Filter("");
		}
		Assert.Equal(new[] { "Common FlowLayoutPanel", "Containers FlowLayoutPanel", "Containers Panel" }, Shown());
		});
	}

	static DesignerToolboxFilterInfo Rule(string text, string type) => new() { FilterString = text, FilterType = type };

	static string[] VisibleNames(SharedToolbox toolbox, string scope, params DesignerToolboxFilterInfo[] consumerFilters)
	{
		toolbox.SetActiveScopes(owner: new object(), selectFirst: false, categoryPriorities: null,
			consumerFilters: consumerFilters, scopes: new[] { scope });
		return toolbox.VisibleItems.Where(item => item.Scope == scope).Select(item => item.DisplayName).ToArray();
	}

	[Fact]
	public void ConsumerFilters_RequireShowsItemOnlyWhenConsumerDeclaresTheFilter()
	{
		toolboxThread.Invoke(() => {
		var toolbox = SharedToolbox.Instance;
		const string scope = "base-test-filter-require";
		toolbox.AddItems(new[] {
			new SharedToolboxItem("Controls", "Plain", scope),
			new SharedToolboxItem("Controls", "Needs form", scope, filters: new[] { Rule("designer.form", "Require") })
		});

		Assert.Equal(new[] { "Plain", "Needs form" }, VisibleNames(toolbox, scope, Rule("designer.form", "Require")));
		Assert.Equal(new[] { "Plain" }, VisibleNames(toolbox, scope, Rule("designer.other", "Require")));
		});
	}

	[Fact]
	public void ConsumerFilters_PreventHidesItemWhenConsumerDeclaresTheFilter_CaseInsensitively()
	{
		toolboxThread.Invoke(() => {
		var toolbox = SharedToolbox.Instance;
		const string scope = "base-test-filter-prevent";
		toolbox.AddItems(new[] {
			new SharedToolboxItem("Controls", "Plain", scope),
			new SharedToolboxItem("Controls", "Not in web", scope, filters: new[] { Rule("Designer.Web", "Prevent") })
		});

		Assert.Equal(new[] { "Plain" }, VisibleNames(toolbox, scope, Rule("designer.web", "Require")));
		Assert.Equal(new[] { "Plain", "Not in web" }, VisibleNames(toolbox, scope, Rule("designer.form", "Require")));
		});
	}

	[Fact]
	public void ConsumerFilters_NoneDeclared_OrCustomRule_NeverHidesAnItem()
	{
		toolboxThread.Invoke(() => {
		var toolbox = SharedToolbox.Instance;
		const string scope = "base-test-filter-neutral";
		toolbox.AddItems(new[] {
			new SharedToolboxItem("Controls", "Needs form", scope, filters: new[] { Rule("designer.form", "Require") }),
			new SharedToolboxItem("Controls", "Custom", scope, filters: new[] { Rule("designer.custom", "Custom") })
		});

		// A designer that has not opted in must keep today's behaviour.
		Assert.Equal(new[] { "Needs form", "Custom" }, VisibleNames(toolbox, scope));
		// Custom needs a designer evaluator, so it must not hide a row on its own.
		Assert.Equal(new[] { "Needs form", "Custom" }, VisibleNames(toolbox, scope, Rule("designer.form", "Require")));
		});
	}

	[Fact]
	public void ConsumerFilters_CustomRule_UsesTheActiveDesignersEvaluatorWithoutLoadingThePayload()
	{
		toolboxThread.Invoke(() => {
		var toolbox = SharedToolbox.Instance;
		const string scope = "base-test-filter-custom-evaluator";
		var permittedPayload = new object();
		var rejectedPayload = new object();
		toolbox.AddItems(new[] {
			new SharedToolboxItem("Controls", "Existing require", scope,
				filters: new[] { Rule("designer.form", "Require") }),
			new SharedToolboxItem("Controls", "Permitted custom", scope, payload: permittedPayload,
				filters: new[] { Rule("designer.document", "Custom") }),
			new SharedToolboxItem("Controls", "Rejected custom", scope, payload: rejectedPayload,
				filters: new[] { Rule("designer.document", "Custom") })
		});

		object? seenPayload = null;
		toolbox.SetActiveScopes(owner: new object(), selectFirst: false, categoryPriorities: null,
			consumerFilters: Array.Empty<DesignerToolboxFilterInfo>(),
			customFilterEvaluator: (item, rule) => {
				Assert.Equal("designer.document", rule.FilterString);
				seenPayload = item.Payload;
				return ReferenceEquals(item.Payload, permittedPayload);
			}, scopes: new[] { scope });

		Assert.Equal(new[] { "Existing require", "Permitted custom" }, toolbox.VisibleItems.Where(item => item.Scope == scope).Select(item => item.DisplayName));
		Assert.Same(rejectedPayload, seenPayload);
		});
	}

	[Fact]
	public void ConsumerFilters_CustomEvaluatorFailure_PreservesTheExistingVisibleRow()
	{
		toolboxThread.Invoke(() => {
		var toolbox = SharedToolbox.Instance;
		const string scope = "base-test-filter-custom-evaluator-failure";
		toolbox.AddItems(new[] {
			new SharedToolboxItem("Controls", "Custom", scope, filters: new[] { Rule("designer.document", "Custom") })
		});

		toolbox.SetActiveScopes(owner: new object(), selectFirst: false, categoryPriorities: null,
			consumerFilters: Array.Empty<DesignerToolboxFilterInfo>(),
			customFilterEvaluator: (_, _) => throw new InvalidOperationException("test evaluator failure"), scopes: new[] { scope });

		Assert.Equal(new[] { "Custom" }, toolbox.VisibleItems.Where(item => item.Scope == scope).Select(item => item.DisplayName));
		});
	}

	[Fact]
	public void DesignerToolboxScope_CustomEvaluatorFiltersItsMetadataAndReactivationKeepsTheSameCallback()
	{
		toolboxThread.Invoke(() => {
		const string scopeName = "base-test-designer-toolbox-custom-evaluator";
		var scope = new DesignerToolboxScope(new object(), mapper: null);
		scope.Register(scopeName, new[] {
			new DesignerToolboxItemInfo { Name = "Allowed", DisplayName = "Allowed", TypeName = "test.Allowed", Filters = { Rule("designer.document", "Custom") } },
			new DesignerToolboxItemInfo { Name = "Rejected", DisplayName = "Rejected", TypeName = "test.Rejected", Filters = { Rule("designer.document", "Custom") } }
		});
		scope.SetScopes(scopeName);
		var evaluations = 0;
		scope.SetCustomFilterEvaluator((item, filter) => {
			evaluations++;
			Assert.Equal("designer.document", filter.FilterString);
			return item.Name == "Allowed";
		});

		scope.Activate();
		Assert.Equal(1, scope.VisibleItemCount);
		Assert.True(scope.Select("test.Allowed"));
		evaluations = 0;
		scope.Activate();

		Assert.Equal(0, evaluations);
		Assert.Equal("Allowed", scope.SelectedItem!.Name);
		});
	}

	[Fact]
	public void DesignerVocabulary_WpfOnlyControlIsOfferedToWpfAndHiddenFromWinForms()
	{
		toolboxThread.Invoke(() => {
		var toolbox = SharedToolbox.Instance;
		const string scope = "base-test-filter-vocabulary";
		// The attributes of the WPF toolbox discovery fixture (GreetingBadge).
		toolbox.AddItems(new[] {
			new SharedToolboxItem("Controls", "Plain", scope),
			new SharedToolboxItem("Controls", "WpfOnly", scope, filters: new[] {
				Rule(DesignerToolboxFilters.WpfDesigner, "Allow"),
				Rule(DesignerToolboxFilters.WinFormsDesigner, "Prevent"),
				Rule(DesignerToolboxFilters.WpfSurface, "Require")
			})
		});

		Assert.Equal(new[] { "Plain", "WpfOnly" }, VisibleNames(toolbox, scope, DesignerToolboxFilters.Wpf.ToArray()));
		Assert.Equal(new[] { "Plain" }, VisibleNames(toolbox, scope, DesignerToolboxFilters.WinForms.ToArray()));
		});
	}
}

/// <summary>
/// Keeps the process-wide <see cref="SharedToolbox"/> on one dispatcher for this test class.
/// xUnit's UI facts supply a dispatcher per test, but the singleton cannot move between them.
/// </summary>
public sealed class SharedToolboxThreadFixture : IDisposable
{
	readonly Thread thread;
	readonly ManualResetEventSlim ready = new();
	Dispatcher? dispatcher;
	Exception? startupFailure;

	public SharedToolboxThreadFixture()
	{
		thread = new Thread(() => {
			try {
				dispatcher = Dispatcher.CurrentDispatcher;
				ready.Set();
				Dispatcher.Run();
			} catch (Exception ex) {
				startupFailure = ex;
				ready.Set();
			}
		}) { IsBackground = true };
		if (OperatingSystem.IsWindows())
			thread.SetApartmentState(ApartmentState.STA);
		thread.Start();
		ready.Wait();
		if (startupFailure != null)
			System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(startupFailure).Throw();
	}

	public void Invoke(Action action)
	{
		dispatcher!.Invoke(action);
	}

	public void Dispose()
	{
		if (dispatcher is { HasShutdownStarted: false, HasShutdownFinished: false })
			dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
		thread.Join();
		ready.Dispose();
	}
}
