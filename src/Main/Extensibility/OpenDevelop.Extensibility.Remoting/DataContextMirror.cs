using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Extensibility.Remoting
{
	/// <summary>What the IDE needs to render a remote tool window: its XAML and a copy of its data context.</summary>
	public sealed class RemoteToolWindowContent
	{
		public int Id { get; set; }
		public string Xaml { get; set; } = "";
		/// <summary>The data context's value properties (strings, numbers, booleans) and their current values.</summary>
		public Dictionary<string, object?> Properties { get; set; } = new();
		/// <summary>The names of the data context's <see cref="AsyncCommand"/> properties.</summary>
		public List<string> Commands { get; set; } = new();
	}

	/// <summary>
	/// The extension-process side of a remote data context: reads the values the IDE copies, applies the IDE's writes,
	/// runs its commands, and reports its own changes through <c>onChanged</c>. A value the IDE wrote is not echoed back.
	/// </summary>
	public sealed class DataContextMirror : IDisposable
	{
		static readonly HashSet<Type> ValueTypes = new() {
			typeof(string), typeof(bool), typeof(int), typeof(long), typeof(double), typeof(float), typeof(decimal),
		};

		readonly object dataContext;
		readonly Dictionary<string, PropertyInfo> values;
		readonly Dictionary<string, AsyncCommand> commands;
		readonly Action<string, object?> onChanged;
		readonly AsyncLocal<string?> applying = new();

		public DataContextMirror(object dataContext, Action<string, object?> onChanged)
		{
			this.dataContext = dataContext ?? throw new ArgumentNullException(nameof(dataContext));
			this.onChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));
			PropertyInfo[] properties = dataContext.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
				.Where(p => p.GetIndexParameters().Length == 0 && p.CanRead).ToArray();
			values = properties.Where(p => ValueTypes.Contains(Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType))
				.ToDictionary(p => p.Name, StringComparer.Ordinal);
			commands = properties.Where(p => typeof(AsyncCommand).IsAssignableFrom(p.PropertyType))
				.Select(p => (p.Name, Command: (AsyncCommand?)p.GetValue(dataContext)))
				.Where(c => c.Command != null)
				.ToDictionary(c => c.Name, c => c.Command!, StringComparer.Ordinal);
			if (dataContext is INotifyPropertyChanged notifying)
				notifying.PropertyChanged += OnPropertyChanged;
		}

		public RemoteToolWindowContent Describe(int id, string xaml) => new() {
			Id = id,
			Xaml = xaml,
			Properties = values.ToDictionary(p => p.Key, p => p.Value.GetValue(dataContext), StringComparer.Ordinal),
			Commands = commands.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList(),
		};

		void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is null || !values.TryGetValue(e.PropertyName, out PropertyInfo? property))
				return;
			if (applying.Value == e.PropertyName)
				return;
			onChanged(e.PropertyName, property.GetValue(dataContext));
		}

		/// <summary>Applies a value the IDE's binding wrote, converted to the property's type.</summary>
		public void SetValue(string name, object? value)
		{
			if (!values.TryGetValue(name, out PropertyInfo? property) || !property.CanWrite)
				throw new ArgumentException($"{dataContext.GetType().Name} has no writable value property {name}.");
			Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
			object? converted = value is null ? null : Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
			applying.Value = name;
			try {
				property.SetValue(dataContext, converted);
			} finally {
				applying.Value = null;
			}
		}

		public Task InvokeCommandAsync(string name, object? parameter, CancellationToken cancellationToken)
		{
			if (!commands.TryGetValue(name, out AsyncCommand? command))
				throw new ArgumentException($"{dataContext.GetType().Name} has no command {name}.");
			return command.ExecuteAsync(parameter, cancellationToken);
		}

		public void Dispose()
		{
			if (dataContext is INotifyPropertyChanged notifying)
				notifying.PropertyChanged -= OnPropertyChanged;
		}
	}
}
