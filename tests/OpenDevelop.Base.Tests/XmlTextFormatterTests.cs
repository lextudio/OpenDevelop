using ICSharpCode.XmlEditor;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class XmlTextFormatterTests
{
	static string Format(string xml) => XmlTextFormatter.Format(xml, "  ").ReplaceLineEndings("\n");

	[Fact]
	public void AProjectInOneLineIsIndented_AndStaysAsItIsTheSecondTime()
	{
		string formatted = Format("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><Nullable></Nullable></PropertyGroup><ItemGroup><Using Include=\"System\" /></ItemGroup></Project>");
		Assert.Equal("""
			<Project Sdk="Microsoft.NET.Sdk">
			  <PropertyGroup>
			    <OutputType>Exe</OutputType>
			    <Nullable></Nullable>
			  </PropertyGroup>
			  <ItemGroup>
			    <Using Include="System" />
			  </ItemGroup>
			</Project>
			""".ReplaceLineEndings("\n"), formatted);
		Assert.Equal(formatted, Format(formatted));
	}

	[Fact]
	public void OneEmptyLineBetweenElementsAndACommentBehindOneAreKept()
		=> Assert.Equal("<a>\n  <b/> <!-- note -->\n\n  <!-- c -->\n  <c/>\n</a>\n", Format("<a>\n<b/> <!-- note -->\n\n\n\n      <!-- c -->\n  <c/></a>\n"));

	[Theory]
	[InlineData("<p>some <b>bold</b> <i>text</i></p>")]
	[InlineData("<a><![CDATA[<x></x><y></y>]]></a>")]
	[InlineData("<a xml:space=\"preserve\"><b> <c/></b> </a>")]
	[InlineData("<a\n    one=\"1 > 0\"\n    two='\"><'\n/>")]
	[InlineData("<a> </a>")]
	public void ContentThatMeansSomethingIsNotTouched(string xml) => Assert.Equal(xml, Format(xml));

	[Theory]
	[InlineData("<a><b></a>")]
	[InlineData("<a><b/>")]
	[InlineData("no xml")]
	public void WhatIsNotWellFormedStaysAsItIs(string xml) => Assert.Equal(xml, Format(xml));

	[Fact]
	public void DeclarationAndDocumentTypeComeFirst()
		=> Assert.Equal("<?xml version=\"1.0\"?>\n<!DOCTYPE a [<!ELEMENT a ANY>]>\n<a>\n  <?pi x?>\n  <b/>\n</a>",
			Format("<?xml version=\"1.0\"?><!DOCTYPE a [<!ELEMENT a ANY>]><a><?pi x?><b/></a>"));

	[Fact]
	public void TheLineEndingOfTheTextIsUsed()
		=> Assert.Equal("<a>\r\n  <b/>\r\n  <c/>\r\n</a>", XmlTextFormatter.Format("<a>\r\n<b/><c/></a>", "  "));
}
