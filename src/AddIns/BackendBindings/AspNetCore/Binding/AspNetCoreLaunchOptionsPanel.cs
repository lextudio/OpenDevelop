using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.SharpDevelop;
using ICSharpCode.Core;
using ICSharpCode.AspNetCore;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.AspNetCore.AddIn
{
	/// <summary>Code-only options panel so this small addin does not add another XAML build surface.</summary>
	public sealed class AspNetCoreLaunchOptionsPanel : ProjectOptionPanel
	{
		readonly ComboBox profile = new() { MinWidth = 260 };
		readonly TextBox applicationUrl = new() { MinWidth = 360 };
		readonly TextBox launchUrl = new() { MinWidth = 360 };
		readonly CheckBox launchBrowser = new() { Content = Text("LaunchBrowser") };
		readonly CheckBox requestStartPage = new() { Margin = new Thickness(0, 8, 0, 0), Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Text("RequestStartPage") } };
		readonly TextBlock certificateStatus = new() { Margin = new Thickness(0, 5, 0, 5), TextWrapping = TextWrapping.Wrap };
		readonly Button checkCertificate = new() { Content = Text("CheckCertificate"), MinWidth = 170, Margin = new Thickness(0, 0, 8, 0) };
		readonly Button trustCertificate = new() { Content = Text("TrustCertificate"), MinWidth = 180 };
		AspNetCoreLaunchProfileProvider provider;
		string savedProfile;

		public AspNetCoreLaunchOptionsPanel()
		{
			HeaderVisibility = Visibility.Collapsed;
			var panel = new StackPanel { Margin = new Thickness(16) };
			panel.Children.Add(Label(Text("Profile")));
			panel.Children.Add(profile);
			panel.Children.Add(Label(Text("ApplicationUrls")));
			panel.Children.Add(applicationUrl);
			panel.Children.Add(Label(Text("LaunchUrl")));
			panel.Children.Add(launchUrl);
			panel.Children.Add(launchBrowser);
			panel.Children.Add(requestStartPage);
			panel.Children.Add(new TextBlock { Margin = new Thickness(20, 2, 0, 0), TextWrapping = TextWrapping.Wrap, Text = Text("RequestStartPage.Hint") });
			panel.Children.Add(Label(Text("Certificate")));
			panel.Children.Add(certificateStatus);
			var certificateButtons = new WrapPanel();
			certificateButtons.Children.Add(checkCertificate);
			certificateButtons.Children.Add(trustCertificate);
			panel.Children.Add(certificateButtons);
			panel.Children.Add(new TextBlock {
				Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap,
				Text = Text("OtherSettings")
			});
			Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
			profile.SelectionChanged += (_, _) => { LoadSelectedProfile(); IsDirty = true; };
			applicationUrl.TextChanged += (_, _) => IsDirty = true;
			launchUrl.TextChanged += (_, _) => IsDirty = true;
			launchBrowser.Checked += (_, _) => IsDirty = requestStartPage.IsEnabled = true;
			launchBrowser.Unchecked += (_, _) => { requestStartPage.IsEnabled = false; IsDirty = true; };
			requestStartPage.Checked += (_, _) => IsDirty = true;
			requestStartPage.Unchecked += (_, _) => IsDirty = true;
			checkCertificate.Click += async (_, _) => await CheckCertificateAsync();
			trustCertificate.Click += async (_, _) => await TrustCertificateAsync();
		}

		static string Text(string name) => SD.ResourceService.GetString("AspNetCore.LaunchOptions." + name);

		static TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(0, 10, 0, 3) };

		protected override void Load(MSBuildBasedProject project, string configuration, string platform)
		{
			base.Load(project, configuration, platform);
			var projectFile = project.FileName.ToString();
			var defaultNamespace = project.GetEvaluatedProperty("RootNamespace") ?? project.GetEvaluatedProperty("AssemblyName") ?? Path.GetFileNameWithoutExtension(projectFile);
			provider = new AspNetCoreLaunchProfileProvider(Path.GetDirectoryName(projectFile), defaultNamespace);
			provider.LoadLaunchSettings();
			profile.ItemsSource = provider.Profiles.Select(p => p.Name).ToArray();
			var selected = project.GetEvaluatedProperty("AspNetCoreLaunchProfile");
			profile.SelectedItem = provider.Profiles.Any(p => p.Name == selected) ? selected : provider.GetProfile()?.Name;
			savedProfile = profile.SelectedItem as string;
			LoadSelectedProfile();
			requestStartPage.IsEnabled = launchBrowser.IsChecked == true;
			requestStartPage.IsChecked = AspNetCoreProjectBehavior.RequestsPage(project);
			IsDirty = false;
			certificateStatus.Text = Text(SelectedProfileUsesHttps() ? "NotChecked" : "NoHttps");
		}

		bool SelectedProfileUsesHttps() => provider != null && profile.SelectedItem is string name &&
			provider.Profiles.FirstOrDefault(p => p.Name == name)?.ApplicationUrl
				.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
				.Any(url => url.TrimStart().StartsWith("https://", StringComparison.OrdinalIgnoreCase)) == true;

		async System.Threading.Tasks.Task CheckCertificateAsync()
		{
			if (!SelectedProfileUsesHttps()) {
				certificateStatus.Text = Text("NoHttps");
				return;
			}
			await RunCertificateOperationAsync(() => AspNetCoreDevCertificate.CheckAsync());
		}

		async System.Threading.Tasks.Task TrustCertificateAsync()
		{
			if (!SelectedProfileUsesHttps()) {
				certificateStatus.Text = Text("NoHttps");
				return;
			}
			if (!SD.MessageService.AskQuestion(Text("TrustQuestion")))
				return;
			await RunCertificateOperationAsync(() => AspNetCoreDevCertificate.TrustAsync());
		}

		async System.Threading.Tasks.Task RunCertificateOperationAsync(Func<System.Threading.Tasks.Task<AspNetCoreDevCertificateResult>> operation)
		{
			checkCertificate.IsEnabled = trustCertificate.IsEnabled = false;
			certificateStatus.Text = Text("Checking");
			try {
				var result = await operation();
				certificateStatus.Text = result.Status switch {
					AspNetCoreDevCertificateStatus.Trusted => Text("CertificateTrusted"),
					AspNetCoreDevCertificateStatus.Untrusted => Text("CertificateUntrusted"),
					AspNetCoreDevCertificateStatus.Missing => Text("CertificateMissing"),
					_ => result.Message // of the dotnet command
				};
				if (result.Status == AspNetCoreDevCertificateStatus.Error)
					SD.MessageService.ShowError(result.Message);
			} catch (Exception ex) {
				certificateStatus.Text = Text("CertificateFailed");
				SD.MessageService.ShowError(ex.Message);
			} finally {
				checkCertificate.IsEnabled = trustCertificate.IsEnabled = true;
			}
		}

		void LoadSelectedProfile()
		{
			if (provider == null || profile.SelectedItem is not string name) return;
			var selected = provider.Profiles.FirstOrDefault(p => p.Name == name);
			if (selected == null) return;
			applicationUrl.Text = selected.ApplicationUrl;
			launchUrl.Text = selected.LaunchUrl;
			launchBrowser.IsChecked = selected.LaunchBrowser;
			certificateStatus.Text = Text(SelectedProfileUsesHttps() ? "NotChecked" : "NoHttps");
		}

		protected override bool Save(MSBuildBasedProject project, string configuration, string platform)
		{
			if (provider != null && profile.SelectedItem is string name) {
				SaveProfile(provider, name, applicationUrl.Text, launchUrl.Text, launchBrowser.IsChecked == true);
				if (name != savedProfile) {
					project.SetProperty("AspNetCoreLaunchProfile", name);
					savedProfile = name;
				}
			}
			bool requests = requestStartPage.IsChecked == true;
			// A choice of this user, so not in the project file, and nothing is written for the default.
			if (requests != AspNetCoreProjectBehavior.RequestsPage(project))
				project.SetProperty(configuration, platform, AspNetCoreProjectBehavior.RequestStartPageProperty, requests ? "true" : null, PropertyStorageLocations.UserFile | PropertyStorageLocations.Base, true);
			return base.Save(project, configuration, platform);
		}

		/// <summary>Writes the values that differ from the profile's own; the rest of the file stays as it is, order and comments included.</summary>
		internal static void SaveProfile(AspNetCoreLaunchProfileProvider provider, string name, string applicationUrl, string launchUrl, bool launchBrowser)
		{
			var saved = provider.Profiles.First(p => p.Name == name);
			if (applicationUrl == saved.ApplicationUrl && launchUrl == saved.LaunchUrl && launchBrowser == saved.LaunchBrowser)
				return;
			if (!File.Exists(provider.LaunchSettingsJsonPath)) {
				provider.UpdateProfile(name, applicationUrl, launchUrl, launchBrowser);
				provider.SaveLaunchSettings();
				return;
			}
			string text = LaunchSettingsEditor.ReadFile(provider.LaunchSettingsJsonPath);
			if (applicationUrl != saved.ApplicationUrl)
				text = LaunchSettingsEditor.SetProfileProperty(text, name, "applicationUrl", string.IsNullOrWhiteSpace(applicationUrl) ? null : applicationUrl);
			if (launchUrl != saved.LaunchUrl)
				text = LaunchSettingsEditor.SetProfileProperty(text, name, "launchUrl", launchUrl.Length == 0 ? null : launchUrl);
			if (launchBrowser != saved.LaunchBrowser)
				text = LaunchSettingsEditor.SetProfileProperty(text, name, "launchBrowser", launchBrowser ? "true" : "false");
			LaunchSettingsEditor.WriteFile(provider.LaunchSettingsJsonPath, text);
			provider.LoadLaunchSettings();
		}
	}
}
