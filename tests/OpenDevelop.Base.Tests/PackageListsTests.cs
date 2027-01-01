using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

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
	readonly FakePackageManagementSolution solution = new() { UsesPackageReferences = true };
	readonly PackagesViewModels lists;

	public PackageListsTests()
	{
		Assert.True(SpinWait.SpinUntil(() => !PackageOperationGate.IsBusy, TimeSpan.FromSeconds(10)));
		lists = new PackagesViewModels(solution, sources,
			DispatchProxy.Create<IThreadSafePackageManagementEvents, Silent>(), DispatchProxy.Create<IPackageActionRunner, Silent>(), tasks);
	}

	/// <summary>Counts the lists that are read, and reads none unless told to.</summary>
	sealed class Tasks : ITaskFactory
	{
		public int Started;
		public bool Run;
		public ITask<TResult> CreateTask<TResult>(Func<TResult> function, Action<ITask<TResult>> continueWith) => new Counted<TResult>(this, function, continueWith);

		sealed class Counted<TResult>(Tasks tasks, Func<TResult> function, Action<ITask<TResult>> continueWith) : ITask<TResult>
		{
			public void Start()
			{
				tasks.Started++;
				if (!tasks.Run)
					return;
				Result = function();
				continueWith(this);
			}

			public void Cancel() { }
			public TResult Result { get => field ?? throw new NotSupportedException(); private set; }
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

	/// <summary>After an update that failed the list is read again: the package that was looked at stays selected.</summary>
	[UIFact]
	public void TheSelectedPackageStaysWhenTheListIsReadAgain()
	{
		var installed = lists.InstalledPackagesViewModel;
		foreach (string id in new[] { "Alpha", "Beta", "Gamma" })
			solution.AddPackageToActiveProjectLocalRepository(id);
		var box = new ListBox { DataContext = installed };
		box.SetBinding(ItemsControl.ItemsSourceProperty, nameof(PackagesViewModel.PackageViewModels));
		box.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, new Binding(nameof(PackagesViewModel.SelectedPackage)) { Mode = BindingMode.TwoWay });
		string? Selected() => (box.SelectedItem as PackageViewModel)?.Id;

		tasks.Run = true;
		installed.ReadPackages();
		Assert.Equal("Alpha", Selected());

		box.SelectedItem = installed.PackageViewModels[1];
		tasks.Run = false;
		installed.ReadPackages(); // a second reading begins before the first one ends
		Assert.Null(box.SelectedItem);
		tasks.Run = true;
		installed.ReadPackages();
		Assert.Equal("Beta", Selected());
		Assert.Contains(box.SelectedItem, installed.PackageViewModels);

		solution.FakeActiveProject.FakePackages.RemoveAll(package => package.Id == "Beta"); // was removed
		installed.ReadPackages();
		Assert.Equal("Alpha", Selected());
		lists.Dispose();
	}

	/// <summary>Black icons cannot be seen on the dark theme; our own picture for a package without an icon follows the theme.</summary>
	[Fact]
	public void TheIconOfAPackageHasThePlateOfTheTheme()
		=> WpfTestChild.Run("-method", "*PackageListsChildTests.IconPlate_Child");

	/// <summary>The computed smallest width of the dialog.</summary>
	[Fact]
	public void TheTabsStandInOneRow()
		=> WpfTestChild.Run("-method", "*PackageListsChildTests.TabRow_Child");

	[Fact]
	public void TheIdOfAPackageEndsInAnEllipsisWhereItIsCut()
		=> WpfTestChild.Run("-method", "*PackageListsChildTests.IdRow_Child");

	[Fact]
	public void AnErrorIsGoneOnAnotherTab()
	{
		// Its constructor reads the packages of the open solution, for which there are no services here.
		var dialog = (ManagePackagesViewModel)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ManagePackagesViewModel));
		dialog.Message = "No such package";
		dialog.HasError = true;
		Assert.Equal("No such package", dialog.StatusText);

		dialog.TabChanged();

		Assert.False(dialog.HasError);
		Assert.Equal("", dialog.StatusText);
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

/// <summary>Layout, each time in a process of its own: WPF keeps styles that belong to the thread which used them first.</summary>
public sealed class PackageListsChildTests
{
	static void SkipOutsideTheChild()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by PackageListsTests in a fresh process.");
	}

	[UITheory]
	[InlineData("https://example.org/icon.png", true)]
	[InlineData(null, false)]
	public void IconPlate_Child(string? icon, bool hasPlate)
	{
		SkipOutsideTheChild();
		AddInTestSupport.InitializeServices();
		try {
			var plate = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Red);
			var row = new ContentPresenter {
				ContentTemplate = (DataTemplate)new PackagesView().Resources["PackageListBoxItemTemplate"],
				Content = new { IconUrl = icon == null ? null : new Uri(icon), Name = "A.Package.With.A.Long.Name" },
			};
			row.Resources["PackageIconPlate"] = plate;
			row.ApplyTemplate();
			row.Measure(new Size(300, 60));

			var border = Assert.IsType<Border>(row.ContentTemplate.FindName("iconPlate", row));
			Assert.Equal(hasPlate ? plate : null, border.Background);

			// The whole name is in the tool tip when the row is too narrow for it.
			var name = ((Grid)border.Parent).Children.OfType<StackPanel>().First().Children.OfType<TextBlock>().First();
			Assert.Equal(("A.Package.With.A.Long.Name", "A.Package.With.A.Long.Name", TextTrimming.CharacterEllipsis), (name.Text, name.ToolTip, name.TextTrimming));
		} finally {
			ICSharpCode.SharpDevelop.SD.TearDownForUnitTests();
		}
	}

	[UITheory]
	[InlineData(true)]
	[InlineData(false)]
	public void IdRow_Child(bool hasPage)
	{
		SkipOutsideTheChild();
		AddInTestSupport.InitializeServices();
		try {
			const string id = "A.Package.With.A.Long.Name.That.Does.Not.Fit.Into.The.Details";
			var details = new ContentPresenter {
				ContentTemplate = (DataTemplate)new PackagesView().Resources["PackageTemplate"],
				Content = new { Id = id, HasGalleryUrl = hasPage, HasNoGalleryUrl = !hasPage, GalleryUrl = new Uri("https://example.org/") },
			};
			details.Measure(new Size(200, 400));
			details.Arrange(new Rect(0, 0, 200, 400));
			details.UpdateLayout();

			var rows = (StackPanel)((ScrollViewer)System.Windows.Media.VisualTreeHelper.GetChild(details, 0)).Content;
			var row = rows.Children.OfType<DockPanel>().Single();
			var text = Assert.Single(row.Children.OfType<TextBlock>().Skip(1), block => block.Visibility == Visibility.Visible);
			Assert.Equal((id, TextTrimming.CharacterEllipsis), (text.ToolTip, text.TextTrimming));
			if (hasPage)
				Assert.Equal(id, Assert.IsType<System.Windows.Documents.Run>(Assert.IsType<System.Windows.Documents.Hyperlink>(text.Inlines.FirstInline).Inlines.FirstInline).Text);
			else
				Assert.Equal(id, text.Text);
			// Only text that is given less room than it needs is cut by the ellipsis, not by the edge of the row.
			Assert.InRange(text.TranslatePoint(new Point(text.ActualWidth, 0), row).X, 50, row.ActualWidth + 0.5);
		} finally {
			ICSharpCode.SharpDevelop.SD.TearDownForUnitTests();
		}
	}

	[UITheory]
	[InlineData("Available|Installed|Updates|Recent|Dependencies|Consolidate|Central packages")]
	[InlineData("Kullanılabilir|Yüklü|Güncelleştirmeler|Son kullanılanlar|Bağımlılıklar|Birleştir|Merkezi paketler")]
	public void TabRow_Child(string headers)
	{
		SkipOutsideTheChild();
		var tabs = new TabControl();
		foreach (string header in headers.Split('|'))
			tabs.Items.Add(new TabItem { Header = header });

		double width = ManagePackagesView.WidthOfTabRow(tabs);

		Assert.Equal(1, RowsAt(width + 4)); // with the borders of the control
		Assert.Equal(2, RowsAt(width * 0.8));

		int RowsAt(double available)
		{
			tabs.Measure(new Size(available, 300));
			tabs.Arrange(new Rect(0, 0, available, 300));
			tabs.UpdateLayout();
			return tabs.Items.Cast<TabItem>().Select(tab => Math.Round(tab.TranslatePoint(new Point(0, tab.ActualHeight), tabs).Y / 8)).Distinct().Count();
		}
	}
}
