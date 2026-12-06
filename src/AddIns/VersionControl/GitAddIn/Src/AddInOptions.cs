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
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace ICSharpCode.GitAddIn
{
	/// <summary>The Git settings, shown on their Tools &gt; Options page; read synchronously here (in process).</summary>
	public static class AddInOptions
	{
		[OpenDevelop.Extensibility.Contribution]
		public static Setting<bool> AutomaticallyAddFilesSetting { get; } = Setting.Boolean("ICSharpCode.Git.AutomaticallyAddFiles", "Automatically add new files to Git", true);

		[OpenDevelop.Extensibility.Contribution]
		public static Setting<bool> AutomaticallyDeleteFilesSetting { get; } = Setting.Boolean("ICSharpCode.Git.AutomaticallyDeleteFiles", "Automatically remove deleted files from Git", true);

		[OpenDevelop.Extensibility.Contribution]
		public static Setting<string> PathToGitSetting { get; } = Setting.String("ICSharpCode.Git.PathToGit", "Path to git (empty: find it)", "");

		static T Read<T>(Setting<T> setting) => setting.Parse(SD.PropertyService.Get<string>(SDExtensibilityHost.SettingKey(setting.Id), null));

		public static bool AutomaticallyAddFiles => Read(AutomaticallyAddFilesSetting);

		public static bool AutomaticallyDeleteFiles => Read(AutomaticallyDeleteFilesSetting);

		/// <summary>The configured git executable, or <c>null</c> to find it.</summary>
		public static string PathToGit {
			get {
				string path = Read(PathToGitSetting);
				return string.IsNullOrWhiteSpace(path) ? null : path.Trim();
			}
		}
	}
}
