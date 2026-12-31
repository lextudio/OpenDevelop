using System.Windows;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor.Commands;
using ICSharpCode.SharpDevelop.Editor.Dialogs;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Roslyn;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class RenameDialogTests : IDisposable
{
	public RenameDialogTests() => AddInTestSupport.InitializeServices();

	public void Dispose() => SD.TearDownForUnitTests();

	[UIFact]
	public void TheChoiceOfOverloadsIsOnlyThereWhenItIsAsked()
	{
		Assert.Equal(Visibility.Collapsed, new RenameSymbolDialog(null) { HasOverloadChoice = false }.renameOverloadsCheckBox.Visibility);
		Assert.Equal(Visibility.Visible, new RenameSymbolDialog(null) { HasOverloadChoice = true }.renameOverloadsCheckBox.Visibility);
	}

	[Theory]
	[InlineData("Run", true)]
	[InlineData("value", false)]
	[InlineData("local", false)]
	[InlineData("Sample", false)]
	public async Task OnlyAMemberCanHaveOverloads(string name, bool expected)
	{
		const string source = "class Sample { int Run(int value) { int local = value; return local; } }";
		string directory = Directory.CreateTempSubdirectory("RenameDialog").FullName;
		try {
			var id = new DocumentId(Path.Combine(directory, "Sample.cs"));
			File.WriteAllText(id.FileName, source);
			using var service = new CSharpVBLanguageService();
			await service.UpsertDocumentAsync(id, source, TestContext.Current.CancellationToken);
			var kind = await service.GetSymbolKindAsync(id, source.IndexOf(name, StringComparison.Ordinal), TestContext.Current.CancellationToken);
			Assert.NotNull(kind);
			Assert.Equal(expected, RenameSymbolCommand.CanHaveOverloads(kind));
		} finally {
			Directory.Delete(directory, recursive: true);
		}
	}

	/// <summary>A language server tells no kinds, and does not take this choice.</summary>
	[Fact]
	public void ASymbolOfAnUnknownKindHasNoChoice() => Assert.False(RenameSymbolCommand.CanHaveOverloads(null));
}
