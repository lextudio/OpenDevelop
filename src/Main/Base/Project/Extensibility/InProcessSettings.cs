using System;
using System.Linq;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Settings;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// Lets the <see cref="ExternalSettingsProvider"/> of an in-process extension describe options it already keeps in an
	/// object of its own: each setting reads and writes a property, on the UI thread, where such options raise their events.
	/// </summary>
	public static class InProcessSettings
	{
		/// <summary>Reads the setting with <paramref name="get"/> and stores it with <paramref name="set"/>.</summary>
		public static TSetting BoundTo<TSetting, T>(this TSetting setting, Func<T> get, Action<T> set) where TSetting : ExternalSetting.Setting<T>
		{
			if (setting == null)
				throw new ArgumentNullException(nameof(setting));
			if (get == null)
				throw new ArgumentNullException(nameof(get));
			if (set == null)
				throw new ArgumentNullException(nameof(set));
			// The options dialog waits for both with the joinable task factory, so the switch does not block it.
			setting.GetValue = async (id, cancellationToken) => {
				await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
				return ExternalSettingOperationResult<T>.Success(get());
			};
			setting.SetValue = async (value, id, cancellationToken) => {
				await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
				set(value);
				return ExternalSettingOperationResult.Success();
			};
			return setting;
		}

		/// <summary>A check box over a property.</summary>
		public static ExternalSetting.Boolean Boolean(string id, string displayName, Func<bool> get, Action<bool> set)
			=> new ExternalSetting.Boolean(id, displayName).BoundTo(get, set);

		/// <summary>A number between two limits over a property.</summary>
		public static ExternalSetting.Integer Integer(string id, string displayName, int minimum, int maximum, Func<int> get, Action<int> set)
			=> new ExternalSetting.Integer(id, displayName) { Minimum = minimum, Maximum = maximum }.BoundTo(get, set);

		/// <summary>
		/// A choice among names computed when the page opens, such as the themes or programs found; the current value is
		/// offered too when it is none of them.
		/// </summary>
		public static ExternalSetting.Enum Choice(string id, string displayName, Func<EnumSettingEntry[]> choices, Func<string> get, Action<string> set)
		{
			if (choices == null)
				throw new ArgumentNullException(nameof(choices));
			ExternalSetting.Enum setting = new ExternalSetting.Enum(id, displayName).BoundTo(get, set);
			setting.GetEnumValues = (settingId, cancellationToken) => Task.Run(() => {
				EnumSettingEntry[] entries = choices();
				string current = get();
				if (current != null && !entries.Any(e => e.Id == current))
					entries = entries.Prepend(new EnumSettingEntry(current, current)).ToArray();
				return ExternalSettingOperationResult<EnumSettingEntry[]>.Success(entries);
			}, cancellationToken);
			return setting;
		}
	}
}
