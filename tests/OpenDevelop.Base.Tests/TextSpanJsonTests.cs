using System;
using System.Text.Json;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.LanguageServices;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The wire form of <see cref="TextSpan"/> and <see cref="TextPosition"/> on the Roslyn host's JSON-RPC connection, which
/// sends many of them with every semantic and lens answer. Their converters must keep the form System.Text.Json gave them
/// through their constructors.
/// </summary>
public sealed class TextSpanJsonTests
{
	static JsonSerializerOptions Options => DesignerJsonRpc.CreateFormatter().JsonSerializerOptions;

	[Fact]
	public void WritesTheConstructorForm()
	{
		var span = new TextSpan(new TextPosition(2, 3), new TextPosition(4, 5));
		Assert.Equal("{\"Start\":{\"Line\":2,\"Column\":3},\"End\":{\"Line\":4,\"Column\":5}}", JsonSerializer.Serialize(span, Options));
		Assert.Equal("{\"Line\":7,\"Column\":1}", JsonSerializer.Serialize(new TextPosition(7, 1), Options));
	}

	[Fact]
	public void RoundTripsSpansInsideOtherObjects()
	{
		var change = new TextChange(new TextSpan(new TextPosition(1, 1), new TextPosition(10, 42)), "x");
		string json = JsonSerializer.Serialize(new[] { change, change }, Options);
		var read = JsonSerializer.Deserialize<TextChange[]>(json, Options)!;
		Assert.Equal(2, read.Length);
		Assert.Equal(change.Span, read[1].Span);
		Assert.Equal("x", read[1].NewText);
	}

	[Fact]
	public void ReadsPropertiesInAnyOrderAndSkipsUnknownOnes()
	{
		var span = JsonSerializer.Deserialize<TextSpan>(
			"{\"Extra\":[1,{\"Line\":9}],\"End\":{\"Column\":5,\"Line\":4,\"More\":null},\"Start\":{\"Line\":2,\"Column\":3}}", Options);
		Assert.Equal(new TextSpan(new TextPosition(2, 3), new TextPosition(4, 5)), span);
	}

	[Fact]
	public async System.Threading.Tasks.Task ReadsFromAStreamInSmallBuffers()
	{
		var options = new JsonSerializerOptions(Options) { DefaultBufferSize = 1 };
		string one = "{\"Unknown\":{\"Deep\":[1,2,3,{\"x\":\"yyyyyyyy\"}]},\"Start\":{\"Line\":2,\"Column\":3,\"Other\":[4]},\"End\":{\"Line\":4,\"Column\":5}}";
		using var stream = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes("[" + one + "," + one + "]"));
		var spans = await JsonSerializer.DeserializeAsync<TextSpan[]>(stream, options);
		Assert.Equal(new[] { new TextSpan(new TextPosition(2, 3), new TextPosition(4, 5)), new TextSpan(new TextPosition(2, 3), new TextPosition(4, 5)) }, spans);
	}

	[Fact]
	public void NamesAreCaseSensitiveAsBefore()
	{
		// "line"/"column" are not "Line"/"Column", so the constructor gets 0 and rejects it, as it did.
		Assert.Throws<ArgumentOutOfRangeException>(() => JsonSerializer.Deserialize<TextPosition>("{\"line\":2,\"column\":1}", Options));
		Assert.Throws<ArgumentOutOfRangeException>(() => JsonSerializer.Deserialize<TextPosition>("{\"Line\":2}", Options));
	}

	[Fact]
	public void FollowsTheOptionsNamingPolicyAndCaseInsensitivity()
	{
		var camel = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
		Assert.Equal("{\"start\":{\"line\":1,\"column\":2},\"end\":{\"line\":3,\"column\":4}}",
			JsonSerializer.Serialize(new TextSpan(new TextPosition(1, 2), new TextPosition(3, 4)), camel));
		var insensitive = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
		Assert.Equal(new TextPosition(2, 1), JsonSerializer.Deserialize<TextPosition>("{\"line\":2,\"COLUMN\":1}", insensitive));
	}

	[Theory]
	[InlineData("null")]
	[InlineData("[2,1]")]
	[InlineData("{\"Line\":\"2\",\"Column\":1}")]
	[InlineData("{\"Line\":2.5,\"Column\":1}")]
	public void RejectsWhatTheConstructorPathRejected(string json)
		=> Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TextPosition>(json, Options));
}
