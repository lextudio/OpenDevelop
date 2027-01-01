#nullable enable
using System;
using ICSharpCode.Core;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Templates;
using ICSharpCode.SharpDevelop.Services;

namespace ICSharpCode.SharpDevelop.Templates
{
    [CLSCompliant(false)]
    public sealed partial class NewItemWindow : Window
    {
        sealed record TemplateOptionChoice(string Key, string DisplayName);
        const string AllCategories = "All item types";
        const string LastCategoryKey = "Dialogs.NewFileDialog.LastSelectedCategory";
        const string LastTemplateKey = "Dialogs.NewFileDialog.LastSelectedTemplate";
        readonly TemplateDiscoveryService _service;
        readonly Dictionary<string, string?> _templateOptionValues = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<TemplateSummary> Templates { get; private set; }
            = Array.Empty<TemplateSummary>();

        public TemplateSummary? SelectedTemplate { get; private set; }

        public string ItemName => NameBox.Text.Trim();

        /// <summary>The folder of the new item, which the user may have changed.</summary>
        public string TargetDirectory { get; private set; }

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

        NewItemWindow(TemplateDiscoveryService service, string targetDirectory, bool canChooseDirectory)
        {
            InitializeComponent();
            _service = service ?? throw new ArgumentNullException(nameof(service));
            TargetDirectory = targetDirectory ?? throw new ArgumentNullException(nameof(targetDirectory));
            StatusText.Text = ResourceService.GetString("NewProject.Status.LoadingTemplates");
            BrowseButton.Visibility = canChooseDirectory ? Visibility.Visible : Visibility.Collapsed;
            UpdateCreatePath();
            Loaded += (_, _) =>
            {
                NameBox.Focus();
                NameBox.SelectAll();
            };
        }

        public static async Task<NewItemWindow?> ShowAsync(
            TemplateDiscoveryService service,
            string targetDirectory,
            bool canChooseDirectory,
            Window owner)
        {
            var dialog = new NewItemWindow(service, targetDirectory, canChooseDirectory);
            dialog.Owner = owner;

            try
            {
                var templates = await service.GetInstalledTemplatesAsync(CancellationToken.None);

                var language = service.ProjectLanguage;
                var itemTemplates = TemplateSummary.OrderItemsFor(language, templates
                    .Where(t => t.Tags.TryGetValue("type", out var type)
                        && type.Equals("item", StringComparison.OrdinalIgnoreCase)), service.IsSetInProject)
                    .ToArray();

                dialog.Templates = itemTemplates;
                AddCategoryTreeItems(dialog.CategoryTree, itemTemplates.SelectMany(t => t.Categories));
                dialog.RestoreLastSelection();
                // The last template was perhaps for a project in another language; a plain source file is what is mostly wanted.
                var last = itemTemplates.FirstOrDefault(t => string.Equals(t.Identity, dialog.TemplateList.Tag as string, StringComparison.OrdinalIgnoreCase));
                if (language is not null && (last is null || last.Language is not null && !last.IsFor(language)))
                    dialog.TemplateList.Tag = (itemTemplates.FirstOrDefault(t => t.IsFor(language) && t.ShortName is ("class" or "od-fs"))
                        ?? itemTemplates.FirstOrDefault(t => t.IsFor(language)))?.Identity;
                dialog.ApplyFilter();
            }
            catch (Exception ex)
            {
                dialog.StatusText.Text = string.Format(ResourceService.GetString("NewProject.Status.LoadFailed"), ex.Message);
            }

            dialog.ShowDialog();
            return dialog.DialogResult == true ? dialog : null;
        }

        void OnSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            SelectedTemplate = TemplateList.SelectedItem as TemplateSummary;
            UpdateTemplateDescription();
            RenderTemplateOptions();
            ProposeName();
            UpdateAddButton();
        }

        string? _proposedName;

        /// <summary>A free name for the selected template, selected so that typing replaces it. A name the user typed stays.</summary>
        void ProposeName()
        {
            if (SelectedTemplate is null || ItemName.Length > 0 && NameBox.Text != _proposedName)
                return;
            string[] files;
            try
            {
                files = Directory.Exists(TargetDirectory) ? Directory.GetFiles(TargetDirectory) : Array.Empty<string>();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                files = Array.Empty<string>();
            }
            NameBox.Text = _proposedName = SelectedTemplate.ProposeItemName(files);
            NameBox.SelectAll();
        }

        void OnNameChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            UpdateAddButton();
        }

        void UpdateCreatePath() => CreatePathText.Text = ResourceService.GetString("NewProject.CreateIn") + TargetDirectory;

        void OnBrowseClick(object sender, RoutedEventArgs e)
        {
            var folder = FileDialogService.PickFolder(TargetDirectory);
            if (string.IsNullOrWhiteSpace(folder))
                return;
            TargetDirectory = folder;
            UpdateCreatePath();
            ProposeName();
        }

        void OnSearchChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => ApplyFilter();

        void OnCategoryChanged(object sender, RoutedPropertyChangedEventArgs<object> e) => ApplyFilter();

        void ApplyFilter()
        {
            var query = SearchBox.Text.Trim();
            var category = (CategoryTree.SelectedItem as System.Windows.Controls.TreeViewItem)?.Tag as string;
            var filtered = Templates.Where(t => string.IsNullOrEmpty(category) || category == AllCategories
                || t.Categories.Any(templateCategory => templateCategory.Equals(category, StringComparison.OrdinalIgnoreCase)
                    || templateCategory.StartsWith(category + "/", StringComparison.OrdinalIgnoreCase)));
            var matching = filtered.Where(t => t.SearchRank(query) >= 0).OrderBy(t => t.SearchRank(query)).ToArray();
            TemplateList.ItemsSource = matching;
            StatusText.Text = query.Length == 0 ? string.Format(ResourceService.GetString("NewProject.Status.TemplatesAvailable"), matching.Length)
                : string.Format(ResourceService.GetString("NewProject.Status.TemplatesMatch"), matching.Length, Templates.Count);
            if (TemplateList.Tag is string lastTemplate && TemplateList.SelectedItem is null)
                TemplateList.SelectedItem = matching.FirstOrDefault(template => string.Equals(template.Identity, lastTemplate, StringComparison.OrdinalIgnoreCase)
                    && template.SearchRank(query) == matching[0].SearchRank(query));
            // Always something selected, so Enter goes on with the best match.
            if (TemplateList.SelectedItem is null && matching.Length > 0)
                TemplateList.SelectedItem = matching[0];
            if (TemplateList.SelectedItem is not null)
                TemplateList.ScrollIntoView(TemplateList.SelectedItem);
        }

        /// <summary>Down goes from the search box into the results.</summary>
        void OnSearchKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Down || TemplateList.SelectedIndex < 0)
                return;
            (TemplateList.ItemContainerGenerator.ContainerFromIndex(TemplateList.SelectedIndex) as UIElement)?.Focus();
            e.Handled = true;
        }

        void RestoreLastSelection()
        {
            var lastCategory = SD.PropertyService.Get(LastCategoryKey, AllCategories);
            foreach (var item in CategoryTree.Items.OfType<System.Windows.Controls.TreeViewItem>())
            {
                if (string.Equals(item.Tag as string, lastCategory, StringComparison.OrdinalIgnoreCase))
                {
                    item.IsSelected = true;
                    break;
                }
            }
            TemplateList.Tag = SD.PropertyService.Get(LastTemplateKey, string.Empty);
        }

        static void AddCategoryTreeItems(System.Windows.Controls.TreeView tree, IEnumerable<string> categories)
        {
            tree.Items.Add(new System.Windows.Controls.TreeViewItem { Header = ResourceService.GetString("NewItem.AllTypes"), Tag = AllCategories, IsSelected = true });
            var nodes = new Dictionary<string, System.Windows.Controls.TreeViewItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var category in categories.Where(category => !string.IsNullOrWhiteSpace(category))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(category => category, StringComparer.OrdinalIgnoreCase))
            {
                System.Windows.Controls.ItemsControl parent = tree;
                var path = string.Empty;
                foreach (var segment in category.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    path = string.IsNullOrEmpty(path) ? segment : path + "/" + segment;
                    if (!nodes.TryGetValue(path, out var node))
                    {
                        node = new System.Windows.Controls.TreeViewItem { Header = segment, Tag = path };
                        parent.Items.Add(node);
                        nodes.Add(path, node);
                    }
                    parent = node;
                }
            }
        }

        void UpdateTemplateDescription()
        {
            if (SelectedTemplate is null)
            {
                TemplateTitleText.Text = ResourceService.GetString("NewItem.TemplateDescriptionHint");
                TemplateDescriptionText.Text = string.Empty;
                TemplateDetailsText.Text = string.Empty;
                return;
            }

            TemplateTitleText.Text = SelectedTemplate.DisplayName;
            TemplateDescriptionText.Text = SelectedTemplate.Description ?? ResourceService.GetString("Dialog.NewItem.NoDescription");
            TemplateDetailsText.Text = ResourceService.GetString("NewItem.ShortName") + SelectedTemplate.ShortName;
        }

        void RenderTemplateOptions()
        {
            TemplateOptionsPanel.Children.Clear();
            _templateOptionValues.Clear();
            // It keeps its place, so that the list of templates does not change its size with each selection.
            TemplateOptionsLabel.Visibility = SelectedTemplate?.TemplateParameters.Any(IsUserVisibleTemplateOption) == true ? Visibility.Visible : Visibility.Hidden;
            if (SelectedTemplate is null)
                return;

            foreach (var option in SelectedTemplate.TemplateParameters.Where(IsUserVisibleTemplateOption))
            {
                var panel = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 5) };
                panel.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(185) });
                panel.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());
                panel.Children.Add(new System.Windows.Controls.Label { Content = option.DisplayName + ":", ToolTip = option.Description, Padding = new Thickness(0, 2, 8, 2), VerticalContentAlignment = VerticalAlignment.Center });

                if (option.Choices is { Count: > 0 })
                {
                    var combo = new System.Windows.Controls.ComboBox { Tag = option.Name, ToolTip = option.Description, DisplayMemberPath = nameof(TemplateOptionChoice.DisplayName), SelectedValuePath = nameof(TemplateOptionChoice.Key), ItemsSource = option.Choices.Select(choice => new TemplateOptionChoice(choice.Key, choice.Value)).OrderBy(choice => choice.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray() };
                    combo.SelectedValue = option.DefaultValue;
                    if (combo.SelectedIndex < 0) combo.SelectedIndex = 0;
                    combo.SelectionChanged += OnTemplateOptionChanged;
                    System.Windows.Controls.Grid.SetColumn(combo, 1);
                    panel.Children.Add(combo);
                    option.Store(_templateOptionValues, combo.SelectedValue as string);
                }
                else if (option.DataType.Equals("bool", StringComparison.OrdinalIgnoreCase) || option.DataType.Equals("boolean", StringComparison.OrdinalIgnoreCase))
                {
                    var checkBox = new System.Windows.Controls.CheckBox { Tag = option.Name, ToolTip = option.Description, VerticalAlignment = VerticalAlignment.Center, IsChecked = bool.TryParse(option.DefaultValue, out var value) && value };
                    checkBox.Checked += OnTemplateOptionChanged;
                    checkBox.Unchecked += OnTemplateOptionChanged;
                    System.Windows.Controls.Grid.SetColumn(checkBox, 1);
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
                case System.Windows.Controls.ComboBox combo when combo.Tag is string name: StoreTemplateOption(name, combo.SelectedValue as string); break;
                case System.Windows.Controls.CheckBox checkBox when checkBox.Tag is string name: StoreTemplateOption(name, checkBox.IsChecked == true ? "true" : "false"); break;
                case System.Windows.Controls.TextBox textBox when textBox.Tag is string name: StoreTemplateOption(name, textBox.Text); break;
            }
        }

        void StoreTemplateOption(string name, string? value) =>
            SelectedTemplate?.TemplateParameters.FirstOrDefault(option => option.Name == name)?.Store(_templateOptionValues, value);

        void OnAddClick(object sender, RoutedEventArgs e)
        {
            if (SelectedTemplate is null || string.IsNullOrWhiteSpace(ItemName))
                return;

            if (ItemName is "." or ".." || ItemName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                StatusText.Text = ResourceService.GetString("NewItem.InvalidItemName");
                return;
            }

            SD.PropertyService.Set(LastCategoryKey,
                (CategoryTree.SelectedItem as System.Windows.Controls.TreeViewItem)?.Tag as string ?? AllCategories);
            SD.PropertyService.Set(LastTemplateKey, SelectedTemplate.Identity);
            this.CloseDialog(true);
        }

        void OnCancelClick(object sender, RoutedEventArgs e)
        {
            this.CloseDialog(false);
        }

        void UpdateAddButton()
        {
            AddButton.IsEnabled = SelectedTemplate is not null
                && !string.IsNullOrWhiteSpace(ItemName);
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
}
