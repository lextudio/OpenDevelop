using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.Core.Presentation;
using ICSharpCode.GitHubAddIn.Services;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;

namespace ICSharpCode.GitHubAddIn.Views;

/// <summary>The repositories of the user, one of which is copied and opened, or another one by its address.</summary>
sealed partial class OpenRepositoryWindow : Window
{
	/// <summary>In it, each owner has a folder with their repositories, so forks of the same name do not meet.</summary>
	const string RootProperty = "GitHub.CloneFolder";

	internal static OpenRepositoryWindow? Current { get; private set; }

	readonly GitHubAccount account = GitHubAccount.Current;
	readonly CancellationTokenSource closing = new();
	readonly string allOwners = Texts.Get("AllOwners");
	List<RepositoryRow> rows = [];
	CancellationTokenSource? cloning;
	bool isLoading, isFilling;
	string? loadedFor, branchesOf, problem, result;

	OpenRepositoryWindow()
	{
		InitializeComponent();
		Owner = SignInWindow.OwnerOf();
		ownerBox.Items.Add(allOwners);
		ownerBox.SelectedIndex = 0;
		account.Changed += OnAccountChanged;
		Loaded += (_, _) => {
			(account.Account != null ? searchBox : addressBox).Focus();
			OnAccountChanged(null, EventArgs.Empty);
		};
		Closed += (_, _) => {
			account.Changed -= OnAccountChanged;
			closing.Cancel();
			cloning?.Cancel();
		};
		Update();
	}

	static string Root {
		get => SD.PropertyService.Get(RootProperty, "") is { Length: > 0 } root ? root : ProjectAndSolutionOptions.DefaultProjectCreationPath;
		set => SD.PropertyService.Set(RootProperty, value);
	}

	static string FolderOf(string owner, string name) => Path.Combine(Root, owner, name);

	/// <summary>Shows the dialog and opens what the user has chosen.</summary>
	public static void Ask()
	{
		if (Current != null)
			return;
		string? folder;
		try {
			Current = new OpenRepositoryWindow();
			Current.ShowDialog();
			folder = Current.result;
		} finally {
			Current = null;
		}
		if (folder != null)
			OpenAsync(folder).FireAndForget();
	}

	static async Task OpenAsync(string folder)
	{
		if (!await RepositoryFolder.OpenAsync(folder))
			SD.MessageService.ShowMessage(Texts.Get("NothingToOpen", folder));
	}

	// ---- The list

	void OnAccountChanged(object? sender, EventArgs e)
	{
		accountPanel.Children.Clear();
		if (account.Account is { } user) {
			accountPanel.Children.Add(new AvatarView(20));
			accountPanel.Children.Add(new TextBlock { Text = user.DisplayName, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
		}
		if (account.Account?.Login != loadedFor && IsLoaded)
			LoadAsync().FireAndForget();
		Update();
	}

	async Task LoadAsync()
	{
		string? login = loadedFor = account.Account?.Login;
		SetRows([]);
		problem = null;
		isLoading = login != null;
		Update();
		if (login == null)
			return;
		try {
			var repositories = await account.Api.GetRepositoriesAsync(login, closing.Token);
			if (login == loadedFor)
				SetRows(repositories.Select(repository => new RepositoryRow(repository, FolderOf(repository.Owner.Login, repository.Name))).ToList());
		} catch (GitHubException ex) {
			if (login == loadedFor)
				problem = ex.Message;
		} catch (OperationCanceledException) {
			return;
		}
		if (login == loadedFor)
			isLoading = false;
		Update();
	}

	void SetRows(List<RepositoryRow> value)
	{
		rows = value;
		string chosen = ownerBox.SelectedItem as string ?? allOwners;
		isFilling = true;
		ownerBox.Items.Clear();
		ownerBox.Items.Add(allOwners);
		foreach (string owner in rows.Select(row => row.Owner).Distinct(StringComparer.OrdinalIgnoreCase)
			.OrderBy(owner => owner != account.Account?.Login).ThenBy(owner => owner, StringComparer.OrdinalIgnoreCase))
			ownerBox.Items.Add(owner);
		ownerBox.SelectedItem = ownerBox.Items.Contains(chosen) ? chosen : allOwners;
		isFilling = false;
		Filter();
	}

	void Filter()
	{
		string? owner = ownerBox.SelectedItem as string;
		string[] words = searchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		var selected = list.SelectedItem;
		var found = rows.Where(row => (owner == null || owner == allOwners || row.Owner == owner) && words.All(row.Contains)).ToList();
		list.ItemsSource = found;
		if (selected != null && found.Contains(selected))
			list.SelectedItem = selected;
	}

	void FilterChanged(object sender, RoutedEventArgs e)
	{
		if (isFilling || !IsInitialized)
			return;
		Filter();
		Update();
	}

	void RowSelected(object sender, SelectionChangedEventArgs e)
	{
		if (list.SelectedItem is RepositoryRow row)
			addressBox.Text = row.Repository.FullName;
		Update();
	}

	void RowOpened(object sender, MouseButtonEventArgs e)
	{
		// Not for the header or the scroll bar.
		if (acceptButton.IsEnabled && e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(list, source) is ListViewItem)
			Accept();
	}

	// ---- What is chosen

	RepositoryAddress? Address => RepositoryAddress.Parse(addressBox.Text);

	Repository? KnownRepository => Address is { } address ? rows.FirstOrDefault(row => row.Repository.FullName.Equals(address.FullName, StringComparison.OrdinalIgnoreCase))?.Repository : null;

	void AddressChanged(object sender, TextChangedEventArgs e)
	{
		problem = null;
		var address = Address;
		if (list.SelectedItem is RepositoryRow row && !row.Repository.FullName.Equals(address?.FullName, StringComparison.OrdinalIgnoreCase))
			list.SelectedItem = null;
		if (address?.FullName != branchesOf) {
			branchBox.Items.Clear();
			branchesOf = null;
		}
		branchBox.Text = address?.Branch ?? KnownRepository?.DefaultBranch ?? "";
		folderBox.Text = address != null ? FolderOf(address.Owner, address.Name) : "";
		Update();
	}

	void FolderChanged(object sender, TextChangedEventArgs e) => Update();

	void BranchesOpened(object? sender, EventArgs e)
	{
		if (Address is { } address && address.FullName != branchesOf)
			LoadBranchesAsync(address).FireAndForget();
	}

	async Task LoadBranchesAsync(RepositoryAddress address)
	{
		branchesOf = address.FullName;
		try {
			var branches = await account.Api.GetBranchesAsync(address.Owner, address.Name, closing.Token);
			if (branchesOf != address.FullName)
				return;
			string text = branchBox.Text;
			branchBox.Items.Clear();
			foreach (string branch in branches)
				branchBox.Items.Add(branch);
			branchBox.Text = text;
		} catch (GitHubException ex) {
			if (branchesOf != address.FullName)
				return;
			branchesOf = null;
			problem = ex.Message;
			Update();
		} catch (OperationCanceledException) {
			// The window is closed.
		}
	}

	bool IsHere => Address != null && Path.IsPathFullyQualified(folderBox.Text) && CloneRun.IsRepository(folderBox.Text);

	void Update()
	{
		bool isBusy = cloning != null, isHere = IsHere, isSignedIn = account.Account != null;
		toolStrip.IsEnabled = fields.IsEnabled = list.IsEnabled = !isBusy;
		refreshButton.IsEnabled = isSignedIn && !isLoading;
		pageButton.IsEnabled = Address != null;
		branchBox.IsEnabled = !isHere;
		acceptButton.Content = Texts.Get(isHere ? "Open" : "Clone");
		acceptButton.IsEnabled = !isBusy && Address != null && Path.IsPathFullyQualified(folderBox.Text);
		searchHint.Visibility = searchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
		addressHint.Visibility = addressBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
		progressBar.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
		if (!isBusy) {
			statusText.Text = problem ?? (isHere ? Texts.Get("AlreadyHere") : "");
			statusText.SetResourceReference(TextBlock.ForegroundProperty, problem != null ? "Foreground" : "MutedForeground");
		}

		emptyPanel.Visibility = isSignedIn && list.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
		emptyText.Text = isLoading ? Texts.Get("Loading") : rows.Count > 0 ? Texts.Get("NoMatch") : problem == null ? Texts.Get("NoRepositories") : "";
		loadingBar.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
		list.Visibility = isSignedIn ? Visibility.Visible : Visibility.Collapsed;
		signedOutPanel.Visibility = isSignedIn ? Visibility.Collapsed : Visibility.Visible;
		ownerBox.IsEnabled = searchBox.IsEnabled = isSignedIn;
		signInButton.IsEnabled = !account.IsSigningIn;
	}

	// ---- The buttons

	void RefreshClick(object sender, RoutedEventArgs e) => LoadAsync().FireAndForget();

	void PageClick(object sender, RoutedEventArgs e)
	{
		if (Address is { } address)
			GitHubAccount.OpenPage(address.CloneAddress);
	}

	void AccessClick(object sender, RoutedEventArgs e) => GitHubAccount.OpenPage(account.SignInService.AccessAddress);

	void SignInClick(object sender, RoutedEventArgs e) => account.SignInAsync().FireAndForget();

	void BrowseClick(object sender, RoutedEventArgs e)
	{
		if (SD.FileService.BrowseForFolder(Texts.Get("Folder.Browse"), Root) is not { Length: > 0 } root)
			return;
		Root = root;
		if (Address is { } address)
			folderBox.Text = FolderOf(address.Owner, address.Name);
		foreach (var row in rows)
			row.Folder = FolderOf(row.Repository.Owner.Login, row.Name);
	}

	void AcceptClick(object sender, RoutedEventArgs e) => Accept();

	void CancelClick(object sender, RoutedEventArgs e)
	{
		if (cloning == null)
			Close();
		else
			cloning.Cancel();
	}

	protected override void OnClosing(CancelEventArgs e)
	{
		base.OnClosing(e);
		// While git runs, Cancel ends only that.
		if (cloning != null && result == null) {
			cloning.Cancel();
			e.Cancel = true;
		}
	}

	internal void Accept()
	{
		if (IsHere)
			Finish(folderBox.Text);
		else
			CloneAsync().FireAndForget();
	}

	void Finish(string folder)
	{
		result = folder;
		Close();
	}

	async Task CloneAsync()
	{
		if (Address is not { } address || cloning != null)
			return;
		string branch = branchBox.Text.Trim(), folder = folderBox.Text.Trim();
		address = address with { Branch = branch.Length > 0 && branch != KnownRepository?.DefaultBranch && !branch.StartsWith('-') ? branch : null };
		cloning = new CancellationTokenSource();
		problem = null;
		progressBar.IsIndeterminate = true;
		progressBar.Value = 0;
		statusText.Text = Texts.Get("Cloning", address.FullName);
		Update();
		try {
			string git = GitStatusService.FindGit() ?? throw new GitHubException(Texts.Get("NoGit"));
			string? token = account.SignInService.ServesGit || account.Account == null ? null : await account.SignInService.GetTokenAsync(cloning.Token);
			await CloneRun.RunAsync(ChildProcessStarter.Current, git, address, folder, token, ShowProgress, cloning.Token);
			Finish(folder);
			return;
		} catch (OperationCanceledException) {
			// The user knows.
		} catch (InvalidOperationException ex) {
			problem = ex.Message;
		} finally {
			cloning.Dispose();
			cloning = null;
		}
		Update();
	}

	void ShowProgress(CloneProgress progress) => Dispatcher.BeginInvoke(() => {
		if (cloning == null)
			return;
		progressBar.IsIndeterminate = false;
		progressBar.Value = progress.Share;
		statusText.Text = $"{progress.Text} {progress.Share:P0}";
	});

	/// <summary>For the tests.</summary>
	internal object Describe() => new {
		isLoading, isCloning = cloning != null, status = statusText.Text, empty = emptyPanel.IsVisible ? emptyText.Text : "", isComparing = signedOutPanel.IsVisible, accept = acceptButton.Content as string, canAccept = acceptButton.IsEnabled,
		address = addressBox.Text, branch = branchBox.Text, folder = folderBox.Text, owners = ownerBox.Items.OfType<string>().ToArray(),
		rows = list.Items.OfType<RepositoryRow>().Select(row => new { name = row.Repository.FullName, isPrivate = row.Repository.Private, isHere = row.IsHere }).ToArray(),
	};

	internal void Choose(string search, string address)
	{
		searchBox.Text = search;
		if (address.Length > 0)
			addressBox.Text = address;
	}

	/// <summary>A row of the list.</summary>
	sealed class RepositoryRow(Repository repository, string folder) : INotifyPropertyChanged
	{
		static readonly ImageSource open = PresentationResourceService.GetBitmapSource("KnownMonikers.Repository"), locked = PresentationResourceService.GetBitmapSource("KnownMonikers.Lock"),
			here = PresentationResourceService.GetBitmapSource("KnownMonikers.StatusOK");
		string folder = folder;
		bool isHere = CloneRun.IsRepository(folder);

		public event PropertyChangedEventHandler? PropertyChanged;

		public Repository Repository => repository;
		public string Name => repository.Name;
		public string Owner => repository.Owner.Login;
		public string Updated => repository.PushedAt?.LocalDateTime.ToShortDateString() ?? "";
		public string Description => repository.Description?.ReplaceLineEndings(" ") ?? "";
		public ImageSource Icon => repository.Private ? locked : open;
		public bool IsHere => isHere;
		public ImageSource? HereIcon => isHere ? here : null;
		public string? HereText => isHere ? folder : null;

		public string Folder {
			set {
				folder = value;
				isHere = CloneRun.IsRepository(value);
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
			}
		}

		public bool Contains(string word) => repository.FullName.Contains(word, StringComparison.OrdinalIgnoreCase) || Description.Contains(word, StringComparison.OrdinalIgnoreCase)
			|| repository.Language?.Equals(word, StringComparison.OrdinalIgnoreCase) == true;
	}
}
