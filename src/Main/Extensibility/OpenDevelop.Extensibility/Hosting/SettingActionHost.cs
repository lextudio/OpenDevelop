using System;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Settings;
using System.Diagnostics.CodeAnalysis;

namespace OpenDevelop.Extensibility.Hosting
{
	/// <summary>Finds and runs a <see cref="SettingAction"/> of a <c>[Contribution]</c> setting for the IDE.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public static class SettingActionHost
	{
		/// <summary>
		/// Runs action <paramref name="index"/> of the setting held by the static property <paramref name="propertyName"/>
		/// of <paramref name="declaringType"/>, or with <paramref name="categoryId"/> (a full id) of that setting's category.
		/// </summary>
		public static Task InvokeAsync(Type declaringType, string propertyName, string? categoryId, int index, IClientContext clientContext, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(declaringType);
			ArgumentNullException.ThrowIfNull(clientContext);
			var property = declaringType.GetProperty(propertyName ?? throw new ArgumentNullException(nameof(propertyName)),
				System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
				?? throw new InvalidOperationException($"{declaringType.FullName} has no static property {propertyName}.");
			var setting = property.GetValue(null) as Setting
				?? throw new InvalidOperationException($"{declaringType.FullName}.{propertyName} is not a setting.");
			string ownerId = setting.FullId;
			SettingAction[]? actions = setting.Actions;
			if (categoryId != null) {
				SettingCategory? category = setting.ParentCategory;
				while (category != null && category.FullId != categoryId)
					category = category.ParentCategory;
				if (category == null)
					throw new InvalidOperationException($"{setting.Id} is not in the category {categoryId}.");
				ownerId = category.FullId;
				actions = category.Actions;
			}
			if (actions == null || index < 0 || index >= actions.Length || actions[index] == null)
				throw new InvalidOperationException($"{ownerId} has no action {index}.");
			SettingAction.ExecuteDelegate? execute = actions[index].Execute;
			return execute == null ? Task.CompletedTask : execute(ownerId, clientContext, cancellationToken);
		}
	}
}
