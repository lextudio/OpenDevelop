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
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace ICSharpCode.GitAddIn
{
	/// <summary>
	/// The Git settings, shown on their Tools &gt; Options page. The values are kept current through the new API's
	/// setting subscriptions (<see cref="ObserveAsync"/>), so the file event handlers can read them at once.
	/// </summary>
	public static class AddInOptions
	{
		[OpenDevelop.Extensibility.Contribution]
		public static Setting<bool> AutomaticallyAddFilesSetting { get; } = Setting.Boolean("ICSharpCode.Git.AutomaticallyAddFiles", "${res:AddIns.Git.SettingAddNewFiles}", true);

		[OpenDevelop.Extensibility.Contribution]
		public static Setting<bool> AutomaticallyDeleteFilesSetting { get; } = Setting.Boolean("ICSharpCode.Git.AutomaticallyDeleteFiles", "${res:AddIns.Git.SettingRemoveDeletedFiles}", true);

		[OpenDevelop.Extensibility.Contribution]
		public static Setting<string> PathToGitSetting { get; } = Setting.String("ICSharpCode.Git.PathToGit", "${res:AddIns.Git.SettingPathToGit}", "");

		[OpenDevelop.Extensibility.Contribution]
		public static Setting<int> CommitCountSetting { get; } = Setting.Integer("ICSharpCode.Git.CommitCount", "${res:AddIns.Git.SettingCommitCount}", 300, 50, 10000);

		[OpenDevelop.Extensibility.Contribution]
		public static Setting<bool> AskForTagsSetting { get; } = Setting.Boolean("ICSharpCode.Git.AskForTags", "${res:AddIns.Git.SettingAskForTags}", true);

		static volatile bool automaticallyAddFiles = true;
		static volatile bool automaticallyDeleteFiles = true;
		static volatile string pathToGit;
		static volatile int commitCount = 300;
		static volatile bool askForTags = true;

		/// <summary>Follows the settings for as long as the result is not disposed; the defaults apply until the first values arrive.</summary>
		public static async Task<IDisposable> ObserveAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
		{
			var settings = extensibility.Settings();
			IDisposable add = await settings.SubscribeAsync(AutomaticallyAddFilesSetting, cancellationToken, value => automaticallyAddFiles = value);
			IDisposable delete = await settings.SubscribeAsync(AutomaticallyDeleteFilesSetting, cancellationToken, value => automaticallyDeleteFiles = value);
			IDisposable path = await settings.SubscribeAsync(PathToGitSetting, cancellationToken, value => pathToGit = string.IsNullOrWhiteSpace(value) ? null : value.Trim());
			IDisposable count = await settings.SubscribeAsync(CommitCountSetting, cancellationToken, value => commitCount = value);
			IDisposable tags = await settings.SubscribeAsync(AskForTagsSetting, cancellationToken, value => askForTags = value);
			return new Subscriptions(add, delete, path, count, tags);
		}

		sealed class Subscriptions : IDisposable
		{
			readonly IDisposable[] items;

			public Subscriptions(params IDisposable[] items) => this.items = items;

			public void Dispose()
			{
				foreach (IDisposable item in items)
					item.Dispose();
			}
		}

		public static bool AutomaticallyAddFiles => automaticallyAddFiles;

		public static bool AutomaticallyDeleteFiles => automaticallyDeleteFiles;

		/// <summary>The configured git executable, or <c>null</c> to find it.</summary>
		public static string PathToGit => pathToGit;

		public static int CommitCount => commitCount;

		public static bool AskForTags => askForTags;
	}
}
