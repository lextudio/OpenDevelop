using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Settings;
using Xunit;

namespace OpenDevelop.Base.Tests;

// ExternalSettingsProvider.RefreshCacheAsync, SuspendAsync and ResumeAsync (VS's): the cache is refreshed before every
// read, and a write of the page's values runs between Suspend and Resume.
public class ExternalSettingsLifecycleTests
{
	sealed class Cached : ExternalSettingsProvider
	{
		public readonly List<string> Calls = new();
		public string? RefreshError;
		string cache = "old";

		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("cached", "Cached", null, new ExternalSetting[] {
			new ExternalSetting.String("name", "Name") {
				GetValue = (id, ct) => Task.FromResult<ExternalSettingOperationResult<string>>(cache),
				SetValue = (value, id, ct) => { Calls.Add("set " + value); if (value == "bad") throw new InvalidOperationException("no"); cache = value; return Task.FromResult(ExternalSettingOperationResult.Success()); },
			},
		});

		public override Task<ExternalSettingOperationResult> RefreshCacheAsync(CancellationToken cancellationToken)
		{
			Calls.Add("refresh");
			if (RefreshError != null)
				return Task.FromResult(ExternalSettingOperationResult.Failure(RefreshError));
			cache = "fresh";
			return Task.FromResult(ExternalSettingOperationResult.Success());
		}

		public override Task SuspendAsync(CancellationToken cancellationToken) { Calls.Add("suspend"); return Task.CompletedTask; }

		public override Task ResumeAsync(CancellationToken cancellationToken) { Calls.Add("resume"); return Task.CompletedTask; }
	}

	[Fact]
	public async Task Read_RefreshesTheCacheFirst_AndShowsItsFailure()
	{
		var provider = new Cached();
		var host = new ExternalSettingsHost(provider);
		Assert.Equal("fresh", Assert.Single(await host.ReadAsync(CancellationToken.None)).Value);
		provider.RefreshError = "Store offline.";
		var failed = Assert.Single(await host.ReadAsync(CancellationToken.None));
		Assert.Equal((null, "Store offline.", false), (failed.Value, failed.ErrorMessage, failed.IsEnabled));
		Assert.Equal(new[] { "refresh", "refresh" }, provider.Calls);
	}

	[Fact]
	public async Task Write_RunsBetweenSuspendAndResume_EvenWhenOneFails()
	{
		var provider = new Cached();
		var host = new ExternalSettingsHost(provider);
		Assert.Empty(await host.WriteAsync(new Dictionary<string, string>(), CancellationToken.None));
		Assert.Empty(provider.Calls); // nothing to store, nothing to suspend
		Assert.Single(await host.WriteAsync(new Dictionary<string, string> { ["name"] = "bad" }, CancellationToken.None));
		Assert.Equal(new[] { "suspend", "set bad", "resume" }, provider.Calls);
	}

	[Fact]
	public async Task UnsupportedSetting_IsDisabledWithItsMessage_AndNeverReadOrWritten()
	{
		var unsupported = new ExternalSettingsHost(new Unsupported());
		var value = Assert.Single(await unsupported.ReadAsync(CancellationToken.None));
		Assert.Equal((null, false, "Needs Windows."), (value.Value, value.IsEnabled, value.DisabledMessage));
		var refused = Assert.Single(await unsupported.WriteAsync(new Dictionary<string, string> { ["name"] = "x" }, CancellationToken.None));
		Assert.Equal("Needs Windows.", refused.ErrorMessage);
		Assert.Equal(0, Unsupported.Touched);
	}

	sealed class Unsupported : ExternalSettingsProvider
	{
		public static int Touched;

		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("unsupported", "Unsupported", null, new ExternalSetting[] {
			new ExternalSetting.String("name", "Name") {
				UnsupportedMessage = "Needs Windows.",
				GetValue = (id, ct) => { Touched++; return Task.FromResult<ExternalSettingOperationResult<string>>("v"); },
				SetValue = (value, id, ct) => { Touched++; return Task.FromResult(ExternalSettingOperationResult.Success()); },
			},
		});
	}
}
