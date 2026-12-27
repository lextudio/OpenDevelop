using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>Handlers in every form that Visual Studio and this designer write: read, opened, changed and cleared.</summary>
public sealed class EventHandlerTests
{
	const string CSharpHandler = "\nprivate void Pressed(object sender, System.EventArgs e)\n{\n}\n";
	static string BasicHandler(string handles) => "\nPrivate Sub Pressed(sender As Object, e As System.EventArgs)" + handles + "\nEnd Sub\n";

	/// <summary>Form1 with button1 and button2. A class Helper stands before the form's own in the user's file.</summary>
	static DesignerDocumentSnapshot Snapshot(bool vb, string members = "", string hookup = "", bool oneFile = false)
	{
		var (me, end, create) = vb ? ("Me", "", "New") : ("this", ";", "new");
		var body = string.Concat(new[] { "button1", "button2" }.Select(name => $"{me}.{name} = {create} System.Windows.Forms.Button(){end}\n{me}.{name}.Size = {create} System.Drawing.Size(75, 23){end}\n{me}.Controls.Add({me}.{name}){end}\n"))
			+ (hookup.Length == 0 ? "" : hookup + end + "\n");
		var method = vb ? "Private Sub InitializeComponent()\n" + body + "End Sub\nFriend WithEvents button1 As System.Windows.Forms.Button\nFriend WithEvents button2 As System.Windows.Forms.Button\n"
			: "private void InitializeComponent()\n{\n" + body + "}\nprivate System.Windows.Forms.Button button1;\nprivate System.Windows.Forms.Button button2;\n";
		string Type(string content) => vb ? "Partial Class Form1\nInherits System.Windows.Forms.Form\n" + content + "End Class\n" : "partial class Form1 : System.Windows.Forms.Form\n{\n" + content + "}\n";
		var helper = vb ? "Class Helper\nEnd Class\n" : "class Helper\n{\n}\n";
		var extension = vb ? ".vb" : ".cs";
		var designer = "/project/Form1" + (oneFile ? "" : ".Designer") + extension;
		var snapshot = new DesignerDocumentSnapshot { Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = designer };
		if (!oneFile) snapshot.Files.Add(new() { FileName = "/project/Form1" + extension, Kind = "Source", Text = helper + Type(members) });
		snapshot.Files.Add(new() { FileName = designer, Kind = "Designer", Text = oneFile ? helper + Type(members + method) : Type(method) });
		return snapshot;
	}

	static async Task<FormsDesignerHostClient> OpenAsync(DesignerDocumentSnapshot snapshot, CancellationToken cancellation)
	{
		var client = await FormsDesignerHostClient.StartAsync("", "", cancellation, FormsDesignerHostClientTests.HostDll());
		var state = await client.OpenAsync(snapshot, cancellation);
		Assert.True(state.Accepted, state.Error);
		return client;
	}

	static string Handler(DesignerSessionState state, string component, string name) => state.Components.Single(item => item.Name == component).Events.Single(item => item.Name == name).Handler;

	static async Task<(string Code, string Designer)> TextsAsync(FormsDesignerHostClient client, CancellationToken cancellation)
	{
		var files = (await client.FlushAsync(1, cancellation)).Files;
		return (files.SingleOrDefault(file => file.Kind == "Source")?.Text ?? "", files.Single(file => file.Kind == "Designer").Text);
	}

	/// <summary>The texts as the host returns them when nothing changed: without "this." in InitializeComponent.</summary>
	static (string Code, string Designer) Unchanged(DesignerDocumentSnapshot snapshot)
		=> (snapshot.Files[0].Text, snapshot.Files[1].Text);

	static int Count(string text, string part) => text.Split(part).Length - 1;

	[Theory]
	[InlineData(false, "this.button1.Click += new System.EventHandler(this.Pressed)")]
	[InlineData(false, "this.button1.Click += this.Pressed")]
	[InlineData(false, "button1.Click += Pressed")]
	[InlineData(true, "AddHandler Me.button1.Click, AddressOf Me.Pressed")]
	[InlineData(true, "AddHandler Button1.Click, AddressOf Pressed")]
	[InlineData(true, "AddHandler Me.button1.Click, New System.EventHandler(AddressOf Me.Pressed)")]
	public async Task AHookup_IsRead_KeptAndChanged(bool vb, string hookup)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(vb, vb ? BasicHandler("") : CSharpHandler, hookup);
		var unchanged = Unchanged(snapshot);
		using var client = await OpenAsync(snapshot, timeout.Token);
		var state = await client.ActivateDefaultEventAsync(1, "button1", timeout.Token);
		Assert.Equal("Pressed", Handler(state, "button1", "Click"));
		var texts = await TextsAsync(client, timeout.Token);
		Assert.Equal(unchanged, texts);

		await client.SetEventAsync(1, "button1", "Click", "Other", timeout.Token);
		await client.ActivateDefaultEventAsync(1, "button1", timeout.Token);
		texts = await TextsAsync(client, timeout.Token);
		Assert.Equal(1, Count(texts.Code, vb ? "Sub Other(" : "void Other("));
		Assert.Equal(1, Count(texts.Designer, "Other"));
		Assert.Equal(hookup.Contains("EventHandler"), texts.Designer.Contains("EventHandler"));
		// Not in the class before the form's.
		Assert.True(texts.Code.IndexOf("Other", StringComparison.Ordinal) > texts.Code.IndexOf("Class Form1", StringComparison.OrdinalIgnoreCase));

		Assert.Equal("", Handler(await client.SetEventAsync(1, "button1", "Click", "", timeout.Token), "button1", "Click"));
		Assert.DoesNotContain(".Click", (await TextsAsync(client, timeout.Token)).Designer);
	}

	/// <summary>As Visual Studio writes them: a hookup stands with the lines of its component, not after the calls that resume the layout.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task ANewHookup_StandsInTheBlockOfItsComponent(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(vb, vb ? BasicHandler("") : CSharpHandler, vb ? "Me.button2.ResumeLayout(False)\nMe.ResumeLayout(False)" : "this.button2.ResumeLayout(false);\nthis.ResumeLayout(false)");
		using var client = await OpenAsync(snapshot, timeout.Token);
		foreach (var (element, name) in new[] { ("button1", "Click"), ("button2", "Click"), ("Form1", "Load"), ("button1", "Enter") })
			Assert.Equal("Pressed", Handler(await client.SetEventAsync(1, element, name, "Pressed", timeout.Token), element, name));

		var lines = (await TextsAsync(client, timeout.Token)).Designer.Split('\n').Select(line => line.Trim().Replace("this.", "").Replace("Me.", "")).ToList();
		int Line(string text) => lines.FindIndex(line => line.Contains(text, StringComparison.Ordinal));
		if (vb) {
			// These stand in the user's code.
			Assert.DoesNotContain("AddHandler", (await TextsAsync(client, timeout.Token)).Designer);
			Assert.Contains("e As System.EventArgs) Handles button1.Click, button2.Click, MyBase.Load, button1.Enter\n", (await TextsAsync(client, timeout.Token)).Code);
			return;
		}
		var order = new[] { "button1.Size", "button1.Click", "button1.Enter", "Controls.Add(button1", "button2 = ", "button2.Size", "button2.Click", "Controls.Add(button2", "Load", "button2.ResumeLayout" }.Select(Line).ToList();
		Assert.True(order[0] >= 0 && order.SequenceEqual(order.Distinct().Order()), String.Join(", ", order) + "\n" + String.Join("\n", lines));
	}

	[Fact]
	public async Task AHandlesClause_IsRead_ChangedAndCleared()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(true, BasicHandler(" Handles Button1.Click, button2.Click, MyBase.Load"));
		var unchanged = Unchanged(snapshot);
		using var client = await OpenAsync(snapshot, timeout.Token);
		foreach (var element in new[] { "button1", "button2", "Form1" }) {
			var state = await client.ActivateDefaultEventAsync(1, element, timeout.Token);
			Assert.Equal("Pressed", Handler(state, element, element == "Form1" ? "Load" : "Click"));
		}
		var texts = await TextsAsync(client, timeout.Token);
		Assert.Equal(unchanged, texts);

		await client.SetEventAsync(1, "button2", "Click", "Other", timeout.Token);
		texts = await TextsAsync(client, timeout.Token);
		Assert.Contains("e As System.EventArgs) Handles Button1.Click, MyBase.Load\n", texts.Code);
		Assert.Contains("Private Sub Other(sender As Object, e As System.EventArgs) Handles button2.Click", texts.Code);
		Assert.DoesNotContain("AddHandler", texts.Designer);

		var back = await client.SetEventAsync(1, "button2", "Click", "pressed", timeout.Token);
		Assert.Equal("Pressed", Handler(back, "button2", "Click"));
		await client.SetEventAsync(1, "Form1", "Load", "", timeout.Token);
		texts = await TextsAsync(client, timeout.Token);
		Assert.Contains("e As System.EventArgs) Handles Button1.Click, button2.Click\n", texts.Code);
		Assert.Contains("Private Sub Other(sender As Object, e As System.EventArgs)" + Environment.NewLine, texts.Code.ReplaceLineEndings());
	}

	/// <summary>As in Visual Studio. The SDK refuses AddHandler in InitializeComponent (WFO3012).</summary>
	[Fact]
	public async Task ANewHandler_OfVisualBasic_HasAHandlesClauseAndCompiles()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(true, hookup: "Me.Stop = New System.Windows.Forms.Button()\nMe.split = New System.Windows.Forms.SplitContainer()\nMe.Controls.Add(Me.Stop)\nMe.Controls.Add(Me.split)\nMe.plain = New System.Windows.Forms.Button()\nMe.Controls.Add(Me.plain)");
		snapshot.Files[1].Text = snapshot.Files[1].Text.Replace("End Class", "Friend WithEvents [Stop] As System.Windows.Forms.Button\nFriend WithEvents split As System.Windows.Forms.SplitContainer\nFriend plain As System.Windows.Forms.Button\nEnd Class");
		var before = snapshot.Files[1].Text;
		using var client = await OpenAsync(snapshot, timeout.Token);
		foreach (var element in new[] { "button1", "Form1", "Stop", "split.Panel1" })
			Assert.True((await client.ActivateDefaultEventAsync(1, element, timeout.Token)).Accepted);
		var state = await client.SetEventAsync(1, "button2", "Click", "button1_Click", timeout.Token);
		Assert.Equal(("button1_Click", "Form1_Load", "Stop_Click"), (Handler(state, "button2", "Click"), Handler(state, "Form1", "Load"), Handler(state, "Stop", "Click")));
		var texts = await TextsAsync(client, timeout.Token);
		Assert.Contains("Handles button1.Click, button2.Click", texts.Code);
		Assert.Contains("Handles MyBase.Load", texts.Code);
		Assert.Contains("Handles [Stop].Click", texts.Code);
		Assert.Contains("Handles split.Panel1.", texts.Code);
		Assert.Equal(before, texts.Designer);

		// A field that can stand in no such clause.
		await client.ActivateDefaultEventAsync(1, "plain", timeout.Token);
		texts = await TextsAsync(client, timeout.Token);
		Assert.Equal(1, Count(texts.Designer, "AddHandler"));
		Assert.Contains("Sub plain_Click(", texts.Code);

		var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
			.Append(Path.Combine(Path.GetDirectoryName(FormsDesignerHostClientTests.HostDll())!, "System.Windows.Forms.dll"))
			.Where(File.Exists).DistinctBy(Path.GetFileName).Select(file => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(file));
		var errors = Microsoft.CodeAnalysis.VisualBasic.VisualBasicCompilation.Create("Handlers", new[] { texts.Code, texts.Designer }
				.Select(text => Microsoft.CodeAnalysis.VisualBasic.VisualBasicSyntaxTree.ParseText(text)), references,
				new(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary))
			.GetDiagnostics().Where(item => item.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToArray();
		Assert.True(errors.Length == 0, string.Join("\n", errors.Take(10)) + "\n" + texts.Code + texts.Designer);
	}

	[Fact]
	public async Task ADeletedControl_LeavesTheHandlesClauses()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await OpenAsync(Snapshot(true, BasicHandler(" Handles Button1.Click, button2.Click")), timeout.Token);
		Assert.True((await client.DeleteElementsAsync(1, ["button1"], timeout.Token)).Accepted);
		Assert.Contains("e As System.EventArgs) Handles button2.Click\n", (await TextsAsync(client, timeout.Token)).Code);
		Assert.True((await client.DeleteElementsAsync(1, ["button2"], timeout.Token)).Accepted);
		Assert.Contains("e As System.EventArgs)\n", (await TextsAsync(client, timeout.Token)).Code);
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task AFormInOneFile_GetsTheMethodToo(bool vb)
	{
		var constructor = vb ? "Dim title As String\nPublic Sub New(title As String)\nMe.title = title\nEnd Sub\n" : "string title;\npublic Form1(string title)\n{\nthis.title = title;\n}\n";
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await OpenAsync(Snapshot(vb, constructor, oneFile: true), timeout.Token);
		await client.ActivateDefaultEventAsync(1, "button1", timeout.Token);
		await client.ActivateDefaultEventAsync(1, "button1", timeout.Token);
		var text = (await TextsAsync(client, timeout.Token)).Designer;
		Assert.Equal(1, Count(text, vb ? "Sub button1_Click(" : "void button1_Click("));
		Assert.Equal(1, Count(text, vb ? "Handles button1.Click" : ".Click +="));
		Assert.Contains(constructor, text);
	}

	[Theory]
	[InlineData(false, "this.button1.Click += (sender, e) => Close()")]
	[InlineData(true, "AddHandler Me.button1.Click, Sub() Close()")]
	public async Task CodeThatIsNoMethodName_IsNeverWrittenAsOne(bool vb, string hookup)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(vb, "", hookup);
		var unchanged = Unchanged(snapshot);
		using var client = await OpenAsync(snapshot, timeout.Token);
		Assert.False((await client.ActivateDefaultEventAsync(1, "button1", timeout.Token)).Accepted);
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetEventAsync(1, "button1", "Click", "AddressOf Pressed", timeout.Token));
		Assert.Equal(unchanged, await TextsAsync(client, timeout.Token));
	}
}
