#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>Opens a NuGet package: its only assembly, or the ones the user picks.</summary>
	static class OpenPackage
	{
		internal static async Task OpenAsync(OpenDevelopExtensibility extensibility, DecompiledCache cache, string packageFile, CancellationToken cancellationToken)
		{
			string message = StringParser.Parse("${res:AssemblyProjects.NoAssemblies}", new StringTagPair("Path", packageFile));
			IReadOnlyList<PackageAssembly>? assemblies = null;
			try {
				assemblies = await Task.Run(() => NuGetPackage.FindAssemblies(packageFile), cancellationToken).ConfigureAwait(false);
				if (assemblies.Count > 0) {
					var chosen = assemblies.Count == 1 ? assemblies : await ChooseAsync(extensibility, packageFile, assemblies, cancellationToken).ConfigureAwait(false);
					if (chosen.Count == 0)
						return;
					// Held until the assemblies are open: each holds it itself from then on.
					var (folder, use) = await Task.Run(() => cache.UseFolder(NuGetPackage.FolderNameFor(packageFile), packageFile), cancellationToken).ConfigureAwait(false);
					using var _ = use;
					var files = await Task.Run(() => NuGetPackage.Unpack(packageFile, chosen, folder, cancellationToken), cancellationToken).ConfigureAwait(false);
					// A native library has the extension of an assembly too.
					var managed = files.Where(OpenAssemblies.IsAssembly).ToArray();
					foreach (string file in managed)
						await OpenAssemblies.OpenAsync(file, remember: true).ConfigureAwait(false);
					if (managed.Length > 0)
						return;
				}
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or BadImageFormatException) {
				LoggingService.Warn("Could not open " + packageFile, ex);
				// What is wrong inside a file that is no package says nothing to the user.
				if (assemblies != null || ex is not InvalidDataException)
					message = ex.Message;
			}
			await extensibility.Shell().ShowPromptAsync(message, PromptOptions.ErrorConfirm, cancellationToken).ConfigureAwait(false);
		}

		static async Task<IReadOnlyCollection<PackageAssembly>> ChooseAsync(OpenDevelopExtensibility extensibility, string packageFile, IReadOnlyList<PackageAssembly> assemblies, CancellationToken cancellationToken)
		{
			var choice = new Choice { Items = assemblies.Select((item, index) => new Item { Assembly = item, IsChosen = index == 0 }).ToArray() };
			using var content = new RemoteUserControl(choice, Xaml);
			return await extensibility.Shell().ShowDialogAsync(content, Path.GetFileName(packageFile), DialogOption.OKCancel, cancellationToken).ConfigureAwait(false) == DialogResult.OK
				? choice.Items.Where(item => item.IsChosen).Select(item => item.Assembly).ToArray() : [];
		}

		public sealed class Choice
		{
			public string Message { get; } = StringParser.Parse("${res:AssemblyProjects.ChooseAssemblies}");
			public required IReadOnlyList<Item> Items { get; init; }
		}

		public sealed class Item : NotifyPropertyChangedObject
		{
			bool isChosen;
			internal required PackageAssembly Assembly { get; init; }
			public string Path => Assembly.Path;
			public bool IsChosen { get => isChosen; set => SetProperty(ref isChosen, value); }
		}

		// The path is a text of its own: as the content of a check box an underscore in it would be an access key.
		const string Xaml = """
			<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Margin="12" MinWidth="420">
				<Grid.RowDefinitions>
					<RowDefinition Height="Auto" />
					<RowDefinition Height="*" />
				</Grid.RowDefinitions>
				<TextBlock x:Name="MessageText" Text="{Binding Message}" Margin="0,0,0,8" />
				<ScrollViewer Grid.Row="1" MaxHeight="360" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Auto">
					<ItemsControl x:Name="AssemblyList" ItemsSource="{Binding Items}">
						<ItemsControl.ItemTemplate>
							<DataTemplate>
								<CheckBox IsChecked="{Binding IsChosen, Mode=TwoWay}" Margin="0,3">
									<TextBlock Text="{Binding Path, Mode=OneWay}" />
								</CheckBox>
							</DataTemplate>
						</ItemsControl.ItemTemplate>
					</ItemsControl>
				</ScrollViewer>
			</Grid>
			""";
	}
}
