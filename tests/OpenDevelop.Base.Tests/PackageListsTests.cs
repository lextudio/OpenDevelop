using System.Reflection;

using ICSharpCode.ILSpy.Util;
using ICSharpCode.PackageManagement;
using ICSharpCode.PackageManagement.Design;
using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>When the lists of Manage Packages are read again.</summary>
[Collection(nameof(PackageOperationGate))]
public sealed class PackageListsTests
{
	readonly Tasks tasks = new();
	readonly FakeRegisteredPackageRepositories sources = new();
	readonly PackagesViewModels lists;

	public PackageListsTests()
	{
		Assert.True(SpinWait.SpinUntil(() => !PackageOperationGate.IsBusy, TimeSpan.FromSeconds(10)));
		lists = new PackagesViewModels(new FakePackageManagementSolution { UsesPackageReferences = true }, sources,
			DispatchProxy.Create<IThreadSafePackageManagementEvents, Silent>(), DispatchProxy.Create<IPackageActionRunner, Silent>(), tasks);
	}

	/// <summary>Counts the lists that are read, and reads none.</summary>
	sealed class Tasks : ITaskFactory
	{
		public int Started;
		public ITask<TResult> CreateTask<TResult>(Func<TResult> function, Action<ITask<TResult>> continueWith) => new Counted<TResult>(this);

		sealed class Counted<TResult>(Tasks tasks) : ITask<TResult>
		{
			public void Start() => tasks.Started++;
			public void Cancel() { }
			public TResult Result => throw new NotSupportedException();
			public bool IsCancelled => false;
			public bool IsFaulted => false;
			public AggregateException Exception => throw new NotSupportedException();
		}
	}

	public class Silent : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? method, object?[]? args) => null;
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void ASourceIsSelectedForBothLists(bool onAvailable)
	{
		PackagesViewModel selecting = onAvailable ? lists.AvailablePackagesViewModel : lists.UpdatedPackagesViewModel;
		PackagesViewModel other = onAvailable ? lists.UpdatedPackagesViewModel : lists.AvailablePackagesViewModel;
		var changed = new List<string?>();
		other.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
		var source = sources.AddOnePackageSource("Local");

		selecting.SelectedPackageSource = source;

		Assert.Same(source, other.SelectedPackageSource);
		Assert.Contains(nameof(PackagesViewModel.SelectedPackageSource), changed);
		Assert.True(other.IsReadingPackages);
		Assert.Equal(2, tasks.Started);
		other.SelectedPackageSource = source; // what the box of the other list may answer
		Assert.Equal(2, tasks.Started);
		lists.Dispose();
	}

	[Fact]
	public void AProjectThatWasChangedOutsideIsReadAgain()
	{
		MessageBus.Send(this, new ProjectReloadedMessageEventArgs(DispatchProxy.Create<IProject, Silent>(), 1));
		Assert.True(lists.InstalledPackagesViewModel.IsReadingPackages);
		Assert.True(lists.UpdatedPackagesViewModel.IsReadingPackages);
		Assert.Equal(2, tasks.Started);

		lists.Dispose(); // the dialog is closed
		MessageBus.Send(this, new ProjectReloadedMessageEventArgs(DispatchProxy.Create<IProject, Silent>(), 2));
		Assert.Equal(2, tasks.Started);
	}
}
