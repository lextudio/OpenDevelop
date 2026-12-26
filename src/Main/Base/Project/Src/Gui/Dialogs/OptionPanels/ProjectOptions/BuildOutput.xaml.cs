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
using System.IO;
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
	/// Interaction logic for BuildOutput.xaml
	/// </summary>
	public partial class BuildOutput : UserControl, INotifyPropertyChanged, ProjectOptionPanel.ILoadSaveCallback
	{
		private ProjectOptionPanel projectOptions;
		private System.Windows.Input.ICommand updateProjectCommand;
		private System.Windows.Input.ICommand changeOutputPath;
		
		public BuildOutput()
		{
			InitializeComponent();
			this.UpdateProjectCommand  = new RelayCommand(UpdateProjectExecute);
			this.ChangeOutputPath = new RelayCommand(ChangeOutputPathExecute);
			DataContext = this;
		}
		
		
		#region Properties
		
		public ProjectOptionPanel.ProjectProperty<string> OutputPath {
			get {return projectOptions.GetProperty("OutputPath", "", TextBoxEditMode.EditRawProperty); }	
		}
		
		
		public ProjectOptionPanel.ProjectProperty<string> DocumentationFile {
			get {return projectOptions.GetProperty("DocumentationFile", "", TextBoxEditMode.EditRawProperty);}
		}
		
		
		public ProjectOptionPanel.ProjectProperty<string> DebugType {
			get {return projectOptions.GetProperty("DebugType", "Full", TextBoxEditMode.EditEvaluatedProperty); }
		}

		ProjectValueChoice debugTypeChoice;

		public ProjectValueChoice DebugTypeChoice {
			get {
				return debugTypeChoice ??= new ProjectValueChoice(DebugType, new[] {
					new KeyItemPair("portable", "Portable"),
					new KeyItemPair("embedded", "Embedded"),
					new KeyItemPair("full", StringParser.Parse("${res:Dialog.ProjectOptions.DebugSymbolType.Full}")),
					new KeyItemPair("pdbonly", StringParser.Parse("${res:Dialog.ProjectOptions.DebugSymbolType.PdbOnly}")),
					new KeyItemPair("none", StringParser.Parse("${res:Dialog.ProjectOptions.DebugSymbolType.None}")),
				});
			}
		}
			
		#endregion
		
		#region IProjectUserControl
		
		
		public void Initialize(ProjectOptionPanel projectOptions)
		{
			if (projectOptions == null) {
				throw new ArgumentNullException("projectOptions");
			}
			this.projectOptions = projectOptions;
			projectOptions.RegisterLoadSaveCallback(this);
		}
		
		public void Load(MSBuildBasedProject project, string configuration, string platform)
		{
			UpdateTargetFrameworkCombo();
			documentFileIsChecked = DocumentationFile.Value.Length > 0;
			RaisePropertyChanged("DocumentFileIsChecked");
		}
		
		public bool Save(MSBuildBasedProject project, string configuration, string platform)
		{
			if (!DocumentationFile.IsChanged)
				return true;
			if (!DocumentationFile.Save(project, configuration, platform))
				return false;
			// An SDK sets the file name, or drops it, as GenerateDocumentationFile says; that has to agree with the page then.
			bool wanted = DocumentationFile.Value.Length > 0;
			string evaluated = project.GetEvaluatedProperties(configuration, platform, null, new[] { "DocumentationFile" })["DocumentationFile"].Value;
			if (wanted == string.IsNullOrEmpty(evaluated)) {
				project.GetProperty(configuration, platform, "GenerateDocumentationFile", out PropertyStorageLocations location);
				project.SetProperty(configuration, platform, "GenerateDocumentationFile", wanted ? "true" : "false",
				                    location == PropertyStorageLocations.Unknown ? DocumentationFile.Location : location, true);
			}
			return true;
		}
			
		
		#endregion
		
		
		#region Documentation File
		
		private bool documentFileIsChecked;
		
		public bool DocumentFileIsChecked {
			get { return documentFileIsChecked; }
			set { documentFileIsChecked = value;
				XmlDocHelper();
				RaisePropertyChanged("DocumentFileIsChecked");
			}
		}
		
		private void XmlDocHelper()
		{
			if (DocumentFileIsChecked) {
				this.DocumentationFile.Value = MSBuildInternals.Escape(
					Path.ChangeExtension(ICSharpCode.Core.FileUtility.GetRelativePath(projectOptions.Project.Directory,projectOptions.
					                                                                  Project.OutputAssemblyFullPath),
					                     ".xml"));
			} else {
				this.DocumentationFile.Value = string.Empty;
			}
		}
		
		#endregion
		
		
		#region Command Update Project
		
		public System.Windows.Input.ICommand UpdateProjectCommand {
			get { return updateProjectCommand; }
			set { updateProjectCommand = value;
				RaisePropertyChanged("UpdateProjectCommand");
			}
		}
		
		
		private void UpdateProjectExecute ()
		{
			UpgradeViewContent.Show(projectOptions.Project.ParentSolution).Select(projectOptions.Project as IUpgradableProject);
			this.UpdateTargetFrameworkCombo();
		}
		
		
		private void UpdateTargetFrameworkCombo()
		{
			// The IDE lists the versions of .NET Framework only; for another framework show what the project says.
			string name = ((IUpgradableProject)projectOptions.Project).CurrentTargetFramework?.DisplayName;
			if (string.IsNullOrEmpty(name))
				name = projectOptions.Project.GetEvaluatedProperty("TargetFrameworks");
			if (string.IsNullOrEmpty(name))
				name = projectOptions.Project.GetEvaluatedProperty("TargetFramework");
			if (!string.IsNullOrEmpty(name)) {
				targetFrameworkComboBox.Items.Clear();
				targetFrameworkComboBox.Items.Add(name);
				targetFrameworkComboBox.SelectedIndex = 0;
			}
		}
		
		#endregion
		
		#region ChangeOutputPathCommand
		
		public System.Windows.Input.ICommand ChangeOutputPath
		{
			get {return this.changeOutputPath;}
			set {this.changeOutputPath = value;
				RaisePropertyChanged("ChangeOutputPath");
			}
		}
		private void ChangeOutputPathExecute()
		{
			projectOptions.BrowseForFolder(OutputPath, "${res:Dialog.Options.PrjOptions.Configuration.FolderBrowserDescription}");
		}
		
		#endregion
		
		
		#region INotifyPropertyChanged
		
		public event PropertyChangedEventHandler PropertyChanged;
		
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
