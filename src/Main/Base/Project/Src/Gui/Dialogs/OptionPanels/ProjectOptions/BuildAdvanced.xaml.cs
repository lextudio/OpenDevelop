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

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Converter;
using ICSharpCode.SharpDevelop.Widgets;

namespace ICSharpCode.SharpDevelop.Gui.OptionPanels
{
	/// <summary>
	/// Interaction logic for BuildAdvenced.xaml
	/// </summary>
	public partial class BuildAdvanced : UserControl, INotifyPropertyChanged, ProjectOptionPanel.ILoadSaveCallback
	{

		private string dllBaseAddress;
		private string loadedDllBaseAddress;
		private System.Windows.Input.ICommand baseIntermediateOutputPathCommand;
		private System.Windows.Input.ICommand intermediateOutputPathCommand;
		private ProjectOptionPanel projectOptions;
		bool supports32BitPreferred;
		
		public BuildAdvanced()
		{
			InitializeComponent();
			this.BaseIntermediateOutputPathCommand = new RelayCommand(BaseIntermediateOutputPathExecute);
			this.IntermediateOutputPathCommand = new RelayCommand(IntermediateOutputPathExecute);
			this.DataContext = this;
		}

		public void Initialize (ProjectOptionPanel projectOptions)
		{
			if (projectOptions == null) {
				throw new ArgumentNullException("projectOptions");
			}
			this.projectOptions = projectOptions;
			projectOptions.RegisterLoadSaveCallback(this);
			
			
			this.SerializationChoice = new ProjectValueChoice(GenerateSerializationAssemblies, new[] {
				new KeyItemPair("Off", StringParser.Parse("${res:Dialog.ProjectOptions.Build.Off}")),
				new KeyItemPair("On", StringParser.Parse("${res:Dialog.ProjectOptions.Build.On}")),
				new KeyItemPair("Auto", StringParser.Parse("${res:Dialog.ProjectOptions.Build.Auto}")),
			});
			
			this.FileAlignmentChoice = new ProjectValueChoice(FileAlignment,
				new[] { "512", "1024", "2048", "4096", "8192" }.Select(size => new KeyItemPair(size, size)));
			RaisePropertyChanged("SerializationChoice");
			RaisePropertyChanged("FileAlignmentChoice");
		}
		
		/// <summary>For a language whose compiler has no such option.</summary>
		public void HideFileAlignment()
		{
			fileAlignmentLabel.Visibility = fileAlignmentComboBox.Visibility = Visibility.Collapsed;
		}

		public void Load(MSBuildBasedProject project, string configuration, string platform)
		{
			int val;
			if (!int.TryParse(BaseAddress.Value, NumberStyles.Integer, NumberFormatInfo.InvariantInfo, out val)) {
				val = 0x400000;
			}
			DllBaseAddress = loadedDllBaseAddress = "0x" + val.ToString("x", NumberFormatInfo.InvariantInfo);
			
			var targetCpus = new List<KeyItemPair>();
			supports32BitPreferred = false;
			var outputType = projectOptions.GetProperty("OutputType", OutputType.Exe);
			if (DotnetDetection.IsDotnet45Installed() &&
			    ((outputType.Value == OutputType.Exe) || (outputType.Value == OutputType.WinExe))) {
				var upgradableProject = projectOptions.Project as IUpgradableProject;
				if (upgradableProject?.CurrentTargetFramework?.Supports32BitPreferredOption == true)
					supports32BitPreferred = (projectOptions.Project.MinimumSolutionVersion >= SolutionFormatVersion.VS2010);
				// Show 32 vs. 64 options even for library projects;
				// it's relevant for web applications.
			}
			if (supports32BitPreferred) {
				targetCpus.Add(new KeyItemPair("AnyCPU32", StringParser.Parse("${res:Dialog.ProjectOptions.Build.TargetCPU.Any32}")));
				targetCpus.Add(new KeyItemPair("AnyCPU64", StringParser.Parse("${res:Dialog.ProjectOptions.Build.TargetCPU.Any64}")));
			} else {
				targetCpus.Add(new KeyItemPair("AnyCPU", StringParser.Parse("${res:Dialog.ProjectOptions.Build.TargetCPU.Any}")));
			}
			targetCpus.Add(new KeyItemPair("x86", StringParser.Parse("${res:Dialog.ProjectOptions.Build.TargetCPU.x86}")));
			targetCpus.Add(new KeyItemPair("x64", StringParser.Parse("${res:Dialog.ProjectOptions.Build.TargetCPU.x64}")));
			targetCpus.Add(new KeyItemPair("Itanium", StringParser.Parse("${res:Dialog.ProjectOptions.Build.TargetCPU.Itanium}")));
			
			var items = ProjectValueChoice.WithValue(targetCpus, TargetCpuKey);
			targetCpuComboBox.ItemsSource = items;
			targetCpuComboBox.SelectedItem = items.FirstOrDefault(i => i.Key == TargetCpuKey);
		}
		
		public bool Save(MSBuildBasedProject project, string configuration, string platform)
		{
			if (dllBaseAddress == loadedDllBaseAddress)
				return true;
			NumberStyles style = NumberStyles.Integer;
			string dllBaseAddressWithoutHexPrefix = dllBaseAddress;
			if (dllBaseAddress.StartsWith("0x")) {
				dllBaseAddressWithoutHexPrefix = dllBaseAddress.Substring(2);
				style = NumberStyles.HexNumber;
			}
			
			int val;
			if (int.TryParse(dllBaseAddressWithoutHexPrefix, style, NumberFormatInfo.InvariantInfo, out val)) {
				BaseAddress.Value = val.ToString(NumberFormatInfo.InvariantInfo);
				loadedDllBaseAddress = dllBaseAddress;
			} else {
				SD.MessageService.ShowMessage("${res:Dialog.ProjectOptions.PleaseEnterValidNumber}");
				return false;
			}
			// targetCPU is saved in targetCPUCombobox_SelectionChanged
			
			return true;
		}
		
		/// <summary>The entry of the list that stands for what the project says.</summary>
		string TargetCpuKey {
			get {
				if (!supports32BitPreferred || !string.Equals(this.PlatformTarget.Value, "AnyCPU", StringComparison.OrdinalIgnoreCase))
					return this.PlatformTarget.Value;
				bool default32BitPreferred = projectOptions.Project is IUpgradableProject upgradableProject
					&& upgradableProject.CurrentTargetFramework?.Supports32BitPreferredOption == true;
				return Prefer32Bit.Value ?? default32BitPreferred ? "AnyCPU32" : "AnyCPU64";
			}
		}

		void TargetCpuComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			// Showing the project's own value, or one the list does not have, is no choice of the user.
			if (targetCpuComboBox.SelectedValue == null
			    || string.Equals((string)targetCpuComboBox.SelectedValue, TargetCpuKey, StringComparison.OrdinalIgnoreCase))
				return;
			if (string.Equals((string)targetCpuComboBox.SelectedValue, "AnyCPU32", StringComparison.OrdinalIgnoreCase)) {
				this.PlatformTarget.Value = "AnyCPU";
				this.Prefer32Bit.Value = true;
			} else if (string.Equals((string)targetCpuComboBox.SelectedValue, "AnyCPU64", StringComparison.OrdinalIgnoreCase)) {
				this.PlatformTarget.Value = "AnyCPU";
				this.Prefer32Bit.Value = false;
			} else {
				this.PlatformTarget.Value = (string)targetCpuComboBox.SelectedValue;
				this.Prefer32Bit.Value = null;
			}
		}
		
		#region Properies
		
		public ProjectOptionPanel.ProjectProperty<bool> RegisterForComInterop {
			get {return projectOptions.GetProperty("RegisterForComInterop", false, PropertyStorageLocations.PlatformSpecific ); }
		}
		
		
		public ProjectOptionPanel.ProjectProperty<string> GenerateSerializationAssemblies {
			get {return projectOptions.GetProperty("GenerateSerializationAssemblies","Auto",
			                                       TextBoxEditMode.EditEvaluatedProperty, PropertyStorageLocations.PlatformSpecific ); }
		}
		
		public ProjectOptionPanel.ProjectProperty<string> PlatformTarget {
			get {return projectOptions.GetProperty("PlatformTarget","AnyCPU",
			                                       TextBoxEditMode.EditEvaluatedProperty, PropertyStorageLocations.PlatformSpecific ); }
		}
		
		/// <summary>
		/// null means false when targeting .NET 4.0, but true if targeting .NET 4.5
		/// </summary>
		public ProjectOptionPanel.ProjectProperty<bool?> Prefer32Bit {
			get {return projectOptions.GetProperty<bool?>("Prefer32Bit", null, PropertyStorageLocations.PlatformSpecific ); }
		}
		
		public ProjectOptionPanel.ProjectProperty<string> FileAlignment {
			get {return projectOptions.GetProperty("FileAlignment","4096",
			                                       TextBoxEditMode.EditEvaluatedProperty, PropertyStorageLocations.PlatformSpecific ); }
		}
		
		public ProjectOptionPanel.ProjectProperty<string> BaseAddress {
			get {return projectOptions.GetProperty("BaseAddress","",
			                                       TextBoxEditMode.EditEvaluatedProperty,PropertyStorageLocations.PlatformSpecific ); }
		}
		
		
		public ProjectOptionPanel.ProjectProperty<string> BaseIntermediateOutputPath {
			get {return projectOptions.GetProperty("BaseIntermediateOutputPath",@"obj\",
			                                       TextBoxEditMode.EditRawProperty,PropertyStorageLocations.ConfigurationSpecific ); }
		}
		
		
		public ProjectOptionPanel.ProjectProperty<string> IntermediateOutputPath {
			get {return projectOptions.GetProperty("IntermediateOutputPath",@"obj\$(Configuration)\",TextBoxEditMode.EditRawProperty ); }
		}
		
		#endregion
		
		
		public ProjectValueChoice SerializationChoice { get; private set; }
		
		public ProjectValueChoice FileAlignmentChoice { get; private set; }
		
		
		public string DllBaseAddress {
			get {
				return dllBaseAddress;
			}
			
			set {
				dllBaseAddress = value;
				projectOptions.IsDirty = true;
				RaisePropertyChanged("DllBaseAdress");
			}
		}
		
		
		#region BaseIntermediateOutputPath
		
		public System.Windows.Input.ICommand BaseIntermediateOutputPathCommand {
			get{return this.baseIntermediateOutputPathCommand;}
			set {this.baseIntermediateOutputPathCommand = value;
				RaisePropertyChanged("BaseIntermediateOutputPathCommand");
			}
		}
		
		
		private void BaseIntermediateOutputPathExecute ()
		{
			projectOptions.BrowseForFolder(BaseIntermediateOutputPath,
			                               ResourceService.GetString("Dialog.Options.PrjOptions.Configuration.FolderBrowserDescription"));
		}
		
		#endregion
		
		#region IntermediateOutputPath
		
		public System.Windows.Input.ICommand IntermediateOutputPathCommand {
			get{return this.intermediateOutputPathCommand;}
			set {this.intermediateOutputPathCommand = value;
				RaisePropertyChanged("IntermediateOutputPathCommand");
			}
		}
		
		
		private void IntermediateOutputPathExecute ()
		{
			projectOptions.BrowseForFolder(IntermediateOutputPath,
			                               ResourceService.GetString("Dialog.Options.PrjOptions.Configuration.FolderBrowserDescription"));
		}
		
		#endregion
		
		#region INotifyPropertyChanged
		
		public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
		
		private void RaisePropertyChanged (string propertyName)
		{
			var handler = this.PropertyChanged;
			if (handler != null)
			{
				handler(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
			}
		}
		
		#endregion
	}
}
