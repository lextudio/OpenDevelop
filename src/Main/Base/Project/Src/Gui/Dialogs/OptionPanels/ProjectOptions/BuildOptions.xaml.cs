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
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Sdk;

namespace ICSharpCode.SharpDevelop.Gui.OptionPanels
{
	/// <summary>
	/// The Build page of C# and F# projects.
	/// </summary>

	public partial class BuildOptions : ProjectOptionPanel
	{

		public BuildOptions()
		{
			InitializeComponent();
			this.DataContext = this;
		}

		#region properties

		public ProjectProperty<string> DefineConstants {
			get {return GetProperty("DefineConstants", "",
			                        TextBoxEditMode.EditRawProperty,PropertyStorageLocations.ConfigurationSpecific); }
		}

		public ProjectProperty<bool> Optimize {
			get { return GetProperty("Optimize", false, PropertyStorageLocations.ConfigurationSpecific); }
		}

		public ProjectProperty<bool> AllowUnsafeBlocks {
			get { return GetProperty("AllowUnsafeBlocks", false); }
		}

		public ProjectProperty<bool> CheckForOverflowUnderflow {
			get { return GetProperty("CheckForOverflowUnderflow", false, PropertyStorageLocations.ConfigurationSpecific); }
		}

		public ProjectProperty<bool> NoStdLib {
			get { return GetProperty("NoStdLib", false); }
		}

		// The rest is shown for F# only.

		public ProjectProperty<bool> Tailcalls {
			get { return GetProperty("Tailcalls", false, PropertyStorageLocations.ConfigurationSpecific); }
		}

		/// <summary>As the project has it, so that $(OtherFlags) stays.</summary>
		public ProjectProperty<string> OtherFlags {
			get { return GetProperty("OtherFlags", "", TextBoxEditMode.EditRawProperty); }
		}

		public ProjectProperty<string> LangVersion {
			get { return GetProperty("LangVersion", "default", TextBoxEditMode.EditEvaluatedProperty); }
		}

		public ProjectProperty<string> Nullable {
			get { return GetProperty("Nullable", "disable", TextBoxEditMode.EditEvaluatedProperty); }
		}

		ProjectValueChoice langVersionChoice, nullableChoice;

		public ProjectValueChoice LangVersionChoice {
			get { return langVersionChoice ??= new ProjectValueChoice(LangVersion, new[] { "default", "latest", "preview" }.Select(name => new KeyItemPair(name, name))); }
		}

		public ProjectValueChoice NullableChoice {
			get { return nullableChoice ??= new ProjectValueChoice(Nullable, new[] { "disable", "enable" }.Select(name => new KeyItemPair(name, name))); }
		}

		#endregion

		#region overrides

		protected override void Initialize()
		{
			base.Initialize();
			buildOutput.Initialize(this);
			this.buildAdvanced.Initialize(this);
			this.errorsAndWarnings.Initialize(this);
			this.treatErrorsAndWarnings.Initialize(this);
			if (Project.Language == "F#")
				ShowSettingsOfFSharp();
		}

		#endregion

		/// <summary>The build targets of F# do not read some of the settings of C#, and have some of their own.</summary>
		void ShowSettingsOfFSharp()
		{
			allowUnsafeCodeLocation.Visibility = allowUnsafeCodeCheckBox.Visibility = Visibility.Collapsed;
			checkForOverflowLocation.Visibility = checkForOverflowCheckBox.Visibility = Visibility.Collapsed;
			buildAdvanced.HideFileAlignment();
			errorsAndWarnings.WarningLevels = Enumerable.Range(0, 6);
			tailcallsLocation.Visibility = tailcallsCheckBox.Visibility = fsharpSettings.Visibility = Visibility.Visible;
			AddLanguageVersionsAsync().FireAndForget();
		}

		/// <summary>Adds the versions the compiler of the SDK chosen in the options knows, once it has named them.</summary>
		async Task AddLanguageVersionsAsync()
		{
			IReadOnlyList<string> versions;
			try {
				versions = ReadLanguageVersions(await Task.Run(AskCompilerForLanguageVersionsAsync));
			} catch (Exception ex) {
				LoggingService.Warn("The F# compiler does not name its language versions", ex);
				return;
			}
			await SD.MainThread.InvokeAsync(() => {
				foreach (string version in versions.Where(version => !LangVersionChoice.Items.Any(item => string.Equals(item.Key, version, StringComparison.OrdinalIgnoreCase))))
					LangVersionChoice.Items.Add(new KeyItemPair(version, version));
			});
		}

		static async Task<string> AskCompilerForLanguageVersionsAsync()
		{
			var sdk = DotNetSdkService.ResolveEffectiveSdk();
			if (sdk?.HighestSdkVersion == null)
				return string.Empty;
			var start = new ProcessStartInfo(sdk.DotnetExecutablePath) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
			start.ArgumentList.Add(Path.Combine(sdk.RootPath, "sdk", sdk.HighestSdkVersion, "FSharp", "fsc.dll"));
			start.ArgumentList.Add("--langversion:?");
			using var process = Process.Start(start);
			return await process.StandardOutput.ReadToEndAsync();
		}

		/// <summary>The names from the answer of "fsc --langversion:?": a title, then one on each line, such as "11.0 (Default)"; the newest number first.</summary>
		internal static IReadOnlyList<string> ReadLanguageVersions(string answer)
		{
			var names = answer.Split('\n').Skip(1).Select(line => line.Split('(')[0].Trim()).Where(name => name.Length > 0).ToList();
			return names.Where(name => !char.IsDigit(name[0])).Concat(names.Where(name => char.IsDigit(name[0])).Reverse()).ToList();
		}
	}
}
