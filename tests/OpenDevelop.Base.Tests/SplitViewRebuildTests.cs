using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The document window rebuilds its split body from the views' own controls. What a view does meanwhile
/// - add another view, or fail to create its control - must not leave a half-built body behind: every
/// later change to the window, closing it included, then threw from SplitLengths.
/// </summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class SplitViewRebuildTests : IDisposable
{
	const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	public SplitViewRebuildTests()
	{
		ForgetIcons();
		AddInTestSupport.InitializeServices();
		SD.Services.AddService(typeof(IMessageLoop), DispatchProxy.Create<IMessageLoop, CurrentThreadLoop>());
	}

	public void Dispose()
	{
		ForgetIcons();
		SD.TearDownForUnitTests();
	}

	/// <summary>The split bar's cached icons belong to the UI thread that loaded them, and each UIFact has its own.</summary>
	static void ForgetIcons() =>
		((System.Collections.IDictionary)typeof(PresentationResourceService)
			.GetField("imageCache", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!).Clear();

	[UIFact]
	public void ViewAddedWhileTheSplitIsBuilt_IsShownByTheNextPass()
	{
		var window = new Window();
		var late = new FakeView("late", () => new TextBlock());
		var primary = new FakeView("primary", () => new TextBlock());
		bool added = false;
		var secondary = new FakeView("secondary", () => {
			if (!added) {
				added = true;
				window.Views.Add(late);
			}
			return new TextBlock();
		});

		window.Views.Add(primary);
		window.Views.Add(secondary);

		Assert.Equal(new IViewContent[] { primary, secondary, late }, window.Views);
		window.AssertShows(late.Control, primary.Control);
	}

	[UIFact]
	public void ViewAddedWhileTheSingleViewIsShown_MakesASplit()
	{
		var window = new Window();
		var late = new FakeView("late", () => new TextBlock());
		bool added = false;
		var primary = new FakeView("primary", () => {
			if (!added) {
				added = true;
				window.Views.Add(late);
			}
			return new TextBlock();
		});

		window.Views.Add(primary);

		window.AssertShows(late.Control, primary.Control);
	}

	[UIFact]
	public void ViewWhoseControlCannotBeCreated_ShowsTheErrorAndKeepsTheWindowUsable()
	{
		var window = new Window();
		var primary = new FakeView("primary", () => new TextBlock());
		var broken = new FakeView("broken", () => throw new InvalidOperationException("no native library"));
		window.Views.Add(primary);

		window.Views.Add(broken);

		Assert.Contains("no native library", Assert.IsType<TextBox>(window.Pane("splitTopHost")!.Content).Text);
		Assert.Same(primary.Control, window.Pane("splitBottomHost")!.Content);

		var third = new FakeView("third", () => new TextBlock());
		window.Views.Add(third);
		window.AssertShows(third.Control, primary.Control);

		window.Views.Clear();   // what closing the document does
		Assert.Null(window.Content);
	}

	/// <summary>The internal AvalonWorkbenchWindow, over a layout and workbench that only have to exist.</summary>
	sealed class Window
	{
		readonly object instance;

		public Window()
		{
			var assembly = Assembly.Load("OpenDevelop");
			object Blank(string name) =>
				RuntimeHelpers.GetUninitializedObject(assembly.GetType("ICSharpCode.SharpDevelop.Workbench." + name, throwOnError: true)!);
			object layout = Blank("AvalonDockLayout");
			layout.GetType().GetField("workbench", Any)!.SetValue(layout, Blank("WpfWorkbench"));
			instance = Activator.CreateInstance(
				assembly.GetType("ICSharpCode.SharpDevelop.Workbench.AvalonWorkbenchWindow", throwOnError: true)!, layout)!;
		}

		public IList<IViewContent> Views => ((IWorkbenchWindow)instance).ViewContents;
		public object? Content => instance.GetType().GetProperty("Content", Any)!.GetValue(instance);
		public ContentControl? Pane(string field) => (ContentControl?)instance.GetType().GetField(field, Any)!.GetValue(instance);

		public void AssertShows(object top, object bottom)
		{
			var body = Assert.IsType<Grid>(Content);
			Assert.Equal(3, body.RowDefinitions.Count);
			Assert.Equal(3, body.Children.Count);
			Assert.Same(top, Pane("splitTopHost")!.Content);
			Assert.Same(bottom, Pane("splitBottomHost")!.Content);
		}
	}

	sealed class FakeView(string name, Func<object> create) : AbstractViewContent
	{
		object? control;
		public override object Control => control ??= Create();
		public override string ToString() => name;

		object Create()
		{
			object created = create();
			return control ?? created;   // a nested rebuild may have asked first
		}
	}

	public class CurrentThreadLoop : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
		{
			Type type = targetMethod!.ReturnType;
			return type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);
		}
	}
}
