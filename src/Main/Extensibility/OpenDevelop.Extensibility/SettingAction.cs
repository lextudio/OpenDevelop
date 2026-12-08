using System;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Commands;

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>
	/// A button the options page shows under a setting, as VisualStudio.Extensibility's SettingAction: clicking it runs
	/// <see cref="Execute"/> in the extension, in process or in its add-in host.
	/// </summary>
	public sealed class SettingAction
	{
		/// <summary>Runs the action: <paramref name="settingId"/> is the full id of the setting it belongs to (VS passes a
		/// SettingIdentifier), and <paramref name="clientContext"/> carries the IDE's active document and selection.</summary>
		public delegate Task ExecuteDelegate(string settingId, IClientContext clientContext, CancellationToken cancellationToken);

		public SettingAction(string title)
		{
			if (string.IsNullOrWhiteSpace(title))
				throw new ArgumentException("A setting action needs a title.", nameof(title));
			Title = title;
		}

		/// <summary>The button's text; "%Key%" is localized as other display names are.</summary>
		public string Title { get; }

		/// <summary>When the button can be clicked, evaluated over the values on the page; null for always.</summary>
		public SettingRule? EnabledWhen { get; init; }

		/// <summary>What the button does; null for a button that does nothing.</summary>
		public ExecuteDelegate? Execute { get; init; }
	}

	/// <summary>Finds and runs a <see cref="SettingAction"/> of a <c>[Contribution]</c> setting for the IDE.</summary>
	public static class SettingActionHost
	{
		/// <summary>
		/// Runs action <paramref name="index"/> of the setting held by the static property <paramref name="propertyName"/>
		/// of <paramref name="declaringType"/>.
		/// </summary>
		public static Task InvokeAsync(Type declaringType, string propertyName, int index, IClientContext clientContext, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(declaringType);
			ArgumentNullException.ThrowIfNull(clientContext);
			var property = declaringType.GetProperty(propertyName ?? throw new ArgumentNullException(nameof(propertyName)),
				System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
				?? throw new InvalidOperationException($"{declaringType.FullName} has no static property {propertyName}.");
			var setting = property.GetValue(null) as Setting
				?? throw new InvalidOperationException($"{declaringType.FullName}.{propertyName} is not a setting.");
			if (index < 0 || index >= setting.Actions.Length || setting.Actions[index] == null)
				throw new InvalidOperationException($"{setting.Id} has no action {index}.");
			SettingAction.ExecuteDelegate? execute = setting.Actions[index].Execute;
			return execute == null ? Task.CompletedTask : execute(setting.FullId, clientContext, cancellationToken);
		}
	}
}
