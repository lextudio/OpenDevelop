#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using Microsoft.Win32;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.Publishing.Signing
{
	/// <summary>Tools &gt; Options &gt; Tools &gt; Android Signing.</summary>
	[Contribution]
	public sealed class AndroidSigningOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new("${res:Publishing.Android.Signing}") {
			ParentCategory = KnownSettingCategories.Tools,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken) => Task.FromResult(new RemoteUserControl(new SigningOptionsModel(
			() => AndroidSigningKeys.All.Select(key => new SigningRow(key.ToString(), StateOf(key), key, true)), () => SigningKeyWindow.AskForAndroid(null), BackUp, row => AndroidSigningKeys.Remove((AndroidSigningKey)row.Item),
			"Key.AddAndroid", "Key.SaveCopy", "Android.OptionsHint"), SigningOptionsModel.Xaml));

		static string StateOf(AndroidSigningKey key)
		{
			string state = key.File;
			if (!File.Exists(key.File))
				state += " · " + SigningOptionsModel.Text("Key.FileMissing");
			else if (key.Expires is { } expires)
				state += " · " + SigningOptionsModel.Expiry(expires);
			return key.HasPasswords ? state : state + " · " + SigningOptionsModel.Text("Key.NotKept");
		}

		static void BackUp(SigningRow row)
		{
			var key = (AndroidSigningKey)row.Item;
			if (SigningOptionsModel.AskForFile(Path.GetFileName(key.File), "(*.*)|*.*") is { } copy && !FileUtility.IsEqualFileName(copy, key.File))
				File.Copy(key.File, copy, true);
		}
	}

	/// <summary>Tools &gt; Options &gt; Tools &gt; Windows Signing.</summary>
	[Contribution]
	public sealed class WindowsSigningOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new("${res:Publishing.Msix.Signing}") {
			ParentCategory = KnownSettingCategories.Tools,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken) => Task.FromResult(!OperatingSystem.IsWindows()
			? new RemoteUserControl(new OptionsPageModel(), OtherSystemXaml)
			: new RemoteUserControl(new SigningOptionsModel(() => WindowsCertificates.Find().Select(certificate => new SigningRow(certificate.Name, StateOf(certificate), certificate, certificate.File != null)),
				() => SigningKeyWindow.AskForWindows(null), Save, row => WindowsCertificates.Delete((WindowsCertificate)row.Item), "Key.AddWindows", "Key.SavePublic", "Msix.OptionsHint", "Msix.DeleteQuestion"), SigningOptionsModel.Xaml));

		const string OtherSystemXaml = """
			<TextBlock xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:core="http://icsharpcode.net/sharpdevelop/core"
			           Margin="8" TextWrapping="Wrap" Foreground="{DynamicResource Foreground}" Text="{core:Localize Publishing.Msix.OnlyWindows}" />
			""";

		static string StateOf(WindowsCertificate certificate) =>
			SigningOptionsModel.Expiry(certificate.Expires) + (certificate.IsSelfSigned ? " · " + SigningOptionsModel.Text("Msix.SelfSigned") : "");

		static void Save(SigningRow row)
		{
			var certificate = (WindowsCertificate)row.Item;
			if (WindowsCertificates.ReadPublicPart(certificate) is { } data && SigningOptionsModel.AskForFile(certificate.Name + ".cer", "(*.cer)|*.cer") is { } file)
				File.WriteAllBytes(file, data);
		}
	}

	/// <summary>A key or certificate in a page's list.</summary>
	public sealed class SigningRow
	{
		internal SigningRow(string name, string state, object item, bool canRemove)
		{
			Name = name;
			State = state;
			Item = item;
			RemoveVisibility = canRemove ? "Visible" : "Collapsed";
		}

		internal object Item { get; }
		public string Name { get; }
		public string State { get; }
		public string RemoveVisibility { get; }
		public AsyncCommand? SaveCommand { get; internal set; }
		public AsyncCommand? RemoveCommand { get; internal set; }
	}

	/// <summary>A list of what can sign. All changes are made at once, not with the Options dialog.</summary>
	public sealed class SigningOptionsModel : OptionsPageModel
	{
		readonly Func<IEnumerable<SigningRow>> read;

		internal SigningOptionsModel(Func<IEnumerable<SigningRow>> read, Func<string?> add, Action<SigningRow> save, Action<SigningRow> remove, string addText, string saveText, string hint, string removeQuestion = "Key.RemoveQuestion")
		{
			this.read = read;
			AddText = Text(addText);
			SaveText = Text(saveText);
			Hint = Text(hint);
			AddCommand = Create(() => {
				if (add() != null)
					Load();
			});
			this.save = save;
			this.remove = remove;
			this.removeQuestion = removeQuestion;
			Load();
		}

		readonly Action<SigningRow> save;
		readonly Action<SigningRow> remove;
		readonly string removeQuestion;

		internal static string Text(string name) => StringParser.Parse("${res:Publishing." + name + "}");

		internal static string Expiry(DateTimeOffset expires) => string.Format(Text(expires > DateTimeOffset.Now ? "Key.Expires" : "Key.Expired"), expires.LocalDateTime.ToString("d", CultureInfo.CurrentCulture));

		internal static string? AskForFile(string name, string filter)
		{
			var dialog = new SaveFileDialog { FileName = string.Join("-", name.Split(Path.GetInvalidFileNameChars())), Filter = filter };
			return dialog.ShowDialog() == true ? dialog.FileName : null;
		}

		public ObservableCollection<SigningRow> Rows { get; } = new();
		public string AddText { get; }
		public string SaveText { get; }
		public string Hint { get; }
		public AsyncCommand AddCommand { get; }

		static AsyncCommand Create(Action action) => new(async (_, _) => await SD.MainThread.InvokeAsync(() => {
			try {
				action();
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) {
				SD.MessageService.ShowError(ex.Message);
			}
		}).ConfigureAwait(false));

		void Load()
		{
			Rows.Clear();
			foreach (var row in read()) {
				row.SaveCommand = Create(() => save(row));
				row.RemoveCommand = Create(() => {
					if (!SD.MessageService.AskQuestion(string.Format(Text(removeQuestion), row.Name), Text("Key.Remove")))
						return;
					remove(row);
					Load();
				});
				Rows.Add(row);
			}
		}

		internal const string Xaml = """
			<ScrollViewer xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			              xmlns:core="http://icsharpcode.net/sharpdevelop/core"
			              VerticalScrollBarVisibility="Auto" Foreground="{DynamicResource Foreground}">
			  <ScrollViewer.Resources>
			    <Style x:Key="IconButton" TargetType="{x:Type Button}">
			      <Setter Property="Padding" Value="3" />
			      <Setter Property="Background" Value="Transparent" />
			      <Setter Property="BorderBrush" Value="Transparent" />
			      <Setter Property="VerticalAlignment" Value="Center" />
			      <Setter Property="AutomationProperties.Name" Value="{Binding ToolTip, RelativeSource={RelativeSource Self}}" />
			    </Style>
			    <Style x:Key="Icon" TargetType="{x:Type Image}">
			      <Setter Property="Width" Value="16" />
			      <Setter Property="Height" Value="16" />
			    </Style>
			  </ScrollViewer.Resources>
			  <StackPanel Margin="8">
			    <DockPanel Margin="0,0,0,4">
			      <Button x:Name="SigningAdd" DockPanel.Dock="Right" Style="{StaticResource IconButton}" ToolTip="{Binding AddText}" Command="{Binding AddCommand}">
			        <Image Source="{core:GetBitmap Icons.16x16.Add}" Style="{StaticResource Icon}" />
			      </Button>
			      <TextBlock FontWeight="Bold" VerticalAlignment="Center" Text="{core:Localize Publishing.Key.List}" />
			    </DockPanel>
			    <ItemsControl x:Name="SigningRows" ItemsSource="{Binding Rows}">
			      <ItemsControl.ItemTemplate>
			        <DataTemplate>
			          <DockPanel Margin="0,4">
			            <Button DockPanel.Dock="Right" Style="{StaticResource IconButton}" ToolTip="{core:Localize Publishing.Key.Remove}" Command="{Binding RemoveCommand}" Visibility="{Binding RemoveVisibility}">
			              <Image Source="{core:GetBitmap Icons.16x16.Delete}" Style="{StaticResource Icon}" />
			            </Button>
			            <Button DockPanel.Dock="Right" Style="{StaticResource IconButton}" ToolTip="{Binding DataContext.SaveText, RelativeSource={RelativeSource AncestorType={x:Type ItemsControl}}}" Command="{Binding SaveCommand}">
			              <Image Source="{core:GetBitmap Icons.16x16.SaveAs}" Style="{StaticResource Icon}" />
			            </Button>
			            <StackPanel>
			              <TextBlock TextWrapping="Wrap" Text="{Binding Name}" />
			              <TextBlock Opacity="0.7" TextWrapping="Wrap" Text="{Binding State}" />
			            </StackPanel>
			          </DockPanel>
			        </DataTemplate>
			      </ItemsControl.ItemTemplate>
			    </ItemsControl>
			    <TextBlock Opacity="0.7" TextWrapping="Wrap" Margin="0,8,0,0" Text="{Binding Hint}" />
			  </StackPanel>
			</ScrollViewer>
			""";
	}
}
