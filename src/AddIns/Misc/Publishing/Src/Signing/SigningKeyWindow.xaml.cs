#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project.Publishing;
using Microsoft.Win32;

namespace ICSharpCode.Publishing.Signing
{
	/// <summary>Adds a key for Android, a new one or one of a file, or makes a certificate for tests on Windows.</summary>
	public sealed partial class SigningKeyWindow : Window
	{
		readonly bool isAndroid;
		string? result;
		// Of which file the choice of keys is
		string readFile = "";

		internal SigningKeyWindow(bool isAndroid)
		{
			this.isAndroid = isAndroid;
			InitializeComponent();
			Title = Text(isAndroid ? "Key.AddAndroid" : "Key.AddWindows");
			kindPanel.Visibility = keyPanel.Visibility = isAndroid ? Visibility.Visible : Visibility.Collapsed;
			ownerBox.Text = Environment.UserName;
			aliasBox.Text = "release";
			fileBox.Text = ProposeFile();
			Update();
		}

		/// <returns>The id of the new key; null when the user gave up.</returns>
		public static string? AskForAndroid(Window? owner) => Ask(owner, true);

		/// <returns>The thumbprint of the new certificate; null when the user gave up.</returns>
		public static string? AskForWindows(Window? owner) => Ask(owner, false);

		static string? Ask(Window? owner, bool isAndroid)
		{
			var window = new SigningKeyWindow(isAndroid) { Owner = owner ?? Application.Current?.Windows.OfType<Window>().FirstOrDefault(one => one.IsActive) ?? SD.Workbench.MainWindow };
			return window.ShowDialog() == true ? window.result : null;
		}

		static string Text(string name) => StringParser.Parse("${res:Publishing." + name + "}");

		static string ProposeFile()
		{
			string folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			for (int i = 1; ; i++) {
				string file = Path.Combine(folder, "android-release" + (i == 1 ? "" : "-" + i) + ".keystore");
				if (!File.Exists(file))
					return file;
			}
		}

		bool IsNew => newButton.IsChecked == true;

		void KindChanged(object sender, RoutedEventArgs e)
		{
			// The first one is checked while the window is still read
			if (problem == null)
				return;
			fileBox.Text = IsNew ? ProposeFile() : "";
			passwordBox.Clear();
			secondBox.Clear();
			Update();
		}

		void Update()
		{
			ownerPanel.Visibility = !isAndroid || IsNew ? Visibility.Visible : Visibility.Collapsed;
			aliasPanel.Visibility = IsNew ? Visibility.Visible : Visibility.Collapsed;
			secondLabel.Content = Text(IsNew ? "Key.Repeat" : "Android.KeyPassword");
			hint.Text = Text(!isAndroid ? "Key.WindowsHint" : IsNew ? "Key.NewHint" : "Key.ExistingHint");
			Tell(null);
		}

		void Tell(string? text)
		{
			problem.Text = text ?? "";
			problem.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
		}

		void FileChanged(object sender, TextChangedEventArgs e)
		{
			if (choicePanel != null)
				choicePanel.Visibility = Visibility.Collapsed;
		}

		void Browse(object sender, RoutedEventArgs e)
		{
			string filter = Text("Android.KeyStore") + " (*.keystore;*.jks;*.p12)|*.keystore;*.jks;*.p12|(*.*)|*.*";
			FileDialog dialog = IsNew ? new SaveFileDialog { Filter = filter, FileName = Path.GetFileName(fileBox.Text), DefaultExt = ".keystore", OverwritePrompt = false } : new OpenFileDialog { Filter = filter };
			if (dialog.ShowDialog(this) == true)
				fileBox.Text = dialog.FileName;
		}

		async void Accept(object sender, RoutedEventArgs e)
		{
			Tell(null);
			okButton.IsEnabled = false;
			try {
				result = !isAndroid ? AddCertificate() : IsNew ? await CreateKeyAsync() : AddKey();
				if (result != null)
					DialogResult = true;
			} catch (Exception ex) when (ex is PublishException or IOException or UnauthorizedAccessException or CryptographicException) {
				Tell(ex.Message);
			} finally {
				okButton.IsEnabled = true;
			}
		}

		string AddCertificate() => WindowsCertificates.AddForTests(Entered(ownerBox));

		static string Entered(TextBox box) => box.Text.Trim() is { Length: > 0 } text ? text : throw new PublishException(Text("Error.NoName"));

		async Task<string> CreateKeyAsync()
		{
			string owner = Entered(ownerBox), alias = Entered(aliasBox), file = fileBox.Text.Trim(), password = passwordBox.Password;
			if (!Path.IsPathFullyQualified(file))
				throw new PublishException(Text("Error.NoFolder"));
			if (!AndroidKeyStore.IsGoodPassword(password))
				throw new PublishException(Text("Error.BadPassword"));
			if (password != secondBox.Password)
				throw new PublishException(Text("Error.OtherPassword"));
			// Never over another key: without it no app that it signed can be updated
			if (File.Exists(file))
				throw new PublishException(string.Format(Text("Error.FileExists"), file));
			byte[] store = await Task.Run(() => AndroidKeyStore.Create(alias, owner, password));
			// A folder that is not there is an error of the user, not one to make
			await using (var stream = new FileStream(file, OperatingSystem.IsWindows() ? new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write }
				: new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
				await stream.WriteAsync(store);
			string id = Keep(file, AndroidKeyStore.Read(store, password)[0], new AndroidKeyPasswords(password, password));
			SD.MessageService.ShowMessage(string.Format(Text("Key.BackUp"), file), Title);
			return id;
		}

		string? AddKey()
		{
			string file = fileBox.Text.Trim(), password = passwordBox.Password;
			if (!File.Exists(file))
				throw new PublishException(string.Format(Text("Error.NoFile"), file));
			var entries = AndroidKeyStore.Read(File.ReadAllBytes(file), password);
			var entry = entries.Count == 1 ? entries[0] : choicePanel.Visibility == Visibility.Visible && readFile == file ? choiceBox.SelectedItem as AndroidKeyEntry : null;
			if (entry == null) {
				readFile = file;
				choiceBox.ItemsSource = entries;
				choicePanel.Visibility = Visibility.Visible;
				Tell(Text("Key.Choose"));
				return null;
			}
			return Keep(file, entry, new AndroidKeyPasswords(password, secondBox.Password is { Length: > 0 } own ? own : password));
		}

		string Keep(string file, AndroidKeyEntry entry, AndroidKeyPasswords passwords)
		{
			bool isKept = keepBox.IsChecked == true;
			var key = AndroidSigningKeys.Add(file, entry, isKept ? passwords : null);
			if (isKept && !key.HasPasswords)
				SD.MessageService.ShowWarning(Text("Key.NoStore"));
			return key.Id;
		}
	}
}
