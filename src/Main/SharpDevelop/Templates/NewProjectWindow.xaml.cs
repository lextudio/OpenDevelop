#nullable enable
using System;
using ICSharpCode.Core;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using ICSharpCode.SharpDevelop.Project.Sdk;
using ICSharpCode.SharpDevelop.Templates;
using ICSharpCode.SharpDevelop.Services;

namespace ICSharpCode.SharpDevelop.Templates
{
    [CLSCompliant(false)]
    public sealed partial class NewProjectWindow : Window
    {
        readonly TemplateDiscoveryService _service;
        readonly string _defaultLocation;
        readonly bool _createNewSolution;
        readonly Dictionary<string, string?> _templateOptionValues = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<TemplateSummary> Templates { get; private set; }
            = Array.Empty<TemplateSummary>();

        public TemplateSummary? SelectedTemplate { get; private set; }
        const string AllCategories = "All project types";
        const string LastCategoryKey = "Dialogs.NewProjectDialog.LastSelectedCategory";
        const string LastTemplateKey = "Dialogs.NewProjectDialog.LastSelectedTemplate";
        const string CreateSolutionDirectoryKey = "Dialogs.NewProjectDialog.CreateDirectoryForSolution";
        const string CreateProjectDirectoryKey = "Dialogs.NewProjectDialog.CreateDirectoryForProject";
        const string RecentTemplatesKey = "Dialogs.NewProjectDialog.RecentTemplates";
        const string RecentCategory = "\u0001recent";
        const int MaxRecentTemplates = 6;

        // The name the dialog proposed; replaced when another template is chosen, kept once the developer types one.
        string? _proposedName;
        // The solution name follows the project name until the developer types one of its own.
        bool _solutionNameEdited;
        bool _settingSolutionName;
        IReadOnlyList<string> _recentTemplates = Array.Empty<string>();

        /// <summary>A row of the category list: a group heading (not selectable) or a filter.</summary>
        sealed record CategoryChoice(string Header, string Tag, Func<TemplateSummary, bool>? Match = null, bool IsHeading = false);

        // What a developer is making, by the template tags that say so; templates matching none are "Other".
        static readonly (string Name, string[] Tags)[] ProjectTypes = {
            // The names are filter tags; TypeHeader gives the text shown for each.
            ("Console", new[] { "Console" }),
            ("Desktop", new[] { "Desktop", "WPF", "WinForms", "Windows Forms", "Avalonia", "WinUI", "Uno Platform" }),
            ("Web", new[] { "Web", "Blazor", "API", "gRPC", "Razor", "MVC", "Web API" }),
            ("Mobile", new[] { "MAUI", "Mobile", "Android", "iOS" }),
            ("Library", new[] { "Library" }),
            ("Test", new[] { "Test" }),
            ("Cloud and services", new[] { "Cloud", "Azure Functions", "Azure", "Aspire", "Service", "Worker", "Microservice" }),
            ("AI", new[] { "AI", "MCP" }),
        };

        // Where the result runs, in the order a developer scans for theirs.
        static readonly string[] Platforms = { "Windows", "macOS", "Linux", "Android", "iOS", "Mac Catalyst", "Browser", "Tizen" };

        static bool HasTag(TemplateSummary template, string tag) =>
            template.Categories.Any(category => category.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries)
                .Any(segment => segment.Equals(tag, StringComparison.OrdinalIgnoreCase)));

        sealed class TemplateChoice
        {
            /// <param name="portable">The name of the template to take instead where this one's program does not run, null where it does.</param>
            public TemplateChoice(IReadOnlyList<TemplateLanguageChoice> variants, bool runsHere, string? portable)
            {
                Variants = variants;
                Description = DefaultTemplate.Description;
                if (runsHere)
                    return;
                Mark = ResourceService.GetString("NewProject.WindowsOnly");
                // First: the row shows two lines, and this has to be read.
                if (portable is not null)
                    Description = Format("NewProject.WindowsOnly.Description", portable) + " " + Description;
            }

            public IReadOnlyList<TemplateLanguageChoice> Variants { get; }
            public TemplateSummary DefaultTemplate => Variants[0].Template;
            public string DisplayName { get; set; } = "";
            public string? Description { get; }
            /// <summary>"Windows only", beside the name; null for a template whose program runs on this system.</summary>
            public string? Mark { get; }
            public System.Windows.Media.ImageSource? Icon => TemplateIcons.For(DefaultTemplate);

            /// <summary>"C# · F# · Desktop · Common": the languages to choose from, then the template's categories.</summary>
            public string TagLine => string.Join("  \u00B7  ", Variants.Select(v => v.Template.Language)
                .Where(language => !string.IsNullOrWhiteSpace(language))
                .Concat(DefaultTemplate.Categories.SelectMany(c => c.Split('/')))
                .Distinct(StringComparer.OrdinalIgnoreCase));
        }

        sealed record TemplateOptionChoice(string Key, string DisplayName);

        public string ProjectName => NameBox.Text.Trim();

        public string Location => LocationBox.Text.Trim();
        public string SolutionName => SolutionNameBox.Text.Trim();
        public bool CreateSolutionDirectory => CreateSolutionDirectoryBox.IsChecked == true;

        /// <summary>False when a project that opens as a folder goes into the location itself, beside other projects.</summary>
        public bool CreateProjectDirectory => SelectedTemplate?.OpensFolder != true || CreateProjectDirectoryBox.IsChecked == true;

        // A project that opens as a folder gets no solution.
        bool CreatesSolution => _createNewSolution && SelectedTemplate?.OpensFolder != true;

        /// <summary>The user wants a project for Windows to be built on this system too.</summary>
        public bool EnableWindowsTargeting { get; private set; }

        public IReadOnlyDictionary<string, string?> AdditionalParameters
        {
            get
            {
                var parameters = new Dictionary<string, string?>(_templateOptionValues, StringComparer.OrdinalIgnoreCase);
                foreach (var pair in ParseParameters(ParametersBox.Text))
                    parameters[pair.Key] = pair.Value;
                return parameters;
            }
        }

        NewProjectWindow(TemplateDiscoveryService service, string defaultLocation, bool createNewSolution)
        {
            InitializeComponent();
            // Keep the window inside the work area (e.g. 150% DPI; primary monitor), so the lists scroll instead of being clipped.
            var workArea = SystemParameters.WorkArea;
            MaxHeight = workArea.Height;
            MaxWidth = workArea.Width;
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _defaultLocation = defaultLocation ?? throw new ArgumentNullException(nameof(defaultLocation));
            _createNewSolution = createNewSolution;
            LocationBox.Text = createNewSolution ? ProjectAndSolutionOptions.DefaultProjectCreationPath : defaultLocation;
            SolutionNameBox.Text = "";
            CreateSolutionDirectoryBox.IsChecked = SD.PropertyService.Get(CreateSolutionDirectoryKey, true);
            CreateProjectDirectoryBox.IsChecked = SD.PropertyService.Get(CreateProjectDirectoryKey, true);
            Title = ResourceService.GetString(createNewSolution ? "NewProject.NewSolutionTitle" : "NewProject.AddNewProjectTitle");
            GetWinUITemplatesButton.ToolTip = Format("NewProject.WinUI.GetToolTip", WinUITemplatePack.PackageId);
            SearchIcon.Source = TemplateIcons.Load("Icons.16x16.Search");
            UpdateSolutionFields();
            StatusText.Text = ResourceService.GetString("NewProject.Status.LoadingTemplates");
            _recentTemplates = SD.PropertyService.Get(RecentTemplatesKey, string.Empty)
                .Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
            ShowStep(1);
            Loaded += (_, _) => SearchBox.Focus();
            // Ctrl+E (Cmd+E on macOS) goes back to the search box from anywhere in step 1, as in Visual Studio.
            PreviewKeyDown += (_, e) => {
                if (e.Key == System.Windows.Input.Key.E && ChooseStep.Visibility == Visibility.Visible
                    && (System.Windows.Input.Keyboard.Modifiers & (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Windows)) != 0) {
                    SearchBox.Focus();
                    SearchBox.SelectAll();
                    e.Handled = true;
                }
            };
        }

        void UpdateSolutionFields()
        {
            var visibility = CreatesSolution ? Visibility.Visible : Visibility.Collapsed;
            SolutionNameLabel.Visibility = visibility;
            SolutionNameBox.Visibility = visibility;
            CreateSolutionDirectoryBox.Visibility = visibility;
            CreateProjectDirectoryBox.Visibility = SelectedTemplate?.OpensFolder == true ? Visibility.Visible : Visibility.Collapsed;
            UpdateCreatePath();
        }

        public static async Task<NewProjectWindow?> ShowAsync(
            TemplateDiscoveryService service,
            string defaultLocation,
            bool createNewSolution,
            Window owner)
        {
            var dialog = new NewProjectWindow(service, defaultLocation, createNewSolution);
            dialog.Owner = owner;

            try
            {
                await dialog.LoadTemplatesAsync();
                dialog.RestoreLastSelection();
                dialog.ApplyFilter();
            }
            catch (Exception ex)
            {
                dialog.StatusText.Text = Format("NewProject.Status.LoadFailed", ex.Message);
            }

            dialog.ShowDialog();
            return dialog.DialogResult == true ? dialog : null;
        }

        /// <summary>Reads the installed templates into the dialog (project templates only) and rebuilds the category lists.</summary>
        async Task LoadTemplatesAsync()
        {
            var templates = await _service.GetInstalledTemplatesAsync(CancellationToken.None);
            var projectTemplates = templates
                .Where(t => !t.Tags.TryGetValue("type", out var type)
                    || !type.Equals("item", StringComparison.OrdinalIgnoreCase))
                // Nothing that opens as a folder can be added to the open solution.
                .Where(t => _createNewSolution || !t.OpensFolder || SD.ProjectService.CurrentSolution is null)
                .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            Templates = projectTemplates;
            AddCategories(projectTemplates.SelectMany(t => t.Categories));
            // The official WinUI templates are a separate NuGet pack: offer it while none is installed. WinUI projects are
            // built on Windows only, and not by an SDK that comes with the platform (a web page).
            GetWinUITemplatesButton.Visibility = !OperatingSystem.IsWindows() || WinUITemplatePack.IsInstalled(projectTemplates) || SD.GetService<BundledDotNetSdk>() != null
                ? Visibility.Collapsed : Visibility.Visible;
        }

        async void OnGetWinUITemplatesClick(object sender, RoutedEventArgs e)
        {
            GetWinUITemplatesButton.IsEnabled = false;
            StatusText.Text = Format("NewProject.WinUI.Installing", WinUITemplatePack.PackageId + " " + WinUITemplatePack.PackageVersion);
            try
            {
                bool installed = await _service.InstallTemplatePackageAsync(WinUITemplatePack.PackageId, WinUITemplatePack.PackageVersion, CancellationToken.None);
                if (installed)
                {
                    await LoadTemplatesAsync();
                    RestoreLastSelection();
                    ApplyFilter();
                    StatusText.Text = WinUITemplatePack.IsInstalled(Templates)
                        ? ResourceService.GetString("NewProject.WinUI.Installed")
                        : ResourceService.GetString("NewProject.WinUI.NoTemplate");
                }
                else
                {
                    StatusText.Text = Format("NewProject.WinUI.InstallFailed", WinUITemplatePack.PackageId);
                    GetWinUITemplatesButton.IsEnabled = true;
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = Format("NewProject.WinUI.InstallError", ex.Message);
                GetWinUITemplatesButton.IsEnabled = true;
            }
        }

        void OnSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            var choice = TemplateList.SelectedItem as TemplateChoice;
            if (choice is null)
            {
                SelectedTemplate = null;
                LanguageBox.ItemsSource = null;
            }
            else
            {
                LanguageBox.ItemsSource = choice.Variants;
                LanguageBox.DisplayMemberPath = nameof(TemplateLanguageChoice.DisplayName);
                LanguageBox.SelectedItem = choice.Variants[0];
                SelectedTemplate = choice.DefaultTemplate;
                ProposeName(choice.DefaultTemplate);
            }
            // A choice between languages only when there is one.
            var languages = choice is { Variants.Count: > 1 } ? Visibility.Visible : Visibility.Collapsed;
            LanguageLabel.Visibility = languages;
            LanguageBox.Visibility = languages;
            NextButton.IsEnabled = choice is not null;
            UpdateSolutionFields();
            UpdateTemplateDescription();
            RenderTemplateOptions();
            UpdateCreateButton();
        }

		void OnSearchChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
		{
			ApplyFilter();
		}

        void OnCategoryChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            ApplyFilter();
        }

        void OnLanguageChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (LanguageBox.SelectedItem is not TemplateLanguageChoice choice)
                return;
            SelectedTemplate = choice.Template;
            UpdateSolutionFields();
            UpdateTemplateDescription();
            // Each variant has options of its own, such as the frameworks it offers.
            RenderTemplateOptions();
            UpdateCreateButton();
        }

		void ApplyFilter()
		{
			var query = SearchBox.Text.Trim();
			// A search looks through every template, whichever category is selected: the developer typing a name
			// should not first have to find the category it is filed under.
			var selectedCategory = string.IsNullOrEmpty(query) ? CategoryList.SelectedItem as CategoryChoice : null;
			var category = selectedCategory?.Tag;
			var filtered = selectedCategory?.Match is { } match ? Templates.Where(match)
				: category == RecentCategory
				? Templates.Where(t => _recentTemplates.Contains(t.Identity, StringComparer.OrdinalIgnoreCase)
					|| (!string.IsNullOrWhiteSpace(t.GroupIdentity) && _recentTemplates.Contains(t.GroupIdentity, StringComparer.OrdinalIgnoreCase)))
				: Templates.Where(t =>
                string.IsNullOrEmpty(category) || category == AllCategories
                || t.Categories.Any(templateCategory => templateCategory.Equals(category, StringComparison.OrdinalIgnoreCase)
                    || templateCategory.StartsWith(category + "/", StringComparison.OrdinalIgnoreCase)));
            filtered = string.IsNullOrEmpty(query) ? filtered : filtered.Where(t => t.SearchRank(query) >= 0);
            // The language applies to a search too: a developer working in F# wants F# results.
            if (LanguageFilterBox.SelectedItem is string language && language != AllLanguages)
                filtered = filtered.Where(t => string.Equals(t.Language, language, StringComparison.OrdinalIgnoreCase));
			var filteredTemplates = filtered.ToArray();
			var onWindows = OperatingSystem.IsWindows();
			var ordered = TemplateListOrder.Create(filteredTemplates, query, onWindows, category == RecentCategory ? RecentRank : null);
			var choices = ordered.Select(variants => new TemplateChoice(variants, onWindows || !variants[0].Template.IsForWindowsOnly,
				Templates.FirstOrDefault(t => t.GroupIdentity is not null && t.GroupIdentity == variants[0].Template.PortableGroupIdentity)?.Name)).ToArray();
			var names = TemplateListNames.Create(choices.Select(choice => choice.DefaultTemplate).ToArray());
			for (var i = 0; i < choices.Length; i++)
				choices[i].DisplayName = names[i];
			TemplateList.ItemsSource = choices;
			// Always something selected, so Enter goes on with the best match.
			if (TemplateList.SelectedItem is null)
				TemplateList.SelectedIndex = TemplateListOrder.Preselect(ordered, query, onWindows, TemplateList.Tag as string);
			if (TemplateList.SelectedItem is not null)
				TemplateList.ScrollIntoView(TemplateList.SelectedItem);
			StatusText.Text = Templates.Count == 0 ? ResourceService.GetString("NewProject.Status.NoTemplates")
				: string.IsNullOrEmpty(query) ? Format("NewProject.Status.TemplatesAvailable", choices.Length)
				: Format("NewProject.Status.TemplatesMatch", choices.Length, Templates.Count);
		}

        void UpdateTemplateDescription()
        {
            if (ConfigureStep.Visibility == Visibility.Visible && SelectedTemplate is not null)
                StepTitleText.Text = Format("NewProject.ConfigureProject", SelectedTemplate.DisplayName);
        }

        int RecentRank(IReadOnlyList<TemplateLanguageChoice> variants)
        {
            for (var i = 0; i < _recentTemplates.Count; i++) {
                if (variants.Any(v => string.Equals(v.Template.Identity, _recentTemplates[i], StringComparison.OrdinalIgnoreCase)
                    || string.Equals(v.Template.GroupIdentity, _recentTemplates[i], StringComparison.OrdinalIgnoreCase)))
                    return i;
            }
            return int.MaxValue;
        }

        /// <summary>Step 1 chooses the template, step 2 names and configures the project.</summary>
        void ShowStep(int step)
        {
            var configure = step == 2;
            ChooseStep.Visibility = configure ? Visibility.Collapsed : Visibility.Visible;
            ConfigureStep.Visibility = configure ? Visibility.Visible : Visibility.Collapsed;
            BackButton.Visibility = configure ? Visibility.Visible : Visibility.Collapsed;
            NextButton.Visibility = configure ? Visibility.Collapsed : Visibility.Visible;
            CreateButton.Visibility = configure ? Visibility.Visible : Visibility.Collapsed;
            CreatePathText.Visibility = configure ? Visibility.Visible : Visibility.Hidden;
            NextButton.IsDefault = !configure;
            CreateButton.IsDefault = configure;
            StepTitleText.Text = ResourceService.GetString("NewProject.ChooseTemplate");
            UpdateTemplateDescription();
            if (configure) {
                // The name is what the developer most often changes: focus it with the proposal selected.
                NameBox.Focus();
                NameBox.SelectAll();
            } else {
                SearchBox.Focus();
            }
        }

        /// <summary>Goes to the configure step, as Next does; for DevFlow tests.</summary>
        public bool GoToConfigureStep()
        {
            if (SelectedTemplate is null)
                return false;
            ShowStep(2);
            return true;
        }

        void OnNextClick(object sender, RoutedEventArgs e) => GoToConfigureStep();

        void OnBackClick(object sender, RoutedEventArgs e) => ShowStep(1);

        void OnTemplateDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject source
                && System.Windows.Controls.ItemsControl.ContainerFromElement(TemplateList, source) is not null)
                GoToConfigureStep();
        }

        // Down from the search box goes into the list, so typing, arrows and Enter pick a template without the mouse.
        void OnSearchKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Down || TemplateList.Items.Count == 0)
                return;
            if (TemplateList.SelectedIndex < 0)
                TemplateList.SelectedIndex = 0;
            (TemplateList.ItemContainerGenerator.ContainerFromIndex(TemplateList.SelectedIndex) as UIElement)?.Focus();
            e.Handled = true;
        }

        /// <summary>
        /// Proposes a project name from the template, "ConsoleApp1" style, unused in the location; the developer's own
        /// name stays.
        /// </summary>
        void ProposeName(TemplateSummary template)
        {
            if (!string.IsNullOrWhiteSpace(NameBox.Text) && NameBox.Text != _proposedName)
                return;
            var stem = new string(template.Name.Where(char.IsLetterOrDigit).ToArray());
            if (stem.Length == 0)
                stem = "Project";
            var name = stem + "1";
            try {
                for (var n = 1; n < 100; n++) {
                    name = stem + n;
                    if (!Directory.Exists(Path.Combine(Location, name)))
                        break;
                }
            } catch (ArgumentException) {
            }
            _proposedName = name;
            NameBox.Text = name;
        }

        void RestoreLastSelection()
        {
            var lastCategory = SD.PropertyService.Get(LastCategoryKey, AllCategories);
            // Recently used templates first when there are any: most new projects repeat a recent kind.
            var items = CategoryList.Items.OfType<CategoryChoice>().Where(item => !item.IsHeading).ToList();
            CategoryList.SelectedItem = items.FirstOrDefault(item => item.Tag == RecentCategory)
                ?? items.FirstOrDefault(item => string.Equals(item.Tag, lastCategory, StringComparison.OrdinalIgnoreCase))
                ?? items.FirstOrDefault();
            TemplateList.Tag = SD.PropertyService.Get(LastTemplateKey, string.Empty);
        }

        /// <summary>
        /// Recent and all, then two groups: the kind of project (a fixed list, each shown only if some template is of
        /// it, with "Other" for the rest) and the platform it runs on (likewise). The templates' own tags mix both and
        /// run to twenty and more, so they are not listed as they are.
        /// </summary>
        void AddCategories(IEnumerable<string> categories)
        {
            var items = new List<CategoryChoice>();
            if (_recentTemplates.Count > 0)
                items.Add(new CategoryChoice(ResourceService.GetString("NewProject.Category.Recent"), RecentCategory));
            items.Add(new CategoryChoice(ResourceService.GetString("NewProject.AllTypes"), AllCategories));

            var types = ProjectTypes
                .Select(type => new CategoryChoice(TypeHeader(type.Name), "type:" + type.Name, t => type.Tags.Any(tag => HasTag(t, tag))))
                .Where(choice => Templates.Any(choice.Match!))
                .ToList();
            var other = new CategoryChoice(ResourceService.GetString("NewProject.Category.Other"), "type:Other", t => !ProjectTypes.Any(type => type.Tags.Any(tag => HasTag(t, tag))));
            if (Templates.Any(other.Match!))
                types.Add(other);
            if (types.Count > 0) {
                items.Add(new CategoryChoice(ResourceService.GetString("NewProject.Category.ProjectType"), string.Empty, IsHeading: true));
                items.AddRange(types);
            }

            var platforms = Platforms
                .Select(platform => new CategoryChoice(platform == "Browser" ? ResourceService.GetString("NewProject.Platform.Browser") : platform, "platform:" + platform, t => HasTag(t, platform)))
                .Where(choice => Templates.Any(choice.Match!))
                .ToList();
            if (platforms.Count > 0) {
                items.Add(new CategoryChoice(ResourceService.GetString("NewProject.Category.Platform"), string.Empty, IsHeading: true));
                items.AddRange(platforms);
            }
            CategoryList.ItemsSource = items;

            // The languages beside the search box: one keeps only its variants, so step 2 starts in it too.
            var languages = Templates.Select(t => t.Language).Where(language => !string.IsNullOrWhiteSpace(language))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(language => Array.IndexOf(PreferredLanguages, language) is var i and >= 0 ? i : PreferredLanguages.Length)
                .ThenBy(language => language, StringComparer.OrdinalIgnoreCase)
                .Cast<string>()
                .ToList();
            languages.Insert(0, AllLanguages);
            LanguageFilterBox.ItemsSource = languages;
            LanguageFilterBox.SelectedItem = languages.FirstOrDefault(language =>
                string.Equals(language, SD.PropertyService.Get(LastLanguageKey, AllLanguages), StringComparison.OrdinalIgnoreCase)) ?? AllLanguages;
            LanguageFilterBox.Visibility = languages.Count > 2 ? Visibility.Visible : Visibility.Collapsed;
        }

        // Shown in the language box and remembered as the choice; a value from another UI language matches no
        // language, so the box starts at "all" again.
        static string AllLanguages => ResourceService.GetString("NewProject.AllLanguages");

        /// <summary>The project type's name in the UI language ("AI" reads the same everywhere).</summary>
        static string TypeHeader(string name) => name switch {
            "Cloud and services" => ResourceService.GetString("NewProject.Type.Cloud"),
            "AI" => name,
            _ => ResourceService.GetString("NewProject.Type." + name),
        };

        static string Format(string key, params object[] args) => string.Format(ResourceService.GetString(key), args);
        const string LastLanguageKey = "Dialogs.NewProjectDialog.LastLanguage";
        static readonly string[] PreferredLanguages = { "C#", "F#", "VB" };

        void OnLanguageFilterChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => ApplyFilter();

        void RenderTemplateOptions()
        {
            TemplateOptionsPanel.Children.Clear();
            _templateOptionValues.Clear();
            TemplateOptionsLabel.Visibility = SelectedTemplate?.TemplateParameters.Any(IsUserVisibleTemplateOption) == true ? Visibility.Visible : Visibility.Hidden;
            if (SelectedTemplate is null)
                return;

            // The target framework first: of a template's options it is the one a developer checks every time.
            foreach (var option in SelectedTemplate.TemplateParameters.Where(IsUserVisibleTemplateOption)
                .OrderBy(option => option.Name.Equals("Framework", StringComparison.OrdinalIgnoreCase) ? 0 : 1))
            {
                var panel = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 5) };
                panel.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(150) });
                panel.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());
                bool isFlag = option.Choices is not { Count: > 0 }
                    && (option.DataType.Equals("bool", StringComparison.OrdinalIgnoreCase)
                        || option.DataType.Equals("boolean", StringComparison.OrdinalIgnoreCase));
                // A yes/no option is a check box that carries its own name across the row; the other names sit in a
                // 150 px column, so they wrap instead of being cut off ("Do not use top-level statements").
                if (!isFlag)
                {
                    panel.Children.Add(new System.Windows.Controls.TextBlock
                    {
                        Text = option.DisplayName + ":",
                        ToolTip = option.Description,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 2, 8, 2),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }

                if (option.Choices is { Count: > 0 })
                {
                    var combo = new System.Windows.Controls.ComboBox { Tag = option.Name, ToolTip = option.Description, DisplayMemberPath = nameof(TemplateOptionChoice.DisplayName), SelectedValuePath = nameof(TemplateOptionChoice.Key) };
                    combo.ItemsSource = option.Choices.Select(choice => new TemplateOptionChoice(choice.Key, choice.Value))
                        .OrderBy(choice => choice.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
                    combo.SelectedValue = option.DefaultValue;
                    if (combo.SelectedIndex < 0)
                        combo.SelectedIndex = 0;
                    combo.SelectionChanged += OnTemplateOptionChanged;
                    System.Windows.Controls.Grid.SetColumn(combo, 1);
                    panel.Children.Add(combo);
                    option.Store(_templateOptionValues, combo.SelectedValue as string);
                }
                else if (isFlag)
                {
                    var checkBox = new System.Windows.Controls.CheckBox
                    {
                        Tag = option.Name, ToolTip = option.Description, VerticalAlignment = VerticalAlignment.Center,
                        Content = new System.Windows.Controls.TextBlock { Text = option.DisplayName, TextWrapping = TextWrapping.Wrap }
                    };
                    checkBox.IsChecked = bool.TryParse(option.DefaultValue, out var value) && value;
                    checkBox.Checked += OnTemplateOptionChanged;
                    checkBox.Unchecked += OnTemplateOptionChanged;
                    System.Windows.Controls.Grid.SetColumnSpan(checkBox, 2);
                    panel.Children.Add(checkBox);
                    option.Store(_templateOptionValues, checkBox.IsChecked == true ? "true" : "false");
                }
                else
                {
                    var textBox = new System.Windows.Controls.TextBox { Tag = option.Name, ToolTip = option.Description, Text = option.DefaultValue ?? string.Empty };
                    textBox.TextChanged += OnTemplateOptionChanged;
                    System.Windows.Controls.Grid.SetColumn(textBox, 1);
                    panel.Children.Add(textBox);
                    option.Store(_templateOptionValues, textBox.Text);
                }

                TemplateOptionsPanel.Children.Add(panel);
            }
        }

        static bool IsUserVisibleTemplateOption(TemplateParameterSummary parameter) =>
            !parameter.IsName
            && !parameter.Name.Equals("language", StringComparison.OrdinalIgnoreCase)
            && !parameter.Name.Equals("type", StringComparison.OrdinalIgnoreCase);

        void OnTemplateOptionChanged(object sender, RoutedEventArgs e)
        {
            switch (sender)
            {
                case System.Windows.Controls.ComboBox combo when combo.Tag is string name:
                    StoreTemplateOption(name, combo.SelectedValue as string);
                    break;
                case System.Windows.Controls.CheckBox checkBox when checkBox.Tag is string name:
                    StoreTemplateOption(name, checkBox.IsChecked == true ? "true" : "false");
                    break;
                case System.Windows.Controls.TextBox textBox when textBox.Tag is string name:
                    StoreTemplateOption(name, textBox.Text);
                    break;
            }
        }

        void StoreTemplateOption(string name, string? value) =>
            SelectedTemplate?.TemplateParameters.FirstOrDefault(option => option.Name == name)?.Store(_templateOptionValues, value);

        void OnNameChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_createNewSolution && !_solutionNameEdited && SolutionNameBox is not null) {
                _settingSolutionName = true;
                SolutionNameBox.Text = NameBox.Text;
                _settingSolutionName = false;
            }
            UpdateCreateButton();
            UpdateCreatePath();
        }

        void OnLocationChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            UpdateCreateButton();
            UpdateCreatePath();
        }

        void OnSolutionNameChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (!_settingSolutionName)
                _solutionNameEdited = !string.IsNullOrEmpty(SolutionNameBox.Text) && SolutionNameBox.Text != NameBox.Text;
            UpdateCreateButton();
            UpdateCreatePath();
        }

        void OnSolutionDirectoryChanged(object sender, RoutedEventArgs e)
        {
            UpdateCreateButton();
            UpdateCreatePath();
        }

        void UpdateCreatePath()
        {
            // XAML can raise Checked/TextChanged while InitializeComponent is still assigning
            // named fields (notably the default IsChecked value of the solution-directory box).
            if (CreatePathText is null)
                return;

            var location = Location;
            var solutionName = SolutionName;
            var projectName = ProjectName;
            if (string.IsNullOrWhiteSpace(location) || string.IsNullOrWhiteSpace(projectName))
            {
                CreatePathText.Text = ResourceService.GetString("NewProject.CreatePathHint");
                return;
            }

            try
            {
            var root = CreatesSolution && CreateSolutionDirectory && !string.IsNullOrWhiteSpace(solutionName)
                    ? Path.Combine(location, solutionName)
                    : location;
                var projectDirectory = CreateProjectDirectory ? Path.Combine(root, projectName) : root;
                CreatePathText.Text = ResourceService.GetString("NewProject.CreateIn") + projectDirectory;
                ShowValidation(CreateProjectDirectory && Directory.Exists(projectDirectory) && Directory.EnumerateFileSystemEntries(projectDirectory).Any()
                    ? Format("NewProject.FolderNotEmpty", projectDirectory)
                    : null);
                return;
            }
            catch (ArgumentException)
            {
                CreatePathText.Text = ResourceService.GetString("NewProject.InvalidLocation");
            }
            ShowValidation(null);
        }

        void ShowValidation(string? message)
        {
            if (ValidationText is null)
                return;
            ValidationText.Text = message ?? string.Empty;
            ValidationText.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        }

        void OnBrowseLocationClick(object sender, RoutedEventArgs e)
        {
            var selectedFolder = FileDialogService.PickFolder();
            if (!string.IsNullOrWhiteSpace(selectedFolder))
                LocationBox.Text = selectedFolder;
        }

        void OnCreateClick(object sender, RoutedEventArgs e)
        {
            if (SelectedTemplate is null || string.IsNullOrWhiteSpace(ProjectName)
                || string.IsNullOrWhiteSpace(Location))
                return;

            if (!TryValidateName(ProjectName, "project"))
                return;
            if (CreatesSolution && !string.IsNullOrWhiteSpace(SolutionName)
                && !TryValidateName(SolutionName, "solution"))
                return;

            if (!OperatingSystem.IsWindows() && SelectedTemplate.IsForWindowsOnly)
            {
                const int yes = 0, cancel = 2;
                int answer = SD.MessageService.ShowCustomDialog(Title, "${res:NewProject.WindowsOnly.Question}", yes, cancel,
                    "${res:Global.Yes}", "${res:Global.No}", "${res:Global.CancelButtonText}");
                if (answer is not (yes or 1))
                    return;
                EnableWindowsTargeting = answer == yes;
            }

            // A project added to a solution goes beside it; that says nothing about where new solutions belong.
            if (_createNewSolution)
                ProjectAndSolutionOptions.DefaultProjectCreationPath = Location;
            if (CategoryList.SelectedItem is CategoryChoice { IsHeading: false, Tag: var category } && category != RecentCategory)
                SD.PropertyService.Set(LastCategoryKey, category);
            var templateKey = string.IsNullOrWhiteSpace(SelectedTemplate.GroupIdentity) ? SelectedTemplate.Identity : SelectedTemplate.GroupIdentity!;
            SD.PropertyService.Set(RecentTemplatesKey, string.Join("|", new[] { templateKey }
                .Concat(_recentTemplates.Where(t => !string.Equals(t, templateKey, StringComparison.OrdinalIgnoreCase)))
                .Take(MaxRecentTemplates)));
            SD.PropertyService.Set(LastTemplateKey, SelectedTemplate.Identity);
            SD.PropertyService.Set(CreateSolutionDirectoryKey, CreateSolutionDirectory);
            if (SelectedTemplate.OpensFolder)
                SD.PropertyService.Set(CreateProjectDirectoryKey, CreateProjectDirectory);
            SD.PropertyService.Set(LastLanguageKey, LanguageFilterBox.SelectedItem as string ?? AllLanguages);
            this.CloseDialog(true);
        }

        bool TryValidateName(string name, string kind)
        {
            if (name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                ShowValidation(ResourceService.GetString(kind == "solution" ? "NewProject.InvalidSolutionName" : "NewProject.InvalidProjectName"));
                return false;
            }

            try
            {
                _ = Path.GetFullPath(Path.Combine(Location, name));
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                ShowValidation(ResourceService.GetString("NewProject.InvalidLocation"));
                return false;
            }
        }

        void OnCancelClick(object sender, RoutedEventArgs e)
        {
            this.CloseDialog(false);
        }

        void UpdateCreateButton()
        {
            if (CreateButton is null)
                return;

            CreateButton.IsEnabled = SelectedTemplate is not null
                && !string.IsNullOrWhiteSpace(ProjectName)
                && !string.IsNullOrWhiteSpace(Location);
        }

        static IReadOnlyDictionary<string, string?> ParseParameters(string text)
        {
            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(text))
                return values;

            var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
                    continue;

                var separatorIndex = line.IndexOf('=');
                if (separatorIndex <= 0)
                    continue;

                var key = line.Substring(0, separatorIndex).Trim();
                var value = line.Substring(separatorIndex + 1).Trim();
                if (key.Length == 0)
                    continue;

                values[key] = value;
            }

            return values;
        }
    }

    /// <summary>A template's icon, from the VS 2026 image library, by what its name and categories say it makes.</summary>
    static class TemplateIcons
    {
        static readonly (string Word, string Icon)[] Rules = {
            ("test", "TestGroup"), ("xunit", "TestGroup"), ("nunit", "TestGroup"), ("mstest", "TestGroup"),
            ("blazor", "Blazor"), ("aspire", "AspireApplication"), ("grpc", "GRPC"), ("api", "WebAPI"),
            ("web", "WebApplication"), ("razor", "WebApplication"), ("mvc", "WebApplication"),
            ("wpf", "WPFApplication"), ("windows forms", "WindowsForm"), ("winforms", "WindowsForm"),
            ("android", "Android"), ("ios", "Phone"), ("maui", "Phone"), ("mobile", "Phone"),
            ("extension", "Extension"), ("library", "{0}ClassLibrary"), ("console", "{0}Console"),
            ("cloud", "Cloud"), ("package", "Package"),
        };

        public static System.Windows.Media.ImageSource? For(TemplateSummary template)
        {
            var text = (template.Name + " " + template.ShortName + " " + string.Join(" ", template.Categories)).ToLowerInvariant();
            // The icons that show a language exist once for each: CSConsole, VBConsole, FSConsole.
            var language = template.Language switch { "F#" => "FS", "VB" => "VB", _ => "CS" };
            foreach (var (word, icon) in Rules) {
                if (text.Contains(word))
                    return Load("Icons.16x16." + string.Format(icon, language));
            }
            return Load("Icons.16x16." + language + "Application");
        }

        public static System.Windows.Media.ImageSource? Load(string key)
        {
            try {
                return ICSharpCode.Core.Presentation.PresentationResourceService.GetImageSource(key);
            } catch (Exception) {
                return null;
            }
        }
    }
}
