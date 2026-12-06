using System;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.Data.Addin
{
	[Contribution]
	public sealed class DataExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.Data.Addin", new Version(1, 0), "Philipp Maihart", "Data Addin", "Database Tools Addin for SharpDevelop"),
			// The explorer is a WPF control of this assembly and its database providers.
			RequiresInProcessHosting = true,
		};

		/// <summary>.edmx in the file dialogs.</summary>
		[Contribution]
		public static FileType EntityFrameworkFiles { get; } = new("ICSharpCode.Data.EntityFramework", "Entity Framework Files", ".edmx") {
			MimeType = "text/xml",
		};
	}

	/// <summary>The Database Explorer: connected databases and their schema.</summary>
	[Contribution]
	public sealed class DatabaseExplorerToolWindow : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration => new("${res:DataExplorer.PadTitle}");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> Task.FromResult(new RemoteUserControl(new DatabaseExplorerModel(), Xaml));

		internal const string Xaml = """
			<pad:DatabasesTreeViewUserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			                                  xmlns:pad="clr-namespace:ICSharpCode.Data.Addin.Pad;assembly=ICSharpCode.Data.Addin" />
			""";
	}

	/// <summary>The explorer's data context; the control keeps its own state.</summary>
	public sealed class DatabaseExplorerModel : NotifyPropertyChangedObject
	{
	}
}
