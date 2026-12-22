using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Chat;

/// <summary>
/// Tools &gt; Options &gt; Tools &gt; MCP Servers: the user's own MCP servers, which every agent of the Chat window gets, and
/// what the open solution's <c>.mcp.json</c> adds to them.
/// </summary>
[Contribution]
public sealed class ChatMcpOptionsPage : OptionsPage
{
	/// <summary>The list in the <c>.mcp.json</c> format (<see cref="ChatMcpServers"/>).</summary>
	internal static readonly Setting<string> ServersSetting = Setting.String("Chat.McpServers", "%OpenDevelop.Chat.Mcp.Title%", string.Empty);

	public override OptionsPageConfiguration OptionsPageConfiguration => new("%OpenDevelop.Chat.Mcp.Title%") {
		ParentCategory = KnownSettingCategories.Tools,
	};

	public override async Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
	{
		var settings = Extensibility.Settings();
		await ChatStrings.LoadAsync(Extensibility, cancellationToken);
		var (directory, isTrusted) = await ChatAgentContexts.GetSolutionFolderAsync(Extensibility, cancellationToken);
		var model = new ChatMcpOptionsModel(
			await settings.ReadEffectiveValueAsync(ServersSetting, cancellationToken),
			directory == null ? Array.Empty<string>() : ChatMcpServers.FindRepositoryFiles(directory),
			isTrusted);
		model.Saved += (_, _) => {
			if (model.HasChanges)
				_ = settings.WriteValueAsync(ServersSetting, model.ToJson(), CancellationToken.None);
		};
		return new RemoteUserControl(model, Xaml);
	}

	internal const string Xaml = """
		<UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
		             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
		             xmlns:core="http://icsharpcode.net/sharpdevelop/core">
			<DockPanel Margin="8">
				<TextBlock DockPanel.Dock="Top"
				           Margin="0,0,0,10"
				           TextWrapping="Wrap"
				           Text="{core:Localize OpenDevelop.Chat.Mcp.Hint}" />
				<TextBlock x:Name="McpRepositoryText"
				           DockPanel.Dock="Bottom"
				           Margin="0,10,0,0"
				           Opacity="0.7"
				           TextWrapping="Wrap"
				           Text="{Binding RepositoryText}" />
				<Grid>
					<Grid.ColumnDefinitions>
						<ColumnDefinition Width="170" />
						<ColumnDefinition Width="*" />
					</Grid.ColumnDefinitions>
					<DockPanel Margin="0,0,10,0">
						<StackPanel DockPanel.Dock="Bottom" Orientation="Horizontal" Margin="0,6,0,0">
							<Button x:Name="McpAddButton"
							        MinWidth="70"
							        Content="{core:Localize OpenDevelop.Chat.Mcp.Add}"
							        Command="{Binding AddCommand}" />
							<Button x:Name="McpRemoveButton"
							        MinWidth="70"
							        Margin="6,0,0,0"
							        Content="{core:Localize OpenDevelop.Chat.Mcp.Remove}"
							        Command="{Binding RemoveCommand}" />
						</StackPanel>
						<ListBox x:Name="McpServerList"
						         MinHeight="180"
						         ItemsSource="{Binding Servers}"
						         SelectedItem="{Binding SelectedServer}">
							<ListBox.ItemTemplate>
								<DataTemplate>
									<TextBlock Text="{Binding Name}" />
								</DataTemplate>
							</ListBox.ItemTemplate>
						</ListBox>
					</DockPanel>
					<StackPanel Grid.Column="1" IsEnabled="{Binding HasSelection}">
						<CheckBox x:Name="McpEnabledBox"
						          IsChecked="{Binding IsServerEnabled}"
						          Content="{core:Localize OpenDevelop.Chat.Mcp.Enabled}" />
						<TextBlock Margin="0,10,0,2" Text="{core:Localize OpenDevelop.Chat.Mcp.Name}" />
						<TextBox x:Name="McpNameBox" Text="{Binding ServerName, UpdateSourceTrigger=PropertyChanged}" />
						<TextBlock Margin="0,10,0,2" Text="{core:Localize OpenDevelop.Chat.Mcp.Target}" />
						<TextBox x:Name="McpTargetBox" Text="{Binding ServerTarget, UpdateSourceTrigger=PropertyChanged}" />
						<TextBlock Margin="0,10,0,2" TextWrapping="Wrap" Text="{core:Localize OpenDevelop.Chat.Mcp.Variables}" />
						<TextBox x:Name="McpVariablesBox"
						         Height="70"
						         AcceptsReturn="True"
						         VerticalScrollBarVisibility="Auto"
						         Text="{Binding ServerVariables, UpdateSourceTrigger=PropertyChanged}" />
						<TextBlock x:Name="McpProblemText"
						           Margin="0,8,0,0"
						           TextWrapping="Wrap"
						           Text="{Binding Problem}" />
					</StackPanel>
				</Grid>
			</DockPanel>
		</UserControl>
		""";
}
