using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Editor
{
	/// <summary>The outcome of reading an editor option, as VisualStudio.Extensibility's <c>IEditorOptionValue</c>.</summary>
	public interface IEditorOptionValue
	{
		bool Succeeded { get; }

		/// <summary>The value; throws when <see cref="Succeeded"/> is false.</summary>
		object? Value { get; }

		/// <summary>Why the value could not be read; null when <see cref="Succeeded"/>.</summary>
		string? Error { get; }

		/// <summary>The value, or the type's default when the read failed.</summary>
		object? ValueOrDefault { get; }
	}

	/// <summary>The outcome of reading an editor option, as VisualStudio.Extensibility's <c>EditorOptionValue&lt;T&gt;</c>.</summary>
	public readonly struct EditorOptionValue<T> : IEditorOptionValue
	{
		readonly T value;

		/// <summary>A value that was read.</summary>
		public EditorOptionValue(T value)
		{
			this.value = value;
			Error = null;
		}

		EditorOptionValue(string error)
		{
			value = default!;
			Error = error;
		}

		/// <summary>A value that could not be read, and why.</summary>
		public static EditorOptionValue<T> Failed(string error) =>
			new EditorOptionValue<T>(string.IsNullOrEmpty(error) ? throw new ArgumentException("An error is required.", nameof(error)) : error);

		public bool Succeeded => Error == null;

		public string? Error { get; }

		public T Value => Succeeded ? value : throw new InvalidOperationException("The editor option could not be read: " + Error);

		public T ValueOrDefault => value;

		object? IEditorOptionValue.Value => Value;

		object? IEditorOptionValue.ValueOrDefault => ValueOrDefault;
	}

	/// <summary>An editor option an extension can read, as VisualStudio.Extensibility's <c>IEditorOption&lt;T&gt;</c>.</summary>
	public interface IEditorOption<T>
	{
		/// <summary>The option's name, such as <c>Tabs/TabSize</c>.</summary>
		string Name { get; }

		/// <summary>Reads the option from the values the IDE reported for an editor (name to invariant-culture text).</summary>
		EditorOptionValue<T> GetValue(IReadOnlyDictionary<string, string> values);
	}

	/// <summary>
	/// An editor option of type <typeparamref name="T"/>, after VisualStudio.Extensibility's <c>EditorOption&lt;T, S&gt;</c>;
	/// the IDE reports options as invariant-culture text, so there is no separate serialized type.
	/// </summary>
	public abstract class EditorOption<T> : IEditorOption<T>
	{
		readonly Func<string, T> parse;

		/// <param name="name">The option's name, such as <c>Tabs/TabSize</c>.</param>
		/// <param name="parse">Turns the IDE's invariant-culture text into a value; null for the built-in types.</param>
		protected EditorOption(string name, Func<string, T>? parse = null)
		{
			if (string.IsNullOrWhiteSpace(name))
				throw new ArgumentException("An option name is required.", nameof(name));
			Name = name;
			this.parse = parse ?? DefaultParse;
		}

		public string Name { get; }

		public EditorOptionValue<T> GetValue(IReadOnlyDictionary<string, string> values)
		{
			if (values == null)
				throw new ArgumentNullException(nameof(values));
			if (!values.TryGetValue(Name, out string? text))
				return EditorOptionValue<T>.Failed("OpenDevelop does not report the editor option " + Name + ".");
			try {
				return new EditorOptionValue<T>(parse(text));
			} catch (Exception ex) when (ex is FormatException || ex is OverflowException || ex is InvalidCastException) {
				return EditorOptionValue<T>.Failed("The editor option " + Name + " has an invalid value: " + text);
			}
		}

		static T DefaultParse(string text) => (T)Convert.ChangeType(text, typeof(T), CultureInfo.InvariantCulture);
	}

	/// <summary>An option of a document's editor, as VisualStudio.Extensibility's <c>TextDocumentOption&lt;T&gt;</c>.</summary>
	public sealed class TextDocumentOption<T> : EditorOption<T>
	{
		public TextDocumentOption(string name, Func<string, T>? parse = null)
			: base(name, parse)
		{
		}
	}

	/// <summary>An option of a text view, as VisualStudio.Extensibility's <c>TextViewOption&lt;T&gt;</c>.</summary>
	public sealed class TextViewOption<T> : EditorOption<T>
	{
		public TextViewOption(string name, Func<string, T>? parse = null)
			: base(name, parse)
		{
		}
	}

	/// <summary>The document options OpenDevelop reports, as VisualStudio.Extensibility's <c>KnownDocumentOptions</c>.</summary>
	public static class KnownDocumentOptions
	{
		/// <summary>The width of a tab, in columns (OpenDevelop's indentation size).</summary>
		public static TextDocumentOption<int> TabSizeOption { get; } = new("Tabs/TabSize");

		/// <summary>Whether pressing Tab inserts spaces.</summary>
		public static TextDocumentOption<bool> ConvertTabsToSpacesOption { get; } = new("Tabs/ConvertTabsToSpaces");
	}

	/// <summary>
	/// The view options of VisualStudio.Extensibility's <c>KnownViewOptions</c>. OpenDevelop does not report either yet, so
	/// reading them fails (<see cref="EditorOptionValue{T}.Succeeded"/> is false); an extension falls back to its default.
	/// </summary>
	public static class KnownViewOptions
	{
		/// <summary>Whether the view is read-only.</summary>
		public static TextViewOption<bool> ProhibitUserInputOption { get; } = new("TextView/ProhibitUserInput");

		public static TextViewOption<double> LineSpacingOption { get; } = new("TextView/LineSpacing");
	}
}
