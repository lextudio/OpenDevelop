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

	/// <summary>Finds and creates the preview of a <c>[Contribution]</c> setting's category for the IDE.</summary>
	public static class SettingPreviewHost
	{
		/// <summary>
		/// The preview control of the category <paramref name="categoryId"/> (a full id) of the setting held by the static
		/// property <paramref name="propertyName"/> of <paramref name="declaringType"/>.
		/// </summary>
		public static async Task<RemoteUserControl> CreateAsync(Type declaringType, string propertyName, string categoryId, OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(declaringType);
			ArgumentNullException.ThrowIfNull(categoryId);
			ArgumentNullException.ThrowIfNull(extensibility);
			var property = declaringType.GetProperty(propertyName ?? throw new ArgumentNullException(nameof(propertyName)),
				System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
				?? throw new InvalidOperationException($"{declaringType.FullName} has no static property {propertyName}.");
			var setting = property.GetValue(null) as Setting
				?? throw new InvalidOperationException($"{declaringType.FullName}.{propertyName} is not a setting.");
			SettingCategory? category = setting.ParentCategory;
			while (category != null && category.FullId != categoryId)
				category = category.ParentCategory;
			ISettingPreviewFactory factory = category?.Preview?.Factory
				?? throw new InvalidOperationException($"{setting.Id} has no category {categoryId} with a preview.");
			return await factory.CreatePreviewControlAsync(categoryId, extensibility, cancellationToken).ConfigureAwait(false)
				?? throw new InvalidOperationException($"The preview of {categoryId} created no control.");
		}
	}
}
