using System.Reflection;
using System.Runtime.CompilerServices;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A document that closes while a pad is active: the docking layer tells no change, and the commands still went to the closed window.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class ClosedWindowTests : IDisposable
{
	const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	public ClosedWindowTests() => SD.InitializeForUnitTests();

	public void Dispose() => SD.TearDownForUnitTests();

	/// <summary>The layout while a pad is active: no window of its own is the active one.</summary>
	public class PadIsActive : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? method, object?[]? arguments) => null;
	}

	static IWorkbenchWindow Window(IViewContent? view) => FileChangeWatcherTests.Answering<IWorkbenchWindow>.Create((name, _) => name == "get_ActiveViewContent" ? view : null);

	[UIFact]
	public void TheClosedWindowIsForgotten_AndTheOneInFrontTakesItsPlace()
	{
		var assembly = Assembly.Load("OpenDevelop");
		var type = assembly.GetType("ICSharpCode.SharpDevelop.Workbench.WpfWorkbench", throwOnError: true)!;
		var layoutType = assembly.GetType("ICSharpCode.SharpDevelop.Workbench.IWorkbenchLayout", throwOnError: true)!;
		object workbench = RuntimeHelpers.GetUninitializedObject(type);
		type.GetField("workbenchLayout", Any)!.SetValue(workbench, DispatchProxy.Create(layoutType, typeof(PadIsActive)));
		object? Call(string method, IWorkbenchWindow? window) => type.GetMethod(method, Any)!.Invoke(workbench, [window]);
		object? Active(string property) => type.GetProperty(property, Any)!.GetValue(workbench);
		var otherView = FileChangeWatcherTests.Answering<IViewContent>.Create((_, _) => null);
		IWorkbenchWindow closed = Window(FileChangeWatcherTests.Answering<IViewContent>.Create((_, _) => null)), other = Window(otherView);
		Call("FollowWindow", closed);
		Assert.Same(closed, Active("ActiveWorkbenchWindow"));

		Assert.Equal(false, Call("ForgetClosedWindow", other));
		Assert.Same(closed, Active("ActiveWorkbenchWindow"));
		Assert.Equal(true, Call("ForgetClosedWindow", closed));
		Assert.Null(Active("ActiveWorkbenchWindow"));
		Assert.Null(Active("ActiveViewContent"));

		Call("FollowWindow", other);
		Assert.Same(other, Active("ActiveWorkbenchWindow"));
		Assert.Same(otherView, Active("ActiveViewContent"));
		Call("FollowWindow", null); // too late: there is one
		Assert.Same(other, Active("ActiveWorkbenchWindow"));
	}
}
