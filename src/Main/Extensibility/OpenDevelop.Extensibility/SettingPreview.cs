using System;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>A category's preview (VS's SettingPreview): the control its <see cref="Factory"/> creates is shown under the heading.</summary>
	public sealed class SettingPreview
	{
		public ISettingPreviewFactory? Factory { get; set; }
	}

	/// <summary>
	/// Creates a category's preview control (VS's ISettingPreviewFactory). VS passes a SettingIdentifier and its
	/// VisualStudioExtensibility as objects and returns an object; OpenDevelop passes the category's full id and the
	/// extension's <see cref="OpenDevelopExtensibility"/>, and returns a <see cref="RemoteUserControl"/>.
	/// </summary>
	public interface ISettingPreviewFactory
	{
		Task<RemoteUserControl> CreatePreviewControlAsync(string categoryId, OpenDevelopExtensibility extensibility, CancellationToken cancellationToken);
	}

	/// <summary>An <see cref="ISettingPreviewFactory"/> over a delegate (VS's SettingPreviewFactory.Create).</summary>
	public sealed class SettingPreviewFactory : ISettingPreviewFactory
	{
		readonly Func<string, OpenDevelopExtensibility, CancellationToken, Task<RemoteUserControl>> create;

		SettingPreviewFactory(Func<string, OpenDevelopExtensibility, CancellationToken, Task<RemoteUserControl>> create) => this.create = create;

		public static SettingPreviewFactory Create(Func<string, OpenDevelopExtensibility, CancellationToken, Task<RemoteUserControl>> create)
			=> new SettingPreviewFactory(create ?? throw new ArgumentNullException(nameof(create)));

		public Task<RemoteUserControl> CreatePreviewControlAsync(string categoryId, OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
			=> create(categoryId, extensibility, cancellationToken);
	}
}
