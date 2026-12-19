#nullable enable
using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
    /// <summary>
    /// Reads and writes <see cref="TextPosition"/> exactly as System.Text.Json did through its <c>[JsonConstructor]</c>:
    /// an object of "Line" and "Column" (names after the options' naming policy, matched as the options say), unknown
    /// properties skipped, a missing value passed to the constructor as 0. The Roslyn host sends many positions with every
    /// answer, and the constructor path allocated argument state for each one.
    /// </summary>
    public sealed class TextPositionJsonConverter : JsonConverter<TextPosition>
    {
        public override TextPosition Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => ReadPosition(ref reader, options);

        public override void Write(Utf8JsonWriter writer, TextPosition value, JsonSerializerOptions options)
            => WritePosition(writer, value, options);

        internal static TextPosition ReadPosition(ref Utf8JsonReader reader, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException("Expected an object for " + nameof(TextPosition) + ".");
            string lineName = TextJsonNames.Of(nameof(TextPosition.Line), options);
            string columnName = TextJsonNames.Of(nameof(TextPosition.Column), options);
            int line = 0, column = 0;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject) {
                if (reader.TokenType != JsonTokenType.PropertyName)
                    throw new JsonException();
                bool isLine = TextJsonNames.Is(ref reader, lineName, options);
                bool isColumn = !isLine && TextJsonNames.Is(ref reader, columnName, options);
                reader.Read();
                if (isLine)
                    line = TextJsonNames.ReadInt32(ref reader);
                else if (isColumn)
                    column = TextJsonNames.ReadInt32(ref reader);
                else
                    TextJsonNames.SkipValue(ref reader);
            }
            return new TextPosition(line, column);
        }

        internal static void WritePosition(Utf8JsonWriter writer, TextPosition value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteNumber(TextJsonNames.Of(nameof(TextPosition.Line), options), value.Line);
            writer.WriteNumber(TextJsonNames.Of(nameof(TextPosition.Column), options), value.Column);
            writer.WriteEndObject();
        }
    }

    /// <summary>
    /// Reads and writes <see cref="TextSpan"/> as an object of "Start" and "End" positions, as
    /// <see cref="TextPositionJsonConverter"/> does for a position; a missing position is the default one, which the
    /// span's constructor accepts as before.
    /// </summary>
    public sealed class TextSpanJsonConverter : JsonConverter<TextSpan>
    {
        public override TextSpan Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => ReadSpan(ref reader, options);

        public override void Write(Utf8JsonWriter writer, TextSpan value, JsonSerializerOptions options)
            => WriteSpan(writer, value, options);

        internal static TextSpan ReadSpan(ref Utf8JsonReader reader, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException("Expected an object for " + nameof(TextSpan) + ".");
            string startName = TextJsonNames.Of(nameof(TextSpan.Start), options);
            string endName = TextJsonNames.Of(nameof(TextSpan.End), options);
            TextPosition start = default, end = default;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject) {
                if (reader.TokenType != JsonTokenType.PropertyName)
                    throw new JsonException();
                bool isStart = TextJsonNames.Is(ref reader, startName, options);
                bool isEnd = !isStart && TextJsonNames.Is(ref reader, endName, options);
                reader.Read();
                if (isStart)
                    start = TextPositionJsonConverter.ReadPosition(ref reader, options);
                else if (isEnd)
                    end = TextPositionJsonConverter.ReadPosition(ref reader, options);
                else
                    TextJsonNames.SkipValue(ref reader);
            }
            return new TextSpan(start, end);
        }

        internal static void WriteSpan(Utf8JsonWriter writer, TextSpan value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WritePropertyName(TextJsonNames.Of(nameof(TextSpan.Start), options));
            TextPositionJsonConverter.WritePosition(writer, value.Start, options);
            writer.WritePropertyName(TextJsonNames.Of(nameof(TextSpan.End), options));
            TextPositionJsonConverter.WritePosition(writer, value.End, options);
            writer.WriteEndObject();
        }
    }

    static class TextJsonNames
    {
        internal static string Of(string name, JsonSerializerOptions options)
            => options.PropertyNamingPolicy?.ConvertName(name) ?? name;

        internal static bool Is(ref Utf8JsonReader reader, string name, JsonSerializerOptions options)
            => options.PropertyNameCaseInsensitive
                ? string.Equals(reader.GetString(), name, StringComparison.OrdinalIgnoreCase)
                : reader.ValueTextEquals(name);

        // Skip throws when the reader holds a partial buffer (DeserializeAsync over a stream) even though the serializer
        // has buffered this whole value for the converter; TrySkip succeeds then.
        internal static void SkipValue(ref Utf8JsonReader reader)
        {
            if (!reader.TrySkip())
                throw new JsonException("Incomplete JSON value.");
        }

        internal static int ReadInt32(ref Utf8JsonReader reader)
        {
            if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out int value))
                throw new JsonException("Expected a 32-bit integer.");
            return value;
        }
    }
}
