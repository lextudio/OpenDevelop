using System;
using System.Text.Json;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.LanguageServices;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The wire form of <see cref="SemanticToken"/> on the Roslyn host's JSON-RPC connection. Its converter must keep the form
/// and acceptance System.Text.Json gave it through its constructor, recorded here from that path.
/// </summary>
public sealed class SemanticTokenJsonTests
{
	static JsonSerializerOptions Options => DesignerJsonRpc.CreateFormatter().JsonSerializerOptions;

	const string Span = "{\"Start\":{\"Line\":1,\"Column\":2},\"End\":{\"Line\":1,\"Column\":5}}";

	static readonly TextSpan expectedSpan = new(new TextPosition(1, 2), new TextPosition(1, 5));

	[Fact]
	public void WritesTheConstructorForm()
		=> Assert.Equal("{\"Span\":{\"Start\":{\"Line\":1,\"Column\":2},\"End\":{\"Line\":3,\"Column\":4}},\"Type\":\"k\"}",
			JsonSerializer.Serialize(new SemanticToken(new TextSpan(new TextPosition(1, 2), new TextPosition(3, 4)), "k"), Options));

	[Fact]
	public void ReadsPropertiesInAnyOrderAndSkipsUnknownOnes()
	{
		var token = JsonSerializer.Deserialize<SemanticToken>("{\"Type\":\"x\",\"Junk\":[1,{\"Type\":\"y\"}],\"Span\":" + Span + "}", Options)!;
		Assert.Equal(expectedSpan, token.Span);
		Assert.Equal("x", token.Type);
	}

	[Fact]
	public void ReusesTheStringOfATypeNameSeenBefore()
	{
		var tokens = JsonSerializer.Deserialize<SemanticToken[]>(
			"[{\"Span\":" + Span + ",\"Type\":\"semanticTokenTest\"},{\"Span\":" + Span + ",\"Type\":\"semanticTokenTest\"},{\"Span\":" + Span + ",\"Type\":\"semanticTokenTes\\u0074\"}]", Options)!;
		Assert.Same(tokens[0].Type, tokens[1].Type);
		Assert.Equal("semanticTokenTest", tokens[2].Type);
	}

	[Fact]
	public void KeepsTheOldDefaultsAndErrors()
	{
		Assert.Null(JsonSerializer.Deserialize<SemanticToken>("null", Options));
		Assert.Equal(default, JsonSerializer.Deserialize<SemanticToken>("{\"Type\":\"x\"}", Options)!.Span);
		Assert.Equal("ab", JsonSerializer.Deserialize<SemanticToken>("{\"Type\":\"a\\u0062\"}", Options)!.Type);
		Assert.Throws<ArgumentNullException>(() => JsonSerializer.Deserialize<SemanticToken>("{\"Span\":" + Span + "}", Options));
		Assert.Throws<ArgumentNullException>(() => JsonSerializer.Deserialize<SemanticToken>("{\"Type\":null}", Options));
		Assert.Throws<ArgumentNullException>(() => JsonSerializer.Deserialize<SemanticToken>("{\"type\":\"x\"}", Options));
		Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SemanticToken>("{\"Type\":5}", Options));
		Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SemanticToken>("[1]", Options));
	}

	[Fact]
	public void FollowsTheOptionsNamingPolicy()
	{
		var camel = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
		string json = JsonSerializer.Serialize(new SemanticToken(expectedSpan, "k"), camel);
		Assert.Equal("{\"span\":{\"start\":{\"line\":1,\"column\":2},\"end\":{\"line\":1,\"column\":5}},\"type\":\"k\"}", json);
		Assert.Equal("k", JsonSerializer.Deserialize<SemanticToken>(json, camel)!.Type);
	}
}
