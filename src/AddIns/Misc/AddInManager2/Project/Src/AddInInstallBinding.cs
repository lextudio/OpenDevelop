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
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AddInManager2.Model;
using ICSharpCode.AddInManager2.View;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;

namespace ICSharpCode.AddInManager2
{
	/// <summary>
	/// Opens an add-in package (<c>.odaddin</c>) by offering its installation in the AddIn Manager, as the first
	/// AddIn Manager did for <c>.sdaddin</c>. Nothing is installed before the user has chosen the button.
	/// </summary>
	public sealed class AddInInstallBinding : IDisplayBinding
	{
		static readonly TaskCompletionSource<OpenDevelopExtensibility> extensibility = new(TaskCreationOptions.RunContinuationsAsynchronously);

		/// <summary>The IDE creates the binding, so the extension hands over its services at startup.</summary>
		internal static void SetExtensibility(OpenDevelopExtensibility value) => extensibility.TrySetResult(value);

		public bool CanCreateContentForFile(FileName fileName) => true;

		public bool IsPreferredBindingForFile(FileName fileName) => true;

		public double AutoDetectFileContent(FileName fileName, Stream fileContent, string detectedMimeType) => 1;

		public IViewContent CreateContentForFile(OpenedFile file)
		{
			// The AddIn Manager is a dialog, not a tab; the caller accepts null.
			if (ConfirmInstallation(AddInManagerServices.Services, file.FileName))
				InstallAsync(file.FileName).FireAndForget();
			return null;
		}

		static async Task InstallAsync(string fileName)
		{
			// A file named on the command line can be opened before the extension's startup command has run.
			await AddInManagerView.ShowAsync(await extensibility.Task, showUpdates: false, CancellationToken.None, installFile: fileName);
		}

		/// <summary>Shows what the package contains and asks whether to install it, or to update the installed add-in with it.</summary>
		public static bool ConfirmInstallation(IAddInManagerServices services, string fileName)
		{
			const string title = "${res:AddInManager.Title}";
			AddIn addIn;
			try {
				using (var reader = new StringReader(OdAddinPackage.ReadManifestText(fileName)))
					addIn = services.SDAddInManagement.Load(reader);
			} catch (Exception ex) when (ex is InvalidDataException || ex is AddInLoadException || ex is System.Xml.XmlException) {
				SD.Log.WarnFormatted("[AddInManager2] Cannot read package {0}: {1}", fileName, ex.Message);
				SD.MessageService.ShowMessage("${res:AddInManager2.InvalidPackage}", title);
				return false;
			}
			string identity = addIn.Manifest.PrimaryIdentity;
			bool isUpdate = identity != null && services.SDAddInManagement.AddIns.Any(a => a.Manifest.Identities.ContainsKey(identity));
			// The name and the path are the package's own text, not resource references.
			string text = "${res:AddInManager.FileAssociation}: " + StringParser.Escape(addIn.Name + " " + addIn.Version)
				+ Environment.NewLine + StringParser.Escape(fileName);
			return SD.MessageService.ShowCustomDialog(title, text, 0, 1,
				isUpdate ? "${res:AddInManager.ActionUpdate}" : "${res:AddInManager.ActionInstall}",
				"${res:Global.CancelButtonText}") == 0;
		}
	}
}
