#nullable enable
using System.Collections.Generic;
using System.Reflection;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Whose properties the Properties pad shows when the focus moves between pads and documents.</summary>
public class PropertyPadOwnerTests
{
	sealed class PadWithProperties : IHasPropertyContainer
	{
		public PropertyContainer PropertyContainer { get; } = new(false);
	}

	/// <summary>A designer, as far as the pad asks: a view with an outline and properties.</summary>
	public interface IDesigner : IViewContent, IOutlineContentHost, IHasPropertyContainer;

	static (IWorkbenchWindow Window, T View) Document<T>() where T : class, IViewContent
	{
		var views = new List<IViewContent>();
		var window = FileChangeWatcherTests.Answering<IWorkbenchWindow>.Create((name, _) => name == "get_ViewContents" ? views : null);
		var view = FileChangeWatcherTests.Answering<T>.Create((name, arguments) => name switch {
			"get_WorkbenchWindow" => window,
			"Equals" => ReferenceEquals(arguments[0], views[0]),
			_ => null,
		});
		views.Add(view);
		return (window, view);
	}

	IHasPropertyContainer? ownerPad;

	IHasPropertyContainer? Activate(object? dockContent, IViewContent? activeView)
	{
		var choose = Assembly.Load("OpenDevelop").GetType("ICSharpCode.SharpDevelop.Gui.PropertyPadViewModel", throwOnError: true)!
			.GetMethod("Choose", BindingFlags.Static | BindingFlags.NonPublic)!;
		// As the workbench does, the active content stays the last document while a pad has the focus.
		object?[] arguments = [dockContent, activeView, activeView, ownerPad];
		var shown = (IHasPropertyContainer?)choose.Invoke(null, arguments);
		ownerPad = (IHasPropertyContainer?)arguments[3];
		return shown;
	}

	readonly PadWithProperties projects = new();
	readonly object output = new();

	[Fact]
	public void APadWithoutPropertiesKeepsTheSelectedFile()
	{
		Assert.Null(Activate(output, null));
		Assert.Same(projects, Activate(projects, null));
		Assert.Same(projects, Activate(output, null));

		// With a designer open, too.
		var (window, designer) = Document<IDesigner>();
		Assert.Same(designer, Activate(window, designer));
		Assert.Same(projects, Activate(projects, designer));
		Assert.Same(projects, Activate(output, designer));
		Assert.Same(designer, Activate(window, designer));
		Assert.Same(designer, Activate(output, designer));
	}

	[Fact]
	public void AClosedDocumentIsNotKept()
	{
		var (window, designer) = Document<IDesigner>();
		Activate(window, designer);
		Assert.Same(designer, Activate(output, designer));
		Assert.Null(Activate(output, null));

		Activate(window, designer);
		Activate(output, designer);
		var (_, other) = Document<IDesigner>();
		Assert.Same(other, Activate(output, other));
		Assert.Null(Activate(output, Document<IViewContent>().View));
	}

	[Fact]
	public void ADocumentWithoutPropertiesShowsNone()
	{
		Activate(projects, null);
		var (window, text) = Document<IViewContent>();
		Assert.Null(Activate(window, text));
	}
}
