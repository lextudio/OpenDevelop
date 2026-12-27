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
using ICSharpCode.AddInManager2.View;
using ICSharpCode.AddInManager2.ViewModel;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.AddInManager2
{
	[Contribution]
	public sealed class AddInManagerExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.AddInManager2", typeof(AddInManagerExtension).Assembly.GetName().Version ?? new Version(1, 0),
				"Andreas Weizel", "AddInManager 2nd Generation", "Allows installing and updating OpenDevelop AddIns."),
			// The manager works on the IDE's own add-in tree.
			RequiresInProcessHosting = true,
		};

#pragma warning disable OD0001 // Not an editor: the package opens in the AddIn Manager.
		[Contribution]
		public static HostContribution AddInPackages { get; } = HostContribution.DisplayBinding(typeof(AddInInstallBinding),
			@"\.odaddin$", secondary: false, "Install with AddIn manager", insertBefore: "Text", id: "AddInManager");
#pragma warning restore OD0001
	}

	/// <summary>Tools &gt; AddIn Manager.</summary>
	[Contribution]
	public sealed class ShowAddInManagerCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AddInManager.Title}") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> AddInManagerView.ShowAsync(Extensibility, showUpdates: false, cancellationToken);
	}

	/// <summary>At startup (which also loads the DevFlow probes): looks for add-in updates when the option is on.</summary>
	[Contribution]
	public sealed class AddInManagerStartupCommand : Command
	{
		static UpdateNotifier updateNotifier;

		public override CommandConfiguration CommandConfiguration => new("Look for add-in updates") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			AddInInstallBinding.SetExtensibility(Extensibility);
			if (!AddInManagerServices.Settings.AutoSearchForUpdates)
				return Task.CompletedTask;
			// The lookup is an optional convenience that starts on its own during every startup; it reads the
			// release lists of the trusted repositories (from the cache when recent) and never throws.
			updateNotifier = new UpdateNotifier(Extensibility);
			_ = updateNotifier.StartUpdateLookupAsync();
			return Task.CompletedTask;
		}
	}

	/// <summary>Tools &gt; Options &gt; AddIns &gt; General.</summary>
	[Contribution]
	public sealed class GeneralOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new("${res:AddInManager2.OptionPanel.Tree.General}") {
			Category = "${res:AddInManager2.OptionPanel.Tree.AddIns}",
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> Task.FromResult(new RemoteUserControl(new GeneralOptionsModel(), """
				<ContentControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
				                xmlns:v="clr-namespace:ICSharpCode.AddInManager2.View;assembly=ICSharpCode.AddInManager2">
				  <v:PackageOptionsView DataContext="{Binding ViewModel}" />
				</ContentControl>
				"""));
	}

	/// <summary>The General page's options, loaded when the page is created and stored when the dialog is accepted.</summary>
	public sealed class GeneralOptionsModel : OptionsPageModel
	{
		public GeneralOptionsModel()
		{
			ViewModel.Load();
			Saved += delegate { ViewModel.Save(); };
		}

		public PackageOptionsViewModel ViewModel { get; } = new PackageOptionsViewModel();
	}

	/// <summary>Tools &gt; Options &gt; AddIns &gt; Trusted Repositories.</summary>
	[Contribution]
	public sealed class TrustedRepositoriesOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new("${res:AddInManager2.OptionPanel.Tree.TrustedRepositories}") {
			Category = "${res:AddInManager2.OptionPanel.Tree.AddIns}",
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> Task.FromResult(new RemoteUserControl(new TrustedRepositoriesOptionsModel(), """
				<ContentControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
				                xmlns:v="clr-namespace:ICSharpCode.AddInManager2.View;assembly=ICSharpCode.AddInManager2">
				  <v:TrustedRepositoriesView DataContext="{Binding ViewModel}" />
				</ContentControl>
				"""));
	}

	/// <summary>The Trusted Repositories page's list, loaded when the page is created and stored when the dialog is accepted.</summary>
	public sealed class TrustedRepositoriesOptionsModel : OptionsPageModel
	{
		public TrustedRepositoriesOptionsModel()
		{
			ViewModel.Load();
			Saved += delegate { ViewModel.Save(); };
		}

		public TrustedRepositoriesViewModel ViewModel { get; } = new TrustedRepositoriesViewModel();
	}
}
