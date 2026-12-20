// Copyright (c) 2019 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System.Composition;
using System.Windows.Input;
using System.Windows.Media;

using ICSharpCode.ILSpy.ViewModels;
using ICSharpCode.ILSpyX.Search;

namespace ICSharpCode.ILSpy.Search
{
	public class SearchModeModel : System.ComponentModel.INotifyPropertyChanged
	{
		string name;

		public SearchMode Mode { get; init; }
		public string Name {
			get => name;
			set {
				if (name == value)
					return;
				name = value;
				PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Name)));
			}
		}
		public ImageSource Image { get; init; }

		// OpenDevelop: the resource key and English name, so the IDE can re-read the name after a UI language change.
		internal string Key { get; init; }
		internal string English { get; init; }

		public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
	}

	[ExportToolPane]
	[Shared]
	public partial class SearchPaneModel : ToolPaneModel
	{
		public const string PaneContentId = "searchPane";

		private readonly SettingsService settingsService;
		private string searchTerm;

		public SearchPaneModel(SettingsService settingsService)
		{
			this.settingsService = settingsService;
			ContentId = PaneContentId;
			Title = Properties.Resources.SearchPane_Search;
			Icon = "Images/Search";
			ShortcutKey = new(Key.F, ModifierKeys.Control | ModifierKeys.Shift);
			IsCloseable = true;

			// Compatibility adapter for upstream callers. New local callers invoke ShowSearch()
			// directly because this pane is the one concrete owner of the command.
			MessageBus<ShowSearchPageEventArgs>.Subscribers += (_, e) => ShowSearch(e.SearchTerm);
			MessageBus<ApplySessionSettingsEventArgs>.Subscribers += ApplySessionSettings;
		}

		public void ShowSearch(string? searchTerm)
		{
			SearchTerm = searchTerm;
			Show();
		}

		private void ApplySessionSettings(object sender, ApplySessionSettingsEventArgs e)
		{
			e.SessionSettings.SelectedSearchMode = SessionSettings.SelectedSearchMode;
		}

		// Upstream ILSpy hardcodes these English names; the resource lookup goes through the
		// ResourceManager because Resources.Designer.cs is checked in and not regenerated.
		static string SearchModeName(string key, string english) =>
			Properties.Resources.ResourceManager.GetString("SearchMode_" + key, Properties.Resources.Culture) ?? english;

		public SearchModeModel[] SearchModes { get; } = [
			new() { Mode = SearchMode.TypeAndMember, Image = Images.Library, Key = "TypesAndMembers", English = "Types and Members", Name = SearchModeName("TypesAndMembers", "Types and Members") },
			new() { Mode = SearchMode.Type, Image = Images.Class, Key = "Type", English = "Type", Name = SearchModeName("Type", "Type") },
			new() { Mode = SearchMode.Member, Image = Images.Property, Key = "Member", English = "Member", Name = SearchModeName("Member", "Member") },
			new() { Mode = SearchMode.Method, Image = Images.Method, Key = "Method", English = "Method", Name = SearchModeName("Method", "Method") },
			new() { Mode = SearchMode.Field, Image = Images.Field, Key = "Field", English = "Field", Name = SearchModeName("Field", "Field") },
			new() { Mode = SearchMode.Property, Image = Images.Property, Key = "Property", English = "Property", Name = SearchModeName("Property", "Property") },
			new() { Mode = SearchMode.Event, Image = Images.Event, Key = "Event", English = "Event", Name = SearchModeName("Event", "Event") },
			new() { Mode = SearchMode.Literal, Image = Images.Literal, Key = "Constant", English = "Constant", Name = SearchModeName("Constant", "Constant") },
			new() { Mode = SearchMode.Token, Image = Images.Library, Key = "MetadataToken", English = "Metadata Token", Name = SearchModeName("MetadataToken", "Metadata Token") },
			new() { Mode = SearchMode.Resource, Image = Images.Resource, Key = "Resource", English = "Resource", Name = SearchModeName("Resource", "Resource") },
			new() { Mode = SearchMode.Assembly, Image = Images.Assembly, Key = "Assembly", English = "Assembly", Name = SearchModeName("Assembly", "Assembly") },
			new() { Mode = SearchMode.Namespace, Image = Images.Namespace, Key = "Namespace", English = "Namespace", Name = SearchModeName("Namespace", "Namespace") }
		];

		/// <summary>OpenDevelop: re-reads the search mode names after the IDE's UI language changed.</summary>
		public void RelocalizeSearchModes()
		{
			foreach (var mode in SearchModes)
				mode.Name = SearchModeName(mode.Key, mode.English);
		}

		public SessionSettings SessionSettings => settingsService.SessionSettings;

		public string SearchTerm {
			get => searchTerm;
			set => SetProperty(ref searchTerm, value);
		}
	}
}
