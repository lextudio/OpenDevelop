// Copyright (c) 2026 LeXtudio Inc. (https://www.lextudio.com)
// This code is distributed under the MIT license (for details please see \doc\license.txt)

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>An open page after its project was built again.</summary>
public class NewBuildTests
{
	/// <summary>Writes the assembly of a project whose controls have these names and this width.</summary>
	static void Build(string file, double width, params string[] controls)
	{
		var assembly = new PersistedAssemblyBuilder(new AssemblyName("Built") { Version = new Version(1, 0) }, typeof(object).Assembly);
		var module = assembly.DefineDynamicModule("Built");
		var control = typeof(System.Windows.Controls.ContentControl);
		foreach (var name in controls) {
			var type = module.DefineType("Built." + name, TypeAttributes.Public | TypeAttributes.Class, control);
			var code = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes).GetILGenerator();
			code.Emit(OpCodes.Ldarg_0);
			code.Emit(OpCodes.Call, control.GetConstructor(Type.EmptyTypes)!);
			code.Emit(OpCodes.Ldarg_0);
			code.Emit(OpCodes.Ldc_R8, width);
			code.Emit(OpCodes.Call, control.GetProperty("Width")!.SetMethod!);
			code.Emit(OpCodes.Ret);
			type.CreateType();
		}
		assembly.Save(file);
	}

	[Fact]
	public async Task AnOpenPage_TakesTheNewAndTheChangedControls_WhenItIsUpdated()
	{
		var folder = Directory.CreateTempSubdirectory("od-build-").FullName;
		try {
			var file = Path.Combine(folder, "Built.dll");
			Build(file, 40, "First");
			const string xaml = """<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:l="clr-namespace:Built;assembly=Built" Width="200" Height="100"><l:First /></Canvas>""";
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
			using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
			var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, xaml, file), timeout.Token);
			Assert.True(opened.Accepted, opened.Error);
			Assert.Equal(40, opened.Tree!.Children.Single().Width);

			Build(file, 60, "First", "Second");
			var updated = await client.UpdateAsync(WpfSurfaceHostRpcTests.Snapshot(2, xaml, file), timeout.Token);
			Assert.True(updated.Accepted, updated.Error);
			Assert.Equal(60, updated.Tree!.Children.Single().Width);
			var dropped = await client.AddElementAsync(updated.Version, updated.Tree.Id, new DesignerToolboxItemInfo { Name = "Second", DisplayName = "Second", TypeName = "Second", XamlNamespace = "clr-namespace:Built;assembly=Built" }, "", 10, 10, cancellationToken: timeout.Token);
			Assert.True(dropped.Accepted, dropped.Error);
			Assert.Contains("<l:Second", (await client.FlushAsync(dropped.Version, timeout.Token)).Files.Single().Text, StringComparison.Ordinal);
		} finally {
			Directory.Delete(folder, true);
		}
	}
}
