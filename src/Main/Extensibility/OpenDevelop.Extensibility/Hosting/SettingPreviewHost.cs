using System;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;
using System.Diagnostics.CodeAnalysis;

namespace OpenDevelop.Extensibility.Hosting
{
	/// <summary>Finds and creates the preview of a <c>[Contribution]</c> setting's category for the IDE.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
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
