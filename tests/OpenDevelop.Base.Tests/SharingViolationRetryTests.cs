using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// Saving a project file right after a solution opens can meet a Windows sharing violation while a design-time build
/// still reads the file (CI: WorkbenchTests.RemoveGlobCoveredFile_ReportsUnsupportedInsteadOfSilentlyNoOp).
/// MSBuildBasedProject.Save retries only that error.
/// </summary>
public sealed class SharingViolationRetryTests
{
	static IOException SharingViolation() => new("The process cannot access the file because it is being used by another process.", unchecked((int)0x80070020));

	[Fact]
	public void RetriesASharingViolationUntilTheWriteSucceeds()
	{
		int calls = 0;
		SharingViolationRetry.Run(() => {
			if (++calls < 3)
				throw SharingViolation();
		}, attempts: 5, delay: TimeSpan.Zero);
		Assert.Equal(3, calls);
	}

	[Fact]
	public void GivesUpAfterTheLastAttempt()
	{
		int calls = 0;
		var ex = Assert.Throws<IOException>(() => SharingViolationRetry.Run(() => { calls++; throw SharingViolation(); }, attempts: 4, delay: TimeSpan.Zero));
		Assert.Equal(4, calls);
		Assert.True(SharingViolationRetry.IsSharingViolation(ex));
	}

	[Fact]
	public void DoesNotRetryOtherIOErrors()
	{
		int calls = 0;
		Assert.Throws<DirectoryNotFoundException>(() => SharingViolationRetry.Run(() => { calls++; throw new DirectoryNotFoundException(); }, attempts: 5, delay: TimeSpan.Zero));
		Assert.Equal(1, calls);
		Assert.False(SharingViolationRetry.IsSharingViolation(new IOException("disk full", unchecked((int)0x80070070))));
	}
}
