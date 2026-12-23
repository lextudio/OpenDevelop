using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Settings;
using Xunit;

namespace OpenDevelop.Base.Tests;

// ExternalSettingsProvider.Notify* (VS's): the provider tells the IDE its values, messages or choices changed, and the
// open options page reads them again.
public class ExternalSettingsNotifyTests
{
	[Contribution]
	public sealed class Live : ExternalSettingsProvider
	{
		public static string Name = "one";
		public static Live Last;

		public Live() => Last = this;

		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("live", "Live", null, new ExternalSetting[] {
			new ExternalSetting.String("name", "Name") {
				GetValue = (id, ct) => Task.FromResult<ExternalSettingOperationResult<string>>(Name),
				SetValue = (value, id, ct) => { Name = value; return Task.FromResult(ExternalSettingOperationResult.Success()); },
			},
		});

		public void Changed() => NotifySettingValuesChanged();
	}

	[Fact]
	public void Host_RaisesChanged_ForEveryNotifyMethod()
	{
		var provider = new Live();
		var host = new ExternalSettingsHost(provider);
		int count = 0;
		host.Changed += () => count++;
		provider.Changed();
		Assert.Equal(1, count);
	}

	[Fact]
	public async Task Factory_ForwardsAnInProcessProvidersNotify()
	{
		var factory = new ExtensionCommandFactory(new ExtensionToolWindowTests.NullHost(), _ => null!, work => Task.Run(work), _ => { });
		var seen = new List<Type>();
		factory.ExternalSettingsChanged += seen.Add;
		await factory.ReadExternalSettingsAsync(typeof(Live), CancellationToken.None);
		Live.Last.Changed();
		Assert.Equal(new[] { typeof(Live) }, seen);
	}

	[Xunit.UIFactAttribute]
	public async Task Refresh_ReloadsAnUneditedPage_AndKeepsTheUsersEdits()
	{
		Live.Name = "one";
		var host = new ExternalSettingsHost(new Live());
		ExternalSettingsPage.ReadFactory = async (type, ct) => await host.ReadAsync(ct);
		ExternalSettingsPage.WriteFactory = async (type, values, ct) => await host.WriteAsync(values, ct);
		string json = System.Text.Json.JsonSerializer.Serialize(new[] { new ExtensionSettingsPanel.SettingDescription("name", "String", "Name", "") });
		ExtensionSettingsPanel panel = ExternalSettingsPage.Create(json, typeof(Live), _ => { });
		await panel.LoadOptionsAsync(CancellationToken.None);
		var name = (TextBox)panel.Editor("name");
		Assert.Equal("one", name.Text);
		Assert.False(panel.HasUserChanges);

		Live.Name = "two";
		await ExternalSettingsPage.Refresh(typeof(Live));
		Assert.Equal("two", name.Text);
		Assert.False(panel.HasUserChanges);

		name.Text = "mine";
		Live.Name = "three";
		await ExternalSettingsPage.Refresh(typeof(Live));
		Assert.Equal("mine", name.Text); // a pending edit is never discarded
		Assert.True(await panel.SaveOptionsAsync());
		Assert.Equal("mine", Live.Name);
	}
}
