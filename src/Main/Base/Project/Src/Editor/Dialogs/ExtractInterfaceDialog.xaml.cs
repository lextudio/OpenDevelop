// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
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

// Rewritten as a WPF dialog against Microsoft.CodeAnalysis symbols - the original WinForms
// ExtractInterfaceOptions-based version was commented out by upstream SharpDevelop itself back
// in 2011 ("Starting to port SD to new NRefactory") and was never revived across two separate
// rewrites since (see doc/technotes/csharp-roslyn.md). Not a WinForms port: this project only
// supports WPF.

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.LanguageServices;

namespace ICSharpCode.SharpDevelop.Editor.Dialogs
{
	public partial class ExtractInterfaceDialog : Window, INotifyPropertyChanged
	{
		public event PropertyChangedEventHandler PropertyChanged;

		public sealed class MemberOption : INotifyPropertyChanged
		{
			public event PropertyChangedEventHandler PropertyChanged;

			public string Id { get; }
			public string DisplayText { get; }

			bool isChecked = true;
			public bool IsChecked {
				get => isChecked;
				set { isChecked = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked))); }
			}

			public MemberOption(ExtractInterfaceMember member)
			{
				Id = member.Id;
				DisplayText = member.DisplayText;
			}
		}

		public ObservableCollection<MemberOption> Members { get; } = new ObservableCollection<MemberOption>();

		string interfaceName = "";
		public string InterfaceName {
			get => interfaceName;
			set { interfaceName = value; OnPropertyChanged(nameof(InterfaceName)); OnPropertyChanged(nameof(NameProblem)); OnPropertyChanged(nameof(IsValid)); }
		}

		/// <summary>The names in the namespace of the interface. Set it before the name.</summary>
		public IReadOnlySet<string> TakenNames { get; init; } = new HashSet<string>();

		/// <summary>What is wrong with the name, or null.</summary>
		public string NameProblem => TakenNames.Contains(InterfaceName) ? StringParser.Format("${res:ProjectBrowser.Name.Exists}", InterfaceName) : null;

		/// <summary>The name, or the first of name1, name2, ... that is not taken.</summary>
		public static string FreeName(string name, IReadOnlySet<string> takenNames)
		{
			var free = name;
			for (int i = 1; takenNames.Contains(free); i++)
				free = name + i;
			return free;
		}

		string newFileName = "";
		public string NewFileName {
			get => newFileName;
			set { newFileName = value; OnPropertyChanged(nameof(NewFileName)); OnPropertyChanged(nameof(IsValid)); }
		}

		public bool AddInterfaceToClass { get; set; } = true;
		public bool IncludeComments { get; set; }

		public bool IsValid =>
			!string.IsNullOrWhiteSpace(InterfaceName)
			&& Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(InterfaceName)
			&& NameProblem == null
			&& !string.IsNullOrWhiteSpace(NewFileName);

		public ExtractInterfaceDialog()
		{
			InitializeComponent();
			DataContext = this;
			membersListBox.ItemsSource = Members;
		}

		public IReadOnlyList<string> ChosenMemberIds => Members.Where(m => m.IsChecked).Select(m => m.Id).ToArray();

		void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

		void OkButtonClick(object sender, RoutedEventArgs e)
		{
			if (!IsValid || !Members.Any(m => m.IsChecked)) {
				SD.MessageService.ShowWarning("${res:SharpDevelop.Refactoring.ExtractInterface.Incomplete}");
				return;
			}
			// The file is written at once, and nothing would bring back what was in it: No is the default.
			if (File.Exists(NewFileName) && SD.MessageService.ShowCustomDialog(
				"${res:ProjectComponent.ContextMenu.AddExistingFiles.ReplaceExistingFile.Title}",
				StringParser.Parse("${res:ProjectComponent.ContextMenu.AddExistingFiles.ReplaceExistingFile}", new StringTagPair("FileName", Path.GetFileName(NewFileName))),
				1, 1, "${res:Global.Yes}", "${res:Global.No}") != 0)
				return;
			DialogResult = true;
		}
	}
}
