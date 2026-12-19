#nullable enable
using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
    /// <summary>
    /// Reads and writes <see cref="SemanticToken"/> exactly as System.Text.Json did through its constructor: an object of
    /// "Span" and "Type" (names after the options' naming policy, matched as the options say), unknown properties skipped,
    /// a missing span the default one and a missing or null type passed to the constructor as null, which rejects it. A
    /// semantic-token answer holds a token per identifier of the document and is sent again after every edit; the
    /// constructor path allocated argument state per token, and each token's type, one of a few classification names,
    /// was decoded into a new string.
    /// </summary>
    public sealed class SemanticTokenJsonConverter : JsonConverter<SemanticToken>
    {
        // The classification names seen so far, as UTF-8 and as the string handed out; copy-on-write so readers on any
        // thread need no lock. Bounded so a server sending arbitrary names cannot grow it without limit.
        const int MaxKnownTypes = 256;
        static (byte[] Utf8, string Value)[] knownTypes = Array.Empty<(byte[], string)>();

        public override SemanticToken? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return null;
            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException("Expected an object for " + nameof(SemanticToken) + ".");
            string spanName = TextJsonNames.Of(nameof(SemanticToken.Span), options);
            string typeName = TextJsonNames.Of(nameof(SemanticToken.Type), options);
            TextSpan span = default;
            string? type = null;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject) {
                if (reader.TokenType != JsonTokenType.PropertyName)
                    throw new JsonException();
                bool isSpan = TextJsonNames.Is(ref reader, spanName, options);
                bool isType = !isSpan && TextJsonNames.Is(ref reader, typeName, options);
                reader.Read();
                if (isSpan)
                    span = TextSpanJsonConverter.ReadSpan(ref reader, options);
                else if (isType)
                    type = ReadType(ref reader);
                else
                    TextJsonNames.SkipValue(ref reader);
            }
            return new SemanticToken(span, type!);
        }

        public override void Write(Utf8JsonWriter writer, SemanticToken value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WritePropertyName(TextJsonNames.Of(nameof(SemanticToken.Span), options));
            TextSpanJsonConverter.WriteSpan(writer, value.Span, options);
            writer.WriteString(TextJsonNames.Of(nameof(SemanticToken.Type), options), value.Type);
            writer.WriteEndObject();
        }

        static string? ReadType(ref Utf8JsonReader reader)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return null;
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException("Expected a string for " + nameof(SemanticToken.Type) + ".");
            if (reader.ValueIsEscaped || reader.HasValueSequence)
                return reader.GetString();
            ReadOnlySpan<byte> utf8 = reader.ValueSpan;
            var known = Volatile.Read(ref knownTypes);
            foreach (var entry in known) {
                if (utf8.SequenceEqual(entry.Utf8))
                    return entry.Value;
            }
            string value = reader.GetString()!;
            if (known.Length < MaxKnownTypes) {
                var grown = new (byte[], string)[known.Length + 1];
                known.CopyTo(grown, 0);
                grown[known.Length] = (utf8.ToArray(), value);
                // A lost race only drops this entry; the next token of the same type adds it again.
                Interlocked.CompareExchange(ref knownTypes, grown, known);
            }
            return value;
        }
    }
}
