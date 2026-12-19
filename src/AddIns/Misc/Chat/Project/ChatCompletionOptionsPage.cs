using System.Collections.ObjectModel;
using System.Diagnostics;
using OpenDevelop.Chat.Sessions;
using OpenDevelop.Chat.ViewModels;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Chat;

/// <summary>
/// Tools &gt; Options &gt; Text Editor &gt; AI Completion: which agent and model write the editor's suggestions. By default
/// the Chat window's; turned off, the user picks another agent and model here. Whether completion is on, and when it is
/// requested, are the editor's own options (Text Editor &gt; General).
/// </summary>
[Contribution]
public sealed class ChatCompletionOptionsPage : OptionsPage
{
	internal static readonly Setting<bool> UseChatModelSetting = Setting.Boolean("Chat.Completion.UseChatModel", "%OpenDevelop.Chat.Setting.UseChatModel%", true);
	internal static readonly Setting<string> ProviderSetting = Setting.String("Chat.Completion.Provider", "%OpenDevelop.Chat.Setting.CompletionAgent%", string.Empty);
	internal static readonly Setting<string> ModelSetting = Setting.String("Chat.Completion.Model", "%OpenDevelop.Chat.Setting.CompletionModel%", string.Empty);

	public override OptionsPageConfiguration OptionsPageConfiguration => new("%OpenDevelop.Chat.AICompletion%") {
		ParentCategory = KnownSettingCategories.TextEditor,
	};

	public override async Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
	{
		var settings = Extensibility.Settings();
		await ChatStrings.LoadAsync(Extensibility, cancellationToken);
		await ChatAgents.LoadAsync(Extensibility, cancellationToken);
		var model = new ChatCompletionOptionsModel(id => ChatAgents.GetAsync(Extensibility, id, CancellationToken.None));
		string chatId = await settings.ReadEffectiveValueAsync(ChatToolWindow.ProviderSetting, cancellationToken);
		string chatModel = await settings.ReadEffectiveValueAsync(ChatAgentSettings.Model(chatId), cancellationToken);
		await model.LoadAsync(
			chatId,
			chatModel,
			await settings.ReadEffectiveValueAsync(UseChatModelSetting, cancellationToken),
			await settings.ReadEffectiveValueAsync(ProviderSetting, cancellationToken),
			await settings.ReadEffectiveValueAsync(ModelSetting, cancellationToken));
		model.Saved += (_, _) => {
			_ = settings.WriteValueAsync(UseChatModelSetting, model.UseChatModel, CancellationToken.None);
			_ = settings.WriteValueAsync(ProviderSetting, model.SelectedAgentId, CancellationToken.None);
			_ = settings.WriteValueAsync(ModelSetting, model.ModelValue, CancellationToken.None);
		};
		return new RemoteUserControl(model, Xaml);
	}

	internal const string Xaml = """
		<UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
		             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
		             xmlns:core="http://icsharpcode.net/sharpdevelop/core">
			<StackPanel Margin="8">
				<CheckBox x:Name="UseChatModelBox"
				          IsChecked="{Binding UseChatModel}"
				          Content="{core:Localize OpenDevelop.Chat.Options.UseChatModel}" />
				<TextBlock x:Name="ChatModelText"
				           Margin="20,4,0,0"
				           Opacity="0.7"
				           TextWrapping="Wrap"
				           Text="{Binding ChatSummary}" />
				<Grid Margin="20,10,0,0" IsEnabled="{Binding PickOwnModel}">
					<Grid.ColumnDefinitions>
						<ColumnDefinition Width="Auto" />
						<ColumnDefinition Width="260" />
					</Grid.ColumnDefinitions>
					<Grid.RowDefinitions>
						<RowDefinition Height="Auto" />
						<RowDefinition Height="Auto" />
					</Grid.RowDefinitions>
					<TextBlock Text="{core:Localize OpenDevelop.Chat.Options.Agent}" VerticalAlignment="Center" Margin="0,0,8,4" />
					<ComboBox x:Name="AgentList"
					          Grid.Column="1"
					          Margin="0,0,0,4"
					          ItemsSource="{Binding Agents}"
					          SelectedItem="{Binding SelectedAgent}" />
					<TextBlock Grid.Row="1" Text="{core:Localize OpenDevelop.Chat.Options.Model}" VerticalAlignment="Center" Margin="0,0,8,0" />
					<ComboBox x:Name="ModelList"
					          Grid.Row="1"
					          Grid.Column="1"
					          IsEditable="True"
					          ItemsSource="{Binding Models}"
					          Text="{Binding Model, UpdateSourceTrigger=PropertyChanged}"
					          ToolTip="{core:Localize OpenDevelop.Chat.Options.Model.ToolTip}" />
				</Grid>
				<StackPanel Orientation="Horizontal" Margin="0,14,0,0">
					<Button x:Name="TestButton"
					        Content="{core:Localize OpenDevelop.Chat.Options.Test}"
					        MinWidth="80"
					        Command="{Binding TestCommand}"
					        ToolTip="{core:Localize OpenDevelop.Chat.Options.Test.ToolTip}" />
					<TextBlock x:Name="TestResultText"
					           Margin="10,0,0,0"
					           VerticalAlignment="Center"
					           TextWrapping="Wrap"
					           Text="{Binding TestResult}" />
				</StackPanel>
				<TextBlock Margin="0,14,0,0"
				           Opacity="0.7"
				           TextWrapping="Wrap"
				           Text="{core:Localize OpenDevelop.Chat.Options.Hint}" />
			</StackPanel>
		</UserControl>
		""";
}

/// <summary>The AI Completion page's state; the settings are written when the user accepts the Options dialog.</summary>
public sealed class ChatCompletionOptionsModel : OptionsPageModel
{
	const string SampleFile = "Sample.cs";
	const string SampleText = "static class Numbers\n{\n\tstatic int Add(int a, int b)\n\t{\n\t\t\n\t}\n}\n";

	readonly object gate = new();
	readonly Dictionary<string, Task<IReadOnlyList<ChatModelChoice>>> lists = new(StringComparer.Ordinal);
	ObservableCollection<string> models = new() { ChatSessionBrowserViewModel.DefaultModelLabel };
	string chatId = string.Empty;
	string chatModel = string.Empty;
	bool useChatModel = true;
	string selectedAgent = string.Empty;
	string model = ChatSessionBrowserViewModel.DefaultModelLabel;
	string testResult = string.Empty;

	readonly Func<string, Task<IChatSessionProvider?>> getAgent;

	internal ChatCompletionOptionsModel(Func<string, Task<IChatSessionProvider?>> getAgent)
	{
		this.getAgent = getAgent;
		TestCommand = new AsyncCommand((_, cancellationToken) => TestAsync(cancellationToken));
	}

	public ObservableCollection<string> Agents { get; } = new(ChatAgents.All.Select(agent => agent.DisplayName));

	/// <summary>The chosen agent's models; replaced as a whole, as the Chat window's list is.</summary>
	public ObservableCollection<string> Models {
		get => models;
		private set => SetProperty(ref models, value);
	}

	public AsyncCommand TestCommand { get; }

	public bool UseChatModel {
		get => useChatModel;
		set {
			if (SetProperty(ref useChatModel, value))
				RaiseNotifyPropertyChangedEvent(nameof(PickOwnModel));
		}
	}

	public bool PickOwnModel => !UseChatModel;

	/// <summary>What completion uses while it follows the Chat window, and when to change that.</summary>
	public string ChatSummary
		=> ChatStrings.Format("Options.Summary", ChatAgents.DisplayName(chatId), chatModel.Length == 0 ? ChatStrings.Text("Options.ItsDefaultModel") : chatModel);

	public string SelectedAgent {
		get => selectedAgent;
		set {
			if (SetProperty(ref selectedAgent, value ?? string.Empty))
				_ = LoadModelsAsync();
		}
	}

	internal string SelectedAgentId => ChatAgents.All.FirstOrDefault(agent => agent.DisplayName == SelectedAgent).Id ?? string.Empty;

	public string Model {
		get => model;
		set => SetProperty(ref model, string.IsNullOrWhiteSpace(value) ? ChatSessionBrowserViewModel.DefaultModelLabel : value.Trim());
	}

	/// <summary>The model as stored: empty for the agent's default.</summary>
	internal string ModelValue => Model == ChatSessionBrowserViewModel.DefaultModelLabel ? string.Empty : Model;

	public string TestResult {
		get => testResult;
		private set => SetProperty(ref testResult, value);
	}

	internal async Task LoadAsync(string chatId, string chatModel, bool useChatModel, string completionId, string completionModel)
	{
		this.chatId = chatId;
		this.chatModel = chatModel?.Trim() ?? string.Empty;
		UseChatModel = useChatModel;
		RaiseNotifyPropertyChangedEvent(nameof(ChatSummary));
		// Unticking starts from the chat's own agent and model, so nothing changes until the user picks.
		string agentId = string.IsNullOrWhiteSpace(completionId) ? chatId : completionId;
		selectedAgent = ChatAgents.DisplayName(agentId);
		RaiseNotifyPropertyChangedEvent(nameof(SelectedAgent));
		Model = string.IsNullOrWhiteSpace(completionId) ? this.chatModel : completionModel;
		await LoadModelsAsync();
	}

	async Task LoadModelsAsync()
	{
		string id = SelectedAgentId;
		Task<IReadOnlyList<ChatModelChoice>> loading;
		lock (gate) {
			if (!lists.TryGetValue(id, out loading!)) {
				loading = ListAsync(id);
				lists[id] = loading;
			}
		}
		var list = await loading.ConfigureAwait(false);
		if (id != SelectedAgentId)
			return;
		Models = new ObservableCollection<string>(ChatSessionBrowserViewModel.ModelItems(list, Model));
		RaiseNotifyPropertyChangedEvent(nameof(Model));
	}

	async Task<IReadOnlyList<ChatModelChoice>> ListAsync(string id)
	{
		try {
			return await getAgent(id).ConfigureAwait(false) is IChatModelProvider agent ? await agent.ListModelsAsync().ConfigureAwait(false) : Array.Empty<ChatModelChoice>();
		} catch (Exception) {
			return Array.Empty<ChatModelChoice>();
		}
	}

	/// <summary>Completes a small sample with the page's current choice (saved or not) and shows the time it took.</summary>
	async Task TestAsync(CancellationToken cancellationToken)
	{
		var (id, chosen) = ChatCompletionRouting.Resolve(UseChatModel, chatId, chatModel, SelectedAgentId, ModelValue);
		string who = ChatAgents.DisplayName(id) + " · " + (chosen ?? ChatStrings.Text("Options.DefaultModel"));
		if (await getAgent(id) is not IChatInlineCompletionProvider agent) {
			TestResult = ChatStrings.Text("Options.NoAgent");
			return;
		}
		TestResult = ChatStrings.Format("Options.Asking", who);
		var watch = Stopwatch.StartNew();
		try {
			int caret = SampleText.IndexOf("\t\t\n\t}", StringComparison.Ordinal) + 2;
			string path = Path.Combine(Path.GetTempPath(), SampleFile);
			string? answer = await agent.GetInlineCompletionAsync(new ChatInlineCompletionRequest(path, SampleText, caret, chosen), cancellationToken);
			TestResult = answer == null
				? ChatStrings.Format("Options.NoSuggestion", who, watch.Elapsed.TotalSeconds)
				: ChatStrings.Format("Options.Answered", who, watch.Elapsed.TotalSeconds, answer.Trim().ReplaceLineEndings(" "));
		} catch (OperationCanceledException) {
			TestResult = ChatStrings.Text("Options.Cancelled");
		} catch (Exception ex) {
			TestResult = ChatStrings.Format("Options.Failed", who, watch.Elapsed.TotalSeconds, ex.Message);
		}
	}
}
