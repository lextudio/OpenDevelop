using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.ToolWindows;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.SettingsEditor
{
	/// <summary>
	/// The .settings file editor, its SettingsSingleFileGenerator custom tools and its New File template, written against
	/// OpenDevelop.Extensibility (doc/technotes/extensibility-v2-design.md). In process: its settings model resolves
	/// System.Configuration and System.Drawing types and its code generator uses the IDE's CodeDom helpers.
	/// </summary>
	[Contribution]
	public sealed class SettingsExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.SettingsEditor", new Version(1, 0), "Daniel Grunwald", "Settings Editor", "Edits project settings"),
			RequiresInProcessHosting = true,
		};

		[Contribution]
		public static FileType SettingsFiles { get; } = new("ICSharpCode.SettingsEditor.Settings", "Settings", ".settings") {
			MimeType = "text/xml",
		};

		[Contribution]
		public static Templates SettingsTemplates { get; } = new("ICSharpCode.SettingsEditor.Templates", "Templates");
	}

	/// <summary>The settings grid a .settings file opens in.</summary>
	[Contribution]
	public sealed class SettingsDocumentEditor : DocumentEditor
	{
		static readonly System.Diagnostics.TraceSource Log = ExtensionLog.For(typeof(SettingsDocumentEditor).Assembly);

		public override DocumentEditorConfiguration DocumentEditorConfiguration => new("Settings editor", ".settings");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			var model = new SettingsEditorModel();
			model.Saved += (_, _) => _ = UpdateAppConfigAsync(model);
			return Task.FromResult(new RemoteUserControl(model, Xaml));
		}

		// As the legacy editor did on save: the settings' values go into the project's app.config, created and added to the
		// project when there is none and the file has settings.
		async Task UpdateAppConfigAsync(SettingsEditorModel model)
		{
			try {
				if (!model.TryGetDocument(out SettingsDocument document) || document.Entries.Count == 0 && !model.HasAppConfigEntries)
					return;
				ProjectSnapshot project = await FindProjectAsync(model.FilePath);
				if (project == null)
					return;
				string appConfig = project.Files.Select(f => f.FilePath)
					.FirstOrDefault(f => string.Equals(Path.GetFileName(f), "app.config", StringComparison.OrdinalIgnoreCase));
				if (appConfig == null) {
					if (document.Entries.Count == 0)
						return;
					appConfig = Path.Combine(Path.GetDirectoryName(project.Path)!, "App.config");
					if (!File.Exists(appConfig))
						File.WriteAllText(appConfig, AppConfigUpdater.EmptyAppConfig, new UTF8Encoding(true));
					await Extensibility.Workspaces().UpdateAsync(batch => batch.AddFile(project.Path, appConfig, "None"), CancellationToken.None);
				}
				XDocument config = XDocument.Load(appConfig, LoadOptions.PreserveWhitespace);
				AppConfigUpdater.Update(config, document, document.Entries);
				config.Save(appConfig, SaveOptions.DisableFormatting);
			} catch (Exception ex) {
				Log.Warn("Settings editor: could not update app.config for " + model.FilePath, ex);
			}
		}

		// The project that lists the file: the nearest folders first and one project at a time, because the copy of a
		// project's files is what takes long in a large solution.
		async Task<ProjectSnapshot> FindProjectAsync(string filePath)
		{
			var paths = await Extensibility.Workspaces().QueryProjectsAsync(projects => projects.Select(p => p.Path), CancellationToken.None);
			foreach (string path in paths.Where(p => !string.IsNullOrEmpty(p)).OrderByDescending(p => Holds(Path.GetDirectoryName(p), filePath) ? Path.GetDirectoryName(p)!.Length : -1)) {
				ProjectSnapshot project = (await Extensibility.Workspaces().QueryProjectByPathAsync(projects => projects, path, CancellationToken.None)).FirstOrDefault();
				if (project != null && project.Files.Any(f => string.Equals(f.FilePath, filePath, StringComparison.OrdinalIgnoreCase)))
					return project;
			}
			return null;
		}

		static bool Holds(string folder, string filePath)
			=> !string.IsNullOrEmpty(folder) && filePath.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

		const string Xaml = """
			<DockPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			           xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
			  <TextBlock x:Name="ErrorText" DockPanel.Dock="Top" Margin="6" Foreground="Firebrick" Text="{Binding Error}" />
			  <StackPanel DockPanel.Dock="Top" Orientation="Horizontal" Margin="6,0,6,6">
			    <Button x:Name="AddButton" Content="Add setting" Padding="8,2" Command="{Binding AddSetting}" />
			    <Button x:Name="RemoveButton" Content="Remove setting" Padding="8,2" Margin="6,0,0,0" Command="{Binding RemoveSetting}" />
			  </StackPanel>
			  <Grid DockPanel.Dock="Bottom" Margin="6" DataContext="{Binding SelectedSetting}">
			    <Grid.ColumnDefinitions>
			      <ColumnDefinition Width="Auto" />
			      <ColumnDefinition Width="*" />
			    </Grid.ColumnDefinitions>
			    <Grid.RowDefinitions>
			      <RowDefinition Height="Auto" />
			      <RowDefinition Height="Auto" />
			      <RowDefinition Height="Auto" />
			      <RowDefinition Height="Auto" />
			      <RowDefinition Height="Auto" />
			      <RowDefinition Height="Auto" />
			    </Grid.RowDefinitions>
			    <TextBlock Grid.Row="0" Text="Name:" Margin="0,2,8,2" VerticalAlignment="Center" />
			    <TextBox x:Name="NameBox" Grid.Row="0" Grid.Column="1" Margin="0,2" Text="{Binding Name, UpdateSourceTrigger=PropertyChanged}" />
			    <TextBlock Grid.Row="1" Text="Type:" Margin="0,2,8,2" VerticalAlignment="Center" />
			    <ComboBox x:Name="TypeBox" Grid.Row="1" Grid.Column="1" Margin="0,2" ItemsSource="{Binding TypeNames}" SelectedItem="{Binding Type}" />
			    <TextBlock Grid.Row="2" Text="Scope:" Margin="0,2,8,2" VerticalAlignment="Center" />
			    <ComboBox x:Name="ScopeBox" Grid.Row="2" Grid.Column="1" Margin="0,2" ItemsSource="{Binding Scopes}" SelectedItem="{Binding Scope}" />
			    <TextBlock Grid.Row="3" Text="Value:" Margin="0,2,8,2" VerticalAlignment="Center" />
			    <TextBox x:Name="ValueBox" Grid.Row="3" Grid.Column="1" Margin="0,2" Text="{Binding Value, UpdateSourceTrigger=PropertyChanged}" />
			    <TextBlock Grid.Row="4" Text="Description:" Margin="0,2,8,2" VerticalAlignment="Center" />
			    <TextBox x:Name="DescriptionBox" Grid.Row="4" Grid.Column="1" Margin="0,2" Text="{Binding Description, UpdateSourceTrigger=PropertyChanged}" />
			    <CheckBox x:Name="RoamingBox" Grid.Row="5" Grid.Column="1" Margin="0,2" Content="Roaming (user scope)" IsChecked="{Binding Roaming}" />
			  </Grid>
			  <DataGrid x:Name="SettingsGrid" Margin="6,0" AutoGenerateColumns="False" CanUserAddRows="False" CanUserDeleteRows="False"
			            IsReadOnly="True" SelectionMode="Single" ItemsSource="{Binding Settings}" SelectedItem="{Binding SelectedSetting}">
			    <DataGrid.Columns>
			      <DataGridTextColumn Header="Name" Width="200" MinWidth="200" Binding="{Binding Name}" />
			      <DataGridTextColumn Header="Type" Width="150" MinWidth="150" Binding="{Binding Type}" />
			      <DataGridTextColumn Header="Scope" Width="100" MinWidth="100" Binding="{Binding Scope}" />
			      <!-- The Value column fills what is left. The minimum widths keep the grid from squeezing the columns to fit a narrow view, so it scrolls sideways instead. -->
			      <DataGridTextColumn Header="Value" Width="*" MinWidth="150" Binding="{Binding Value}" />
			    </DataGrid.Columns>
			  </DataGrid>
			</DockPanel>
			""";
	}

	/// <summary>
	/// The editor's data context: the IDE gives it the file's text, it shows one <see cref="SettingRow"/> per setting,
	/// and any edit writes the whole file's text back (which makes the document dirty).
	/// </summary>
	public sealed class SettingsEditorModel : TextDocumentModel
	{
		SettingsDocument document;
		bool writing;
		string error = string.Empty;
		SettingRow selectedSetting;

		public SettingsEditorModel()
		{
			AddSetting = new AsyncCommand((_, _) => {
				if (document == null)
					return Task.CompletedTask;
				var entry = new SettingsEntry(SettingsTypes.Instance) { Type = typeof(string) };
				entry.Name = UniqueName();
				var row = new SettingRow(this, entry);
				Settings.Add(row);
				SelectedSetting = row;
				WriteText();
				return Task.CompletedTask;
			});
			RemoveSetting = new AsyncCommand((_, _) => {
				if (selectedSetting == null)
					return Task.CompletedTask;
				int index = Settings.IndexOf(selectedSetting);
				Settings.Remove(selectedSetting);
				SelectedSetting = Settings.Count == 0 ? null : Settings[Math.Min(index, Settings.Count - 1)];
				WriteText();
				return Task.CompletedTask;
			});
			PropertyChanged += (_, e) => {
				if (e.PropertyName == nameof(Text) && !writing)
					Parse();
			};
		}

		public ObservableCollection<SettingRow> Settings { get; } = new ObservableCollection<SettingRow>();

		public SettingRow SelectedSetting {
			get => selectedSetting;
			set => SetProperty(ref selectedSetting, value);
		}

		/// <summary>Why the text could not be shown as settings; empty when it could.</summary>
		public string Error {
			get => error;
			private set => SetProperty(ref error, value ?? string.Empty);
		}

		public AsyncCommand AddSetting { get; }

		public AsyncCommand RemoveSetting { get; }

		/// <summary>True after the file had settings: an app.config written for them must then be emptied too.</summary>
		internal bool HasAppConfigEntries { get; private set; }

		internal bool TryGetDocument(out SettingsDocument settingsDocument)
		{
			settingsDocument = document;
			return document != null;
		}

		void Parse()
		{
			Settings.Clear();
			SelectedSetting = null;
			try {
				var xml = new XmlDocument();
				xml.LoadXml(Text);
				document = new SettingsDocument(xml.DocumentElement, SettingsTypes.Instance);
				foreach (SettingsEntry entry in document.Entries)
					Settings.Add(new SettingRow(this, entry));
				HasAppConfigEntries |= document.Entries.Count > 0;
				SelectedSetting = Settings.FirstOrDefault();
				Error = string.Empty;
			} catch (Exception ex) when (ex is XmlException || ex is FormatException || ex is ArgumentException) {
				document = null;
				Error = "Not a settings file: " + ex.Message;
			}
		}

		string UniqueName()
		{
			for (int i = 1; ; i++) {
				string name = "Setting" + i;
				if (!Settings.Any(s => s.Name == name))
					return name;
			}
		}

		internal void WriteText()
		{
			if (document == null)
				return;
			document.Entries.Clear();
			document.Entries.AddRange(Settings.Select(s => s.Entry).Where(e => !string.IsNullOrEmpty(e.Name)));
			HasAppConfigEntries |= document.Entries.Count > 0;
			var builder = new StringBuilder();
			using (var writer = XmlWriter.Create(builder, new XmlWriterSettings { Indent = true, IndentChars = "  ", Encoding = Encoding.UTF8 })) {
				writer.WriteStartDocument();
				document.Save(writer);
				writer.WriteEndDocument();
			}
			// StringBuilder output declares utf-16; the file is UTF-8, as the legacy editor wrote it.
			string text = builder.ToString().Replace("encoding=\"utf-16\"", "encoding=\"utf-8\"");
			writing = true;
			try {
				Text = text;
			} finally {
				writing = false;
			}
		}
	}

	/// <summary>One setting, as the grid and the details below it edit it.</summary>
	public sealed class SettingRow : NotifyPropertyChangedObject
	{
		readonly SettingsEditorModel owner;
		string error = string.Empty;

		internal SettingRow(SettingsEditorModel owner, SettingsEntry entry)
		{
			this.owner = owner;
			Entry = entry;
		}

		internal SettingsEntry Entry { get; }

		public string[] TypeNames => SettingsTypes.Instance.Names.ToArray();

		public string[] Scopes => new[] { nameof(SettingScope.User), nameof(SettingScope.Application) };

		public string Name {
			get => Entry.Name ?? string.Empty;
			set => Edit(() => Entry.Name = value);
		}

		public string Type {
			get => Entry.WrappedSettingType;
			set => Edit(() => Entry.WrappedSettingType = value);
		}

		public string Scope {
			get => Entry.Scope.ToString();
			set => Edit(() => Entry.Scope = Enum.TryParse(value, out SettingScope scope) ? scope : SettingScope.User);
		}

		public string Value {
			get => Entry.SerializedValue;
			set => Edit(() => {
				string text = value ?? string.Empty;
				System.Type type = Entry.Type;
				// SettingsEntry converts lazily and swallows bad text; check it before taking it.
				if (type != null && type != typeof(string) && text.Length > 0) {
					var converter = System.ComponentModel.TypeDescriptor.GetConverter(type);
					if (converter.CanConvertFrom(typeof(string)))
						converter.ConvertFromInvariantString(text);
				}
				Entry.SerializedValue = text;
			});
		}

		public string Description {
			get => Entry.Description ?? string.Empty;
			set => Edit(() => Entry.Description = value);
		}

		public bool Roaming {
			get => Entry.Roaming;
			set => Edit(() => Entry.Roaming = value);
		}

		/// <summary>Why the last edit was refused (an empty name, a value its type cannot read); empty when it was taken.</summary>
		public string Error {
			get => error;
			private set => SetProperty(ref error, value ?? string.Empty);
		}

		void Edit(Action change)
		{
			try {
				change();
				Error = string.Empty;
			} catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is NotSupportedException || ex is InvalidOperationException || ex.InnerException is FormatException) {
				Error = ex.Message;
				return;
			}
			foreach (string property in new[] { nameof(Name), nameof(Type), nameof(Scope), nameof(Value), nameof(Description), nameof(Roaming) })
				RaiseNotifyPropertyChangedEvent(property);
			owner.WriteText();
		}
	}

	/// <summary>The SettingsSingleFileGenerator custom tool: the strongly typed, internal settings class.</summary>
	[Contribution]
	public sealed class SettingsSingleFileGenerator : CustomTool
	{
		public override CustomToolConfiguration CustomToolConfiguration => new("SettingsSingleFileGenerator", ".settings") {
			DefaultForNewFiles = true,
		};

		public override Task<CustomToolOutput> GenerateAsync(CustomToolInput input, CancellationToken cancellationToken)
			=> Task.Run(() => SettingsCustomTools.Generate(new SettingsCodeGeneratorTool(), input), cancellationToken);
	}

	/// <summary>The PublicSettingsSingleFileGenerator custom tool: the same class, public.</summary>
	[Contribution]
	public sealed class PublicSettingsSingleFileGenerator : CustomTool
	{
		public override CustomToolConfiguration CustomToolConfiguration => new("PublicSettingsSingleFileGenerator", ".settings");

		public override Task<CustomToolOutput> GenerateAsync(CustomToolInput input, CancellationToken cancellationToken)
			=> Task.Run(() => SettingsCustomTools.Generate(new PublicSettingsCodeGeneratorTool(), input), cancellationToken);
	}

	static class SettingsCustomTools
	{
		// As the legacy tool: only the item's own CustomToolNamespace replaces the file's GeneratedClassNamespace (not the
		// project's default namespace, which CustomToolInput.Namespace falls back to).
		internal static CustomToolOutput Generate(SettingsCodeGeneratorTool tool, CustomToolInput input)
		{
			string extension = string.IsNullOrEmpty(input.CodeFileExtension) ? SettingsCodeGeneratorTool.GetCodeFileExtension(input.ProjectLanguage) : input.CodeFileExtension;
			string text = tool.Generate(input.InputText, input.CustomToolNamespace, input.ProjectLanguage);
			return new CustomToolOutput(".Designer" + extension, text);
		}
	}
}
