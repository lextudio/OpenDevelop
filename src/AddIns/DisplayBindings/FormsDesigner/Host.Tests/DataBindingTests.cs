using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>Data binding in the Properties pad: a BindingSource of a project class, lists and grids that show it, single properties
/// bound to its members, and the source that is written for them.</summary>
public sealed class DataBindingTests
{
	const string Customer = "FormsDesigner.CustomControlFixture.Customer";

	static DesignerDocumentSnapshot Snapshot(bool vb, params string[] statements)
	{
		var (me, end, create) = vb ? ("Me", "", "New") : ("this", ";", "new");
		var controls = "textBox1:TextBox checkBox1:CheckBox button1:Button list1:ListBox grid1:DataGridView customers:BindingSource orders:BindingSource"
			.Split(' ').Select(item => item.Split(':')).ToArray();
		var body = string.Join("\n", controls.Select(c => $"{me}.{c[0]} = {create} System.Windows.Forms.{c[1]}(){end}")
			.Concat(statements.Select(statement => $"{me}.{statement}{end}"))
			.Concat(controls.Where(c => c[1] != "BindingSource").Select(c => $"{me}.Controls.Add({me}.{c[0]}){end}")));
		var text = vb
			? "Partial Class Form1\nInherits System.Windows.Forms.Form\nPrivate Sub InitializeComponent()\n" + body + "\nEnd Sub\n"
				+ string.Join("\n", controls.Select(c => $"Friend WithEvents {c[0]} As System.Windows.Forms.{c[1]}")) + "\nEnd Class\n"
			: "namespace Sample;\npartial class Form1\n{\nprivate void InitializeComponent()\n{\n" + body + "\n}\n"
				+ string.Join("\n", controls.Select(c => $"private System.Windows.Forms.{c[1]} {c[0]};")) + "\n}\n";
		var extension = vb ? ".vb" : ".cs";
		return new() {
			Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension,
			ProjectAssemblyPath = FormsDesignerHostClientTests.CustomControlFixtureDll(),
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1" + extension, Kind = "Source",
					Text = vb ? "Public Class Form1\nEnd Class\n" : "namespace Sample; partial class Form1 : System.Windows.Forms.Form { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer" + extension, Kind = "Designer", Text = text }
			}
		};
	}

	static string TypeOf(bool vb, string type) => (vb ? "GetType(" : "typeof(") + type + ")";
	static string Bind(bool vb, string control, string property, string source, string member, string more = "True")
		=> $"{control}.DataBindings.Add({(vb ? "New" : "new")} System.Windows.Forms.Binding(\"{property}\", {(vb ? "Me" : "this")}.{source}, \"{member}\", {(vb ? more : more.ToLowerInvariant())}))";

	/// <summary>The child host with the version that its next call must name.</summary>
	sealed class Session(FormsDesignerHostClient client, CancellationToken cancellation) : IDisposable
	{
		long version;

		public static async Task<Session> StartAsync(CancellationToken cancellation)
			=> new(await FormsDesignerHostClient.StartAsync("", "", cancellation, FormsDesignerHostClientTests.HostDll()), cancellation);
		public Task<DesignerSessionState> Open(DesignerDocumentSnapshot snapshot) => Keep(client.OpenAsync(snapshot, cancellation));
		public Task<DesignerSessionState> SetProperty(string element, string property, string value) => Keep(client.SetPropertyAsync(version, element, property, value, cancellation));
		public Task<DesignerSessionState> ResetProperty(string element, string property) => Keep(client.ResetPropertyAsync(version, element, property, cancellation));
		public async Task<string> Text() => (await client.FlushAsync(version, cancellation)).Files.Single(file => file.Kind == "Designer").Text.WithoutSelf();
		public void Dispose() => client.Dispose();

		async Task<DesignerSessionState> Keep(Task<DesignerSessionState> call)
		{
			var state = await call;
			version = state.Version;
			return state;
		}
	}

	static DesignerPropertyInfo? Find(DesignerSessionState state, string element, string property)
		=> state.Components.Single(component => component.Name == element).Properties.SingleOrDefault(item => item.Name == property);
	static DesignerPropertyInfo Row(DesignerSessionState state, string element, string property)
		=> Find(state, element, property) ?? throw new InvalidOperationException($"No row {element}.{property}");

	[Theory, InlineData(false), InlineData(true)]
	public async Task ABindingSource_TakesAProjectClass_AndOffersItsMembers(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await Session.StartAsync(timeout.Token);
		var state = await client.Open(Snapshot(vb));
		Assert.True(state.Accepted, state.Error);
		var source = Row(state, "customers", "DataSource");
		Assert.False(source.IsReadOnly);
		Assert.Contains(Customer, source.SuggestedValues);
		Assert.Null(Find(state, "textBox1", "DataBindings_Text")); // nothing to bind to yet

		state = await client.SetProperty("customers", "DataSource", Customer);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal(Customer, Row(state, "customers", "DataSource").Value);
		Assert.Contains("customers - Name", Row(state, "textBox1", "DataBindings_Text").AllowedValues);

		state = await client.SetProperty("orders", "DataSource", "customers");
		Assert.Equal(["Orders"], Row(state, "orders", "DataMember").SuggestedValues);
		state = await client.SetProperty("orders", "DataMember", "Orders");
		Assert.True(state.Accepted, state.Error);

		var text = await client.Text();
		Assert.Contains("customers.DataSource = " + TypeOf(vb, Customer), text);
		Assert.Contains("orders.DataSource = customers", text);
		Assert.Contains("orders.DataMember = \"Orders\"", text);
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task AListAndAGrid_ShowABindingSource(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await Session.StartAsync(timeout.Token);
		var state = await client.Open(Snapshot(vb, "customers.DataSource = " + TypeOf(vb, Customer)));
		Assert.Equal(["", "customers", "orders"], Row(state, "list1", "DataSource").AllowedValues);
		state = await client.SetProperty("list1", "DataSource", "customers");
		Assert.Contains("Name", Row(state, "list1", "DisplayMember").SuggestedValues);
		await client.SetProperty("list1", "DisplayMember", "Name");
		state = await client.SetProperty("grid1", "DataSource", "customers");
		Assert.True(state.Accepted, state.Error);
		Assert.Equal("customers", Row(state, "grid1", "DataSource").Value);

		var text = await client.Text();
		Assert.Contains("list1.DataSource = customers", text);
		Assert.Contains("list1.DisplayMember = \"Name\"", text);
		Assert.Contains("grid1.DataSource = customers", text);
		state = await client.ResetProperty("grid1", "DataSource");
		Assert.True(state.Accepted, state.Error);
		Assert.Equal("", Row(state, "grid1", "DataSource").Value);
	}

	/// <summary>What the IDE copies of a component is what its rows say, and a paste sets it in this order.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task TheDataRows_CanBeCopied(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await Session.StartAsync(timeout.Token);
		var state = await client.Open(Snapshot(vb, "customers.DataSource = " + TypeOf(vb, Customer), "list1.DataSource = " + (vb ? "Me" : "this") + ".customers",
			"list1.DisplayMember = \"Name\"", Bind(vb, "textBox1", "Text", "customers", "Name")));
		foreach (var (element, property, value) in new[] { ("customers", "DataSource", Customer), ("list1", "DataSource", "customers"), ("list1", "DisplayMember", "Name"), ("textBox1", "DataBindings_Text", "customers - Name") }) {
			var row = Row(state, element, property);
			Assert.Equal((value, true, false), (row.Value, row.ShouldSerialize, DesignerPropertySemantics.IsReadOnly(row)));
		}
		await client.SetProperty("orders", "DataSource", Customer);
		await client.SetProperty("grid1", "DataSource", "orders");
		state = await client.SetProperty("checkBox1", "DataBindings_Text", "orders - Name");
		Assert.True(state.Accepted, state.Error);
		Assert.Equal("orders - Name", Row(state, "checkBox1", "DataBindings_Text").Value);
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task AProperty_IsBound_BoundElsewhere_AndFreed(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await Session.StartAsync(timeout.Token);
		await client.Open(Snapshot(vb, "customers.DataSource = " + TypeOf(vb, Customer)));
		var state = await client.SetProperty("textBox1", "DataBindings_Text", "customers - Name");
		Assert.True(state.Accepted, state.Error);
		Assert.Equal("customers - Name", Row(state, "textBox1", "DataBindings_Text").Value);
		state = await client.SetProperty("checkBox1", "DataBindings_Checked", "customers - Active");
		Assert.True(state.Accepted, state.Error);
		Assert.Equal(["", "customers - Save"], Row(state, "button1", "DataBindings_Command").AllowedValues);
		state = await client.SetProperty("button1", "DataBindings_Command", "customers - Save");
		Assert.True(state.Accepted, state.Error);
		var text = await client.Text();
		foreach (var (control, property, member) in new[] { ("textBox1", "Text", "Name"), ("checkBox1", "Checked", "Active"), ("button1", "Command", "Save") })
			Assert.Contains(Bind(vb, control, property, "customers", member).Replace("Me.", "").Replace("this.", ""), text);

		state = await client.ResetProperty("textBox1", "DataBindings_Text");
		Assert.True(state.Accepted, state.Error);
		Assert.Equal("", Row(state, "textBox1", "DataBindings_Text").Value);
		text = await client.Text();
		Assert.DoesNotContain("textBox1.DataBindings", text);
		Assert.Contains("checkBox1.DataBindings", text);
	}

	/// <summary>A format or an update mode that the source gives a binding is kept when its member changes.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task ChangingABinding_KeepsItsOtherArguments(bool vb)
	{
		const string Mode = "True, System.Windows.Forms.DataSourceUpdateMode.OnPropertyChanged";
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await Session.StartAsync(timeout.Token);
		var state = await client.Open(Snapshot(vb, "customers.DataSource = " + TypeOf(vb, Customer),
			Bind(vb, "textBox1", "Text", "customers", "Name").Replace(vb ? "True" : "true", vb ? Mode : "true" + Mode[4..])));
		Assert.Equal("customers - Name", Row(state, "textBox1", "DataBindings_Text").Value);
		state = await client.SetProperty("textBox1", "DataBindings_Text", "customers - Active");
		Assert.True(state.Accepted, state.Error);
		var text = await client.Text();
		Assert.Contains("\"Active\", " + (vb ? Mode : "true" + Mode[4..]), text);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "DataBindings.Add"));
	}

	[Theory, InlineData("customers - Missing"), InlineData("nothing - Name"), InlineData("Name"), InlineData("customers - Save")]
	public async Task WhatCannotBeBound_IsRefused_AndTheSourceStays(string wrong)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await Session.StartAsync(timeout.Token);
		await client.Open(Snapshot(false, "customers.DataSource = " + TypeOf(false, Customer)));
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetProperty("textBox1", "DataBindings_Text", wrong));
		Assert.DoesNotContain("DataBindings", await client.Text());
	}
}
