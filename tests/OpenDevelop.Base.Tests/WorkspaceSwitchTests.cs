using System;
using System.IO;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// Switching from a trusted workspace A to a restricted workspace B: nothing started for A may reach B.
/// See doc/technotes/workspace-trust.md, "Switching workspaces".
/// </summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class WorkspaceSwitchTests : IDisposable
{
	readonly string temp = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "WorkspaceSwitch-" + Guid.NewGuid().ToString("N")));
	readonly WorkspaceTrustService trust;
	readonly string a;
	readonly string b;

	public WorkspaceSwitchTests()
	{
		SD.InitializeForUnitTests();
		a = Workspace("A");
		b = Workspace("B");
		trust = new WorkspaceTrustService(Path.Combine(temp, "config", "workspace-trust.json"), enabled: true);
		SD.Services.AddService(typeof(IWorkspaceTrustService), trust);
		trust.Trust(a);
	}

	public void Dispose()
	{
		LspServiceManager.ReleaseServicesUnder(new[] { a, b });
		SD.TearDownForUnitTests();
		try { Directory.Delete(temp, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
	}

	string Workspace(string name)
	{
		string root = Path.Combine(temp, name);
		Directory.CreateDirectory(Path.Combine(root, ".git"));
		File.WriteAllText(Path.Combine(root, "App.csproj"), "<Project />");
		File.WriteAllText(Path.Combine(root, "main.js"), "");
		return root;
	}

	static LspServerLaunchSpec Spec(string root) => new LspServerLaunchSpec("javascript", "node", "server.js", "--root", root);

	[Fact]
	public void Epoch_MovesWhenTheWorkspaceOrItsTrustChanges()
	{
		long start = trust.Epoch;
		trust.SetCurrentWorkspace(a);
		long afterOpen = trust.Epoch;
		trust.Trust(b);
		long afterTrust = trust.Epoch;
		trust.Revoke(b);
		long afterRevoke = trust.Epoch;
		trust.SetCurrentWorkspace(null);
		Assert.True(start < afterOpen);
		Assert.True(afterOpen < afterTrust);
		Assert.True(afterTrust < afterRevoke);
		Assert.True(afterRevoke < trust.Epoch);
	}

	[Fact]
	public async Task ADelayedResultFromA_IsStaleOnceBIsOpen()
	{
		trust.SetCurrentWorkspace(a);
		long epoch = WorkspaceTrust.CaptureEpoch();
		var release = new TaskCompletionSource();
		// A's diagnostics request: still running while the user closes A and opens B.
		var delayed = Task.Run(async () => {
			await release.Task;
			return WorkspaceTrust.IsCurrent(epoch, TrustCapability.SemanticAnalysis);
		});

		trust.SetCurrentWorkspace(null);
		trust.SetCurrentWorkspace(b);
		Assert.Equal(TrustState.Restricted, trust.CurrentState);
		release.SetResult();

		Assert.False(await delayed);
	}

	[Fact]
	public async Task AReopenOfTheSameWorkspace_AlsoInvalidatesInFlightResults()
	{
		trust.SetCurrentWorkspace(a);
		long epoch = WorkspaceTrust.CaptureEpoch();
		trust.SetCurrentWorkspace(null);
		trust.SetCurrentWorkspace(a);
		Assert.False(WorkspaceTrust.IsCurrent(epoch, TrustCapability.SemanticAnalysis));
		await Task.CompletedTask;
	}

	[Fact]
	public void EnteringRestrictedB_ReleasesEveryServerOfA_AndStartsNoneForB()
	{
		trust.SetCurrentWorkspace(a);
		var serviceA = LspServiceManager.GetService(Path.Combine(a, "main.js"), Spec(a));
		Assert.NotNull(serviceA);
		// A file outside A's folder, reached while A is open: no solution-closed event ever releases it.
		string outside = Path.Combine(temp, "loose");
		Directory.CreateDirectory(outside);
		var loose = LspServiceManager.GetService(Path.Combine(outside, "x.js"), Spec(outside));
		Assert.NotNull(loose);

		trust.SetCurrentWorkspace(null);
		trust.SetCurrentWorkspace(b);

		Assert.Equal(0, LspServiceManager.ServiceCount);
		// Every way in to the manager answers "no service" for B, wherever the file lives.
		Assert.Null(LspServiceManager.GetService(Path.Combine(b, "main.js"), Spec(b)));
		Assert.Null(LspServiceManager.GetService(Path.Combine(a, "main.js"), Spec(a)));
		Assert.Null(LspServiceManager.GetService(Path.Combine(outside, "x.js"), Spec(outside)));
		Assert.Equal(0, LspServiceManager.ServiceCount);
	}

	[Fact]
	public void TrustingB_StartsAServerRootedAtB()
	{
		trust.SetCurrentWorkspace(b);
		Assert.Null(LspServiceManager.GetService(Path.Combine(b, "main.js"), Spec(b)));

		trust.Trust(b);

		Assert.NotNull(LspServiceManager.GetService(Path.Combine(b, "main.js"), Spec(b)));
		Assert.Equal(1, LspServiceManager.ReleaseServicesUnder(new[] { b }));
		Assert.Equal(0, LspServiceManager.ReleaseServicesUnder(new[] { a }));
	}

	[Fact]
	public void ALinkInsideTrustedA_PointingAtUntrustedB_IsRestricted()
	{
		string link = Path.Combine(a, "link-to-b");
		if (!TryLink(link, b))
			return; // no symlink privilege on this machine
		Assert.Equal(TrustState.Restricted, trust.GetState(Path.Combine(link, "main.js")));
		trust.SetCurrentWorkspace(link);
		Assert.Equal(TrustState.Restricted, trust.CurrentState);
	}

	[Fact]
	public void ALinkFromOutside_PointingIntoTrustedA_IsTrustedOnlyThroughItsTarget()
	{
		string link = Path.Combine(temp, "link-to-a");
		if (!TryLink(link, a))
			return;
		Assert.Equal(TrustState.Trusted, trust.GetState(Path.Combine(link, "main.js")));
		trust.Revoke(a);
		// Revocation keeps this session's grant for the real folder, and the link follows its target.
		Assert.Equal(TrustState.Trusted, trust.GetState(Path.Combine(link, "main.js")));
	}

	static bool TryLink(string link, string target)
	{
		try {
			Directory.CreateSymbolicLink(link, target);
			return true;
		} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException) {
			return false;
		}
	}
}
