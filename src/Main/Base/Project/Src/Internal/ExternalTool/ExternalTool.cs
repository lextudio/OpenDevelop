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
using System.Runtime.InteropServices;
using System.Xml;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Internal.ExternalTool
{
	/// <summary>
	/// This class describes an external tool, which is a external program
	/// that can be launched from the toolmenu inside Sharp Develop.
	/// </summary>
	public class ExternalTool
	{
		string menuCommand       = "New Tool";
		string command           = "";
		string arguments         = "";
		string initialDirectory  = "";
		bool   promptForArguments = false;
		bool   useOutputPad       = false;
		string platform          = "All";
		
		public string MenuCommand {
			get {
				return menuCommand;
			}
			set {
				menuCommand = value;
				System.Diagnostics.Debug.Assert(menuCommand != null, "ICSharpCode.SharpDevelop.Internal.ExternalTool.ExternalTool : string MenuCommand == null");
			}
		}
		
		public string Command {
			get {
				return command;
			}
			set {
				command = value;
				System.Diagnostics.Debug.Assert(command != null, "ICSharpCode.SharpDevelop.Internal.ExternalTool.ExternalTool : string Command == null");
			}
		}
		
		public string Arguments {
			get {
				return arguments;
			}
			set {
				arguments = value;
				System.Diagnostics.Debug.Assert(arguments != null, "ICSharpCode.SharpDevelop.Internal.ExternalTool.ExternalTool : string Arguments == null");
			}
		}
		
		public string InitialDirectory {
			get {
				return initialDirectory;
			}
			set {
				initialDirectory = value;
				System.Diagnostics.Debug.Assert(initialDirectory != null, "ICSharpCode.SharpDevelop.Internal.ExternalTool.ExternalTool : string InitialDirectory == null");
			}
		}
		
		public bool PromptForArguments {
			get {
				return promptForArguments;
			}
			set {
				promptForArguments = value;
			}
		}
		
		public bool UseOutputPad {
			get {
				return useOutputPad;
			}
			set {
				useOutputPad = value;
			}
		}
		
		public string Platform {
			get {
				return platform;
			}
			set {
				platform = value ?? "All";
			}
		}
		
		public bool IsCurrentPlatform {
			get {
				if (string.Equals(Platform, "All", StringComparison.OrdinalIgnoreCase))
					return true;
				if (string.Equals(Platform, "Windows", StringComparison.OrdinalIgnoreCase))
					return RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
				if (string.Equals(Platform, "Mac", StringComparison.OrdinalIgnoreCase)
				    || string.Equals(Platform, "macOS", StringComparison.OrdinalIgnoreCase))
					return RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
				if (string.Equals(Platform, "Linux", StringComparison.OrdinalIgnoreCase))
					return RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
				return true;
			}
		}
		
		/// <summary>
		/// The name in the menu. The entry for Notepad that comes with the IDE starts the text editor of the system outside Windows, and has
		/// a translated name that says so; an entry that the user made or renamed has the name the user gave it.
		/// </summary>
		internal string MenuText {
			get {
				if (menuCommand != "Notepad" || command != "Notepad")
					return menuCommand;
				return StringParser.Parse(RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
					? "${res:XML.MainMenu.ToolMenu.ExternalTools.Notepad}"
					: "${res:Dialog.Options.IDEOptions.TextEditorOptionsText}");
			}
		}

		public static string GetPlatformTextEditor()
		{
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
				return "Notepad";
			if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
				return "open";
			// GNOME's present editor, else its older one; without both, starting gedit fails with a message.
			const string gnomeTextEditor = "gnome-text-editor";
			string[] folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
			return Array.Exists(folders, folder => File.Exists(Path.Combine(folder, gnomeTextEditor))) ? gnomeTextEditor : "gedit";
		}
		
		public static string GetPlatformTextEditorArgs(string filePath)
		{
			if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
				return "\"" + filePath + "\"";
			if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
				return string.IsNullOrEmpty(filePath) ? "-e" : "-e \"" + filePath + "\"";
			return "\"" + filePath + "\"";
		}
		
		public ExternalTool() 
		{
		}
		
		public ExternalTool(XmlElement el)
		{
			if (el == null) {
				throw new ArgumentNullException("ExternalTool(XmlElement el) : el can't be null");
			}
			
			if (el["INITIALDIRECTORY"] == null ||
				el["ARGUMENTS"] == null ||
				el["COMMAND"] == null ||
				el["MENUCOMMAND"] == null || 
				el["PROMPTFORARGUMENTS"] == null) {
				throw new Exception("ExternalTool(XmlElement el) : INITIALDIRECTORY and ARGUMENTS and COMMAND and MENUCOMMAND and PROMPTFORARGUMENTS attributes must exist.(check the ExternalTool XML)");
			}
			
			InitialDirectory  = el["INITIALDIRECTORY"].InnerText;
			Arguments         = el["ARGUMENTS"].InnerText;
			Command           = el["COMMAND"].InnerText;
			MenuCommand       = el["MENUCOMMAND"].InnerText;
			
			PromptForArguments = Boolean.Parse(el["PROMPTFORARGUMENTS"].InnerText);
			
			// options were introduced later
			if(el["USEOUTPUTPAD"] != null) {
				UseOutputPad = Boolean.Parse(el["USEOUTPUTPAD"].InnerText);
			}
			if(el["PLATFORM"] != null) {
				Platform = el["PLATFORM"].InnerText;
			}
		}
		
		public override string ToString()
		{
			return menuCommand;
		}
		
		public XmlElement ToXmlElement(XmlDocument doc)
		{
			if (doc == null) {
				throw new ArgumentNullException("ExternalTool.ToXmlElement(XmlDocument doc) : doc can't be null");
			}
			
			XmlElement el = doc.CreateElement("TOOL");
			
			XmlElement x = doc.CreateElement("INITIALDIRECTORY");
			x.InnerText = InitialDirectory;
			el.AppendChild(x);
			
			x = doc.CreateElement("ARGUMENTS");
			x.InnerText = Arguments;
			el.AppendChild(x);
			
			x = doc.CreateElement("COMMAND");
			x.InnerText = command;
			el.AppendChild(x);
			
			x = doc.CreateElement("MENUCOMMAND");
			x.InnerText = MenuCommand;
			el.AppendChild(x);
			
			x = doc.CreateElement("PROMPTFORARGUMENTS");
			x.InnerText = PromptForArguments.ToString();
			el.AppendChild(x);
			
			x = doc.CreateElement("USEOUTPUTPAD");
			x.InnerText = UseOutputPad.ToString();
			el.AppendChild(x);
			
			if (!string.Equals(Platform, "All", StringComparison.OrdinalIgnoreCase)) {
				x = doc.CreateElement("PLATFORM");
				x.InnerText = Platform;
				el.AppendChild(x);
			}
			
			return el;
		}
	}
}
