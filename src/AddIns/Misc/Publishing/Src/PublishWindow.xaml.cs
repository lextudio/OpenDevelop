#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Publishing;
using ICSharpCode.SharpDevelop.Project.Sdk;
using Microsoft.Win32;
using Xceed.Wpf.Toolkit.Core;

namespace ICSharpCode.Publishing
{
	/// <summary>Leads from a project to what others can install. The pages in the middle are made from the fields of the chosen format.</summary>
	public sealed partial class PublishWindow : Window
	{
		// The user's last choices, in the user's own settings of the project
		const string Settings = "Publish.";

		readonly MSBuildBasedProject? project;
		readonly CancellationTokenSource closing = new();
		readonly List<FieldRow> rows = new();
		PublishFormat? format;
		string? result;
		bool isPreparing;

		/// <param name="project">Null only in a test, which looks at the pages.</param>
		internal PublishWindow(MSBuildBasedProject? project, IReadOnlyList<PublishFormat> formats)
		{
			this.project = project;
			InitializeComponent();
			Title = Text("Title") + (project == null ? "" : " - " + project.Name);
			folderBox.Text = Remembered("Folder", project == null ? "" : Path.Combine(project.Directory, "bin", "Publish"));
			string last = Remembered("Format", "");
			var possible = formats.Where(one => one.Problem == null).ToList();
			var chosen = possible.FirstOrDefault(one => one.Id == last) ?? possible.FirstOrDefault();
			// First what can be made here
			foreach (var one in formats.OrderBy(one => one.Problem != null)) {
				var button = new RadioButton { GroupName = "Format", IsEnabled = one.Problem == null, Margin = new Thickness(0, 0, 0, 4), Content = StringParser.Parse(one.Title) };
				button.Checked += (_, _) => Choose(one);
				formatPanel.Children.Add(button);
				formatPanel.Children.Add(new TextBlock { Style = (Style)Resources["Hint"], Margin = new Thickness(22, 0, 0, 8), Text = StringParser.Parse(one.Problem ?? ""), Visibility = one.Problem == null ? Visibility.Collapsed : Visibility.Visible });
				button.IsChecked = one == chosen;
			}
			wizard.CurrentPage = formatPage;
			Closed += (_, _) => closing.Cancel();
		}

		static string Text(string name) => StringParser.Parse("${res:Publishing." + name + "}");

		string Remembered(string name, string otherwise) => project == null ? otherwise : project.Preferences.Get(Settings + name, otherwise);

		// The format

		void Choose(PublishFormat chosen)
		{
			format = chosen;
			rows.Clear();
			projectPanel.Children.Clear();
			optionsPanel.Children.Clear();
			foreach (var field in chosen.CreateFields()) {
				string value = field.Property == null && field.Kind != PublishFieldKind.Secret ? Remembered(chosen.Id + "." + field.Name, field.Value) : field.Value;
				var row = new FieldRow(this, field, value, Update);
				rows.Add(row);
				(field.Property == null ? optionsPanel : projectPanel).Children.Add(row.Panel);
			}
			customizePanel.Visibility = chosen.CanCustomize ? Visibility.Visible : Visibility.Collapsed;
			bool hasProjectPage = projectPanel.Children.Count > 0;
			formatPage.NextPage = hasProjectPage ? projectPage : optionsPage;
			formatPage.CanSelectNextPage = true;
			projectPage.PreviousPage = formatPage;
			projectPage.NextPage = optionsPage;
			optionsPage.PreviousPage = hasProjectPage ? projectPage : formatPage;
			optionsPage.NextPage = runPage;
			runPage.PreviousPage = optionsPage;
			Update();
		}

		PublishValues Values => new(rows.ToDictionary(row => row.Field.Name, row => row.Value));

		void Update()
		{
			if (rows.Count > 0 && rows.Any(row => row.Panel.Parent == null))
				return;
			var values = Values;
			foreach (var row in rows)
				row.Panel.Visibility = row.Field.IsUsed?.Invoke(values) == false ? Visibility.Collapsed : Visibility.Visible;
			Show(projectPage, projectProblem, FindProblem(true));
			string folder = folderBox.Text.Trim();
			Show(optionsPage, optionsProblem, FindProblem(false) ?? (folder.Length > 0 && Path.IsPathRooted(folder) ? null : Text("Error.NoFolder")));

			static void Show(Xceed.Wpf.Toolkit.WizardPage page, TextBlock text, string? problem)
			{
				text.Text = problem ?? "";
				page.CanSelectNextPage = problem == null;
			}
		}

		string? FindProblem(bool ofProject) => rows.Where(row => row.Field.Property != null == ofProject && row.Panel.Visibility == Visibility.Visible).Select(row => row.FindProblem()).FirstOrDefault(problem => problem != null);

		void FolderChanged(object sender, TextChangedEventArgs e) => Update();

		void BrowseFolder(object sender, RoutedEventArgs e)
		{
			if (SD.FileService.BrowseForFolder(Text("Folder"), folderBox.Text.Trim()) is { Length: > 0 } folder)
				folderBox.Text = folder;
		}

		void Customize(object sender, RoutedEventArgs e)
		{
			try {
				// What was entered here is not lost with the window
				Save();
				var files = format!.CreateCustomFiles();
				Close();
				foreach (string file in files)
					SD.FileService.OpenFile(FileName.Create(file));
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PublishException) {
				SD.MessageService.ShowError(ex.Message);
			}
		}

		void OnNext(object sender, CancelRoutedEventArgs e)
		{
			if (wizard.CurrentPage != optionsPage)
				return;
			// The next page comes when the format has all it needs
			e.Cancel = true;
			if (!isPreparing)
				PrepareAsync().FireAndForget();
		}

		async Task PrepareAsync()
		{
			isPreparing = true;
			try {
				if (await format!.PrepareAsync(this, Values, closing.Token) && !closing.IsCancellationRequested)
					wizard.CurrentPage = runPage;
			} catch (OperationCanceledException) {
			} catch (PublishException ex) {
				optionsProblem.Text = ex.Message;
			} finally {
				isPreparing = false;
			}
		}

		// The run

		void OnPageChanged(object sender, RoutedEventArgs e)
		{
			if (wizard.CurrentPage == runPage && project != null)
				RunAsync().FireAndForget();
		}

		/// <summary>The answers about the application into the project file, the user's own into the user's settings.</summary>
		void Save()
		{
			bool isChanged = false;
			foreach (var row in rows) {
				if (row.Field.Property is { } property) {
					if (row.FindProblem() != null || project!.GetEvaluatedProperty(property) == row.Value)
						continue;
					project.SetProperty(null, null, property, row.Value, PropertyStorageLocations.Base, true);
					isChanged = true;
				} else if (row.Field.Kind != PublishFieldKind.Secret) {
					project!.Preferences.Set(Settings + format!.Id + "." + row.Field.Name, row.Value);
				}
			}
			if (isChanged)
				project!.Save();
			project!.Preferences.Set(Settings + "Format", format!.Id);
			project.Preferences.Set(Settings + "Folder", folderBox.Text.Trim());
		}

		async Task RunAsync()
		{
			runSteps.Reset();
			result = null;
			runResult.Visibility = showButton.Visibility = commandPanel.Visibility = Visibility.Collapsed;
			runPage.CanFinish = runPage.CanSelectPreviousPage = false;
			IProgress<string> report = new Progress<string>(runSteps.Begin);
			IProgress<(string Detail, int Done, int Total)> progress = new Progress<(string Detail, int Done, int Total)>(now => runSteps.Report(now.Detail, now.Done, now.Total));
			DirectoryInfo? work = null;
			try {
				Save();
				ICSharpCode.SharpDevelop.Commands.SaveAllFiles.SaveAll();
				string folder = Directory.CreateDirectory(folderBox.Text.Trim()).FullName;
				work = Directory.CreateTempSubdirectory("opendevelop-publish-");
				var run = new PublishRun(project!.FileName, Values, folder, work.FullName, report.Report, (arguments, environment) => SD.MainThread.InvokeAsync(() => RunDotNetAsync(arguments, environment)).Unwrap(), (detail, done, total) => progress.Report((detail, done, total)));
				var results = await Task.Run(() => format!.PublishAsync(run, closing.Token));
				result = results[0];
				runResult.Text = string.Format(Text("Run.Done"), string.Join("\n", results));
				showButton.Visibility = Visibility.Visible;
				runPage.CanFinish = true;
			} catch (OperationCanceledException) {
				return;
			} catch (Exception ex) when (ex is PublishException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
				// A stopped dotnet has failed, too
				if (closing.IsCancellationRequested)
					return;
				runResult.Text = ex.Message;
			} finally {
				runPage.CanSelectPreviousPage = true;
				if (work != null)
					_ = Task.Run(() => DeleteAsync(work));
			}
			runResult.Visibility = Visibility.Visible;
			runSteps.End(result != null);
		}

		/// <summary>A stopped build may hold its files a moment longer than it runs.</summary>
		static async Task DeleteAsync(DirectoryInfo folder)
		{
			for (int attempt = 1; ; attempt++) {
				try {
					folder.Refresh();
					if (folder.Exists)
						folder.Delete(true);
					return;
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
					if (attempt == 10) {
						LoggingService.Warn("The published files stay in " + folder.FullName + ": " + ex.Message);
						return;
					}
				}
				await Task.Delay(1000).ConfigureAwait(false);
			}
		}

		/// <summary>With the SDK that builds the project; the command and what it prints are in the Output pad.</summary>
		async Task<int> RunDotNetAsync(IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment)
		{
			closing.Token.ThrowIfCancellationRequested();
			// It would write the same files in obj
			if (SD.GetService<IWorkspaceRestoreService>() is { } restore)
				await restore.WaitBeforeBuildAsync(closing.Token);
			var choice = DotNetSdkService.ResolveSdkForProject(project!) ?? throw new PublishException(Text("Error.NoSdk"));
			using var runner = new ProcessRunner { WorkingDirectory = project!.Directory };
			// Like a build: without the IDE's settings for its own MSBuild. They turn off the workloads, which browser, Android and iOS need
			foreach (string name in new[] { "DOTNET_ROOT(x86)", "DOTNET_MULTILEVEL_LOOKUP", "MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBuildExtensionsPath32", "MSBuildExtensionsPath64",
				"MSBuildToolsPath", "MSBuildToolsVersion", "MSBuildEnableWorkloadResolver", "MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET", "MSBUILD_NUGET_PATH", "MSBUILD_EXE_PATH" })
				runner.EnvironmentVariables.Remove(name);
			runner.EnvironmentVariables["DOTNET_ROOT"] = choice.Sdk.RootPath;
			runner.EnvironmentVariables["DOTNET_HOST_PATH"] = choice.Sdk.DotnetExecutablePath;
			// The same Android SDK as for builds
			AndroidSdkLocator.AddTo(runner.EnvironmentVariables);
			foreach (var variable in environment ?? new Dictionary<string, string>())
				runner.EnvironmentVariables[variable.Key] = variable.Value;
			string executable;
			IReadOnlyList<string> programArguments;
			try {
				(executable, programArguments) = VisualStudioBuildTools.GetProgram(choice, arguments, runner.EnvironmentVariables);
			} catch (InvalidOperationException ex) {
				throw new PublishException(ex.Message);
			}
			// For the user's own script; the folder is only of this run
			commandBox.Text = (executable == choice.Sdk.DotnetExecutablePath ? "dotnet" : Quote(executable)) + " "
				+ string.Join(" ", programArguments.Where(argument => !argument.StartsWith("-p:PublishDir=", StringComparison.Ordinal)).Select(Quote));
			commandPanel.Visibility = Visibility.Visible;
			// Starts before it returns its task, so that there is something to stop
			var running = runner.RunInOutputPadAsync(TaskService.BuildMessageViewCategory, executable, programArguments.ToArray());
			using var stop = closing.Token.Register(() => {
				try {
					runner.Kill();
				} catch (InvalidOperationException) {
					// It has just ended
				}
			});
			return await running;
		}

		static string Quote(string argument) => argument.Any(c => char.IsWhiteSpace(c) || "&|<>;()'$".Contains(c)) ? "\"" + argument + "\"" : argument;

		void ShowResult(object sender, RoutedEventArgs e)
		{
			try {
				ShellOpener.Current.ShowInFolder(result!);
			} catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) {
				SD.MessageService.ShowError(ex.Message);
			}
		}

		/// <summary>One question on a page.</summary>
		sealed class FieldRow
		{
			readonly Control input;

			public PublishField Field { get; }

			public StackPanel Panel { get; } = new() { Margin = new Thickness(0, 0, 0, 10) };

			public FieldRow(Window owner, PublishField field, string value, Action changed)
			{
				Field = field;
				string label = StringParser.Parse(field.Label);
				switch (field.Kind) {
					case PublishFieldKind.Choice:
						var box = new ComboBox { DisplayMemberPath = nameof(PublishChoice.Text) };
						input = box;
						ReadChoices(value);
						box.SelectionChanged += (_, _) => changed();
						break;
					case PublishFieldKind.Flag:
						var flag = new CheckBox { Content = label, IsChecked = value == "true" };
						flag.Click += (_, _) => changed();
						input = flag;
						break;
					case PublishFieldKind.Secret:
						var secret = new PasswordBox { MinHeight = 24, VerticalContentAlignment = VerticalAlignment.Center };
						secret.PasswordChanged += (_, _) => changed();
						input = secret;
						break;
					default:
						var text = new TextBox { Text = value, MinHeight = 24, VerticalContentAlignment = VerticalAlignment.Center };
						text.TextChanged += (_, _) => changed();
						input = text;
						break;
				}
				AutomationProperties.SetName(input, label);
				if (field.Kind != PublishFieldKind.Flag)
					Panel.Children.Add(new Label { Padding = new Thickness(0, 0, 0, 3), Target = input, Content = label });
				var line = new DockPanel();
				if (field.Action is { } action) {
					AddButton(action.Icon, StringParser.Parse(action.Text), () => {
						string? answer = action.Run(owner);
						if (Field.Kind == PublishFieldKind.Choice)
							ReadChoices(answer ?? Value);
						else if (answer != null && input is TextBox target)
							target.Text = answer;
					});
				} else if (field.Kind == PublishFieldKind.File) {
					AddButton("Icons.16x16.OpenFolder", Text("Browse"), () => {
						var dialog = new OpenFileDialog { Filter = StringParser.Parse(field.FileFilter ?? "(*.*)|*.*") };
						if (dialog.ShowDialog(owner) == true)
							((TextBox)input).Text = dialog.FileName;
					});
				}
				line.Children.Add(input);
				Panel.Children.Add(line);
				if (field.Hint != null) {
					var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Text = StringParser.Parse(field.Hint) };
					hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedForeground");
					Panel.Children.Add(hint);
				}

				void AddButton(string icon, string tip, Action click)
				{
					var button = new Button { Padding = new Thickness(3), Margin = new Thickness(6, 0, 0, 0), ToolTip = tip, Content = new Image { Source = PresentationResourceService.GetBitmapSource(icon), Width = 16, Height = 16 } };
					button.SetResourceReference(StyleProperty, ToolBar.ButtonStyleKey);
					AutomationProperties.SetName(button, tip);
					button.Click += (_, _) => click();
					DockPanel.SetDock(button, Dock.Right);
					line.Children.Add(button);
				}
			}

			void ReadChoices(string value)
			{
				var box = (ComboBox)input;
				var choices = (Field.Choices?.Invoke() ?? Array.Empty<PublishChoice>()).Select(choice => choice with { Text = StringParser.Parse(choice.Text) }).ToList();
				box.ItemsSource = choices;
				box.SelectedItem = choices.FirstOrDefault(choice => choice.Value == value) ?? choices.FirstOrDefault(choice => choice.Value == Field.Value) ?? choices.FirstOrDefault();
			}

			public string Value => input switch {
				ComboBox box => (box.SelectedItem as PublishChoice)?.Value ?? "",
				CheckBox flag => flag.IsChecked == true ? "true" : "",
				PasswordBox secret => secret.Password,
				TextBox text => text.Text.Trim(),
				_ => "",
			};

			public string? FindProblem() =>
				Field.Kind == PublishFieldKind.File && Value.Length > 0 && !File.Exists(Value) ? string.Format(Text("Error.NoFile"), Value)
				: Field.Check?.Invoke(Value) is { } problem ? StringParser.Parse(problem) : null;
		}
	}
}
