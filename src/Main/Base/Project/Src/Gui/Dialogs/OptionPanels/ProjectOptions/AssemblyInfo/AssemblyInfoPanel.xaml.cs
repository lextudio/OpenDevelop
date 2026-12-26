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
using System.Globalization;
using System.Linq;
using System.Windows;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.Gui.OptionPanels
{
	/// <summary>
	/// The Assembly Info page: the properties from which the SDK makes the attributes of the assembly.
	/// </summary>
	public partial class AssemblyInfoPanel
	{
		public AssemblyInfoPanel()
		{
			InitializeComponent();
			this.DataContext = this;
		}

		public ProjectProperty<string> AssemblyTitle {
			get { return GetProperty("AssemblyTitle", "", TextBoxEditMode.EditEvaluatedProperty); }
		}

		public ProjectProperty<string> Description {
			get { return GetProperty("Description", "", TextBoxEditMode.EditEvaluatedProperty); }
		}

		public ProjectProperty<string> Company {
			get { return GetProperty("Company", "", TextBoxEditMode.EditEvaluatedProperty); }
		}

		public ProjectProperty<string> Product {
			get { return GetProperty("Product", "", TextBoxEditMode.EditEvaluatedProperty); }
		}

		public ProjectProperty<string> Copyright {
			get { return GetProperty("Copyright", "", TextBoxEditMode.EditEvaluatedProperty); }
		}

		public ProjectProperty<string> Trademark {
			get { return GetProperty("Trademark", "", TextBoxEditMode.EditEvaluatedProperty); }
		}

		/// <summary>The SDK derives the three versions below from it when they are empty.</summary>
		public ProjectProperty<string> Version {
			get { return GetProperty("Version", "", TextBoxEditMode.EditEvaluatedProperty); }
		}

		public ProjectProperty<string> AssemblyVersion {
			get { return GetProperty("AssemblyVersion", "", TextBoxEditMode.EditEvaluatedProperty); }
		}

		public ProjectProperty<string> FileVersion {
			get { return GetProperty("FileVersion", "", TextBoxEditMode.EditEvaluatedProperty); }
		}

		public ProjectProperty<string> InformationalVersion {
			get { return GetProperty("InformationalVersion", "", TextBoxEditMode.EditEvaluatedProperty); }
		}

		public ProjectProperty<string> NeutralLanguage {
			get { return GetProperty("NeutralLanguage", "", TextBoxEditMode.EditEvaluatedProperty); }
		}

		ProjectValueChoice neutralLanguageChoice;

		public ProjectValueChoice NeutralLanguageChoice {
			get {
				return neutralLanguageChoice ??= new ProjectValueChoice(NeutralLanguage,
					CultureInfo.GetCultures(CultureTypes.AllCultures).Where(culture => culture.Name.Length > 0)
						.Select(culture => new KeyItemPair(culture.Name, culture.DisplayName)).DistinctBy(entry => entry.Key).OrderBy(entry => entry.DisplayValue)
						.Prepend(new KeyItemPair("", "(" + StringParser.Parse("${res:Dialog.ProjectOptions.AssemblyInfo.None}") + ")")));
			}
		}

		protected override void Load(MSBuildBasedProject project, string configuration, string platform)
		{
			base.Load(project, configuration, platform);

			// Only the SDK sets it to true, unless the project has the attributes in its source.
			bool isGenerated = string.Equals(project.GetEvaluatedPropertyValues(configuration, platform).GetValueOrDefault("GenerateAssemblyInfo"), "true", StringComparison.OrdinalIgnoreCase);
			RootGrid.IsEnabled = isGenerated;
			inSourceText.Visibility = isGenerated ? Visibility.Collapsed : Visibility.Visible;
		}
	}
}
