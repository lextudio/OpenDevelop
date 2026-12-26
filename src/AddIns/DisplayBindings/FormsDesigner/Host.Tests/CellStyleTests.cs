using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>The styles of the cells of a grid, which Visual Studio's code makes in variables.</summary>
public sealed class CellStyleTests
{
	static DesignerDocumentSnapshot Snapshot(bool vb)
	{
		const string style = "System.Windows.Forms.DataGridViewCellStyle";
		var (me, end) = vb ? ("Me", "") : ("this", ";");
		var body = (vb ? $"Dim dataGridViewCellStyle1 As {style} = New {style}()\n" : $"{style} dataGridViewCellStyle1 = new {style}();\n")
			+ $"{me}.grid1 = {(vb ? "New" : "new")} System.Windows.Forms.DataGridView(){end}\ndataGridViewCellStyle1.BackColor = System.Drawing.Color.Red{end}\n"
			+ $"{me}.grid1.DefaultCellStyle = dataGridViewCellStyle1{end}\n{me}.grid1.Name = \"grid1\"{end}\n{me}.Controls.Add({me}.grid1){end}\n";
		var fileName = "/project/Form1" + (vb ? ".vb" : ".cs");
		return new() { Version = 1, PrimaryFileName = fileName, DesignerFileName = fileName, Files = { new() { FileName = fileName, Kind = "Designer", Text = vb
			? "Partial Class Form1\nInherits System.Windows.Forms.Form\nPrivate Sub InitializeComponent()\n" + body + "End Sub\nFriend grid1 As System.Windows.Forms.DataGridView\nEnd Class\n"
			: "partial class Form1 : System.Windows.Forms.Form\n{\nprivate void InitializeComponent()\n{\n" + body + "}\nprivate System.Windows.Forms.DataGridView grid1;\n}\n" } } };
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task AStyle_IsShownSetAndReset(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var state = await client.OpenAsync(Snapshot(vb), timeout.Token);
		Assert.Equal(("Red", true), Row("DefaultCellStyle.BackColor"));
		Assert.False(Row("DefaultCellStyle.ForeColor").Set);

		// In the variable, before the grid gets it.
		await SetAsync("DefaultCellStyle.BackColor", "Blue");
		await SetAsync("DefaultCellStyle.Format", "N2");
		Assert.Equal(("Blue", true), Row("DefaultCellStyle.BackColor"));
		Assert.Equal(("N2", true), Row("DefaultCellStyle.Format"));
		var text = await TextAsync();
		Assert.Contains("dataGridViewCellStyle1.BackColor = System.Drawing.Color.Blue", text);
		Assert.InRange(text.IndexOf("dataGridViewCellStyle1.Format = \"N2\"", StringComparison.Ordinal), 1, text.IndexOf("grid1.DefaultCellStyle = ", StringComparison.Ordinal));
		Assert.DoesNotContain("this.dataGridViewCellStyle1", text);

		// Without a variable.
		await SetAsync("AlternatingRowsDefaultCellStyle.ForeColor", "Green");
		await SetAsync("RowTemplate.DefaultCellStyle.WrapMode", "True");
		await SetAsync("RowTemplate.Height", "30");
		Assert.Equal(("Green", true), Row("AlternatingRowsDefaultCellStyle.ForeColor"));
		Assert.Equal(("True", true), Row("RowTemplate.DefaultCellStyle.WrapMode"));
		Assert.Equal(("30", true), Row("RowTemplate.Height"));
		text = await TextAsync();
		Assert.Contains("grid1.AlternatingRowsDefaultCellStyle.ForeColor = System.Drawing.Color.Green", text);
		Assert.Contains("grid1.RowTemplate.DefaultCellStyle.WrapMode = System.Windows.Forms.DataGridViewTriState.True", text);

		state = await client.ResetPropertyAsync(1, "grid1", "DefaultCellStyle.BackColor", timeout.Token);
		Assert.Equal(("Window", false), Row("DefaultCellStyle.BackColor"));
		Assert.DoesNotContain("BackColor", await TextAsync());

		(string Value, bool Set) Row(string name)
		{
			Assert.True(state.Accepted, state.Error);
			var row = state.Components.Single(item => item.Name == "grid1").Properties.Single(item => item.Name == name);
			return (row.Value, row.ShouldSerialize);
		}
		async Task SetAsync(string name, string value) => state = await client.SetPropertyAsync(1, "grid1", name, value, timeout.Token);
		async Task<string> TextAsync() => (await client.FlushAsync(1, timeout.Token)).Files.Single().Text;
	}
}
