using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.AddIn.OutOfProcess;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The boxes for text on the surface of the WPF designer, without a host: they stay closed while the text would be dropped.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class WpfTextOnSurfaceTests : IDisposable
{
	public WpfTextOnSurfaceTests() => AddInTestSupport.InitializeServices();
	public void Dispose() => SD.TearDownForUnitTests();

	[UIFact]
	public void WithAnErrorInTheSource_NoBoxOpens()
	{
		// All on one thread: the surface keeps some of its brushes for all instances.
		foreach (var method in new[] { "BeginInlineEdit", "BeginRichTextEdit", "BeginContextMenuTrayTextEdit", "BeginNewMenuItemEdit" })
			OpensOnlyWithoutAnError(method);
	}

	static void OpensOnlyWithoutAnError(string method)
	{
		var surface = new WpfSurfaceDesignerControl((WpfSurfaceHostClient)RuntimeHelpers.GetUninitializedObject(typeof(WpfSurfaceHostClient)), "OpenAvalon");
		var hasError = true;
		var asked = 0;
		surface.CanTypeText = () => { asked++; return !hasError; };
		var item = new DesignerElementNode { Id = "item", Type = "MenuItem", Properties = { new DesignerPropertyInfo { Name = "Header", Kind = "String", Value = "Open" } } };
		var area = new Rect(0, 0, 80, 20);
		object?[] arguments = method switch {
			"BeginInlineEdit" => ["text", "Text", area, "Hello"],
			"BeginRichTextEdit" => ["text", area, new List<DesignerRichTextRun>()],
			"BeginContextMenuTrayTextEdit" => [item, new Border()],
			_ => ["menu", "Menu", new Border()]
		};

		Assert.False(IsOpenAfterBegin(), method);
		hasError = false;
		Assert.True(IsOpenAfterBegin(), method);
		Assert.Equal(2, asked);

		bool IsOpenAfterBegin()
		{
			Member(method).Invoke(surface, arguments);
			return (bool)Field("textEditing").GetValue(surface)! || (bool)Field("richTextEditing").GetValue(surface)!;
		}
		static MethodInfo Member(string name) => typeof(WpfSurfaceDesignerControl).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
		static FieldInfo Field(string name) => typeof(WpfSurfaceDesignerControl).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
	}
}
