using ICSharpCode.AvalonEdit.AddIn;
using ICSharpCode.SharpDevelop.LanguageServices;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class SettledDiagnosticsTests
{
	readonly FakeLanguageService service = new() { WorkspaceRevision = 5 };
	readonly SettledDiagnostics settled = new();

	[Fact]
	public void ARecheckIsOnlyNeededWhenTheWorkspaceChanged()
	{
		Assert.False(settled.AreCurrent(service));
		settled.Set(service, 5, DocumentReadiness.Ready);
		Assert.True(settled.AreCurrent(service));
		service.WorkspaceRevision++;
		Assert.False(settled.AreCurrent(service));
	}

	[Fact]
	public void AnotherServiceOrClearedDiagnosticsNeedARecheck()
	{
		settled.Set(service, 5, DocumentReadiness.Ready);
		Assert.False(settled.AreCurrent(new FakeLanguageService { WorkspaceRevision = 5 }));
		settled.Forget();
		Assert.False(settled.AreCurrent(service));
	}

	[Theory]
	[InlineData(5, DocumentReadiness.Loading)]
	[InlineData(5, DocumentReadiness.Unknown)]
	[InlineData(0, DocumentReadiness.Ready)]
	public void AnUnfinishedWorkspaceOrAServiceWithoutRevisionsIsCheckedAgain(long revision, DocumentReadiness readiness)
	{
		service.WorkspaceRevision = revision;
		settled.Set(service, revision, readiness);
		Assert.False(settled.AreCurrent(service));
	}
}
