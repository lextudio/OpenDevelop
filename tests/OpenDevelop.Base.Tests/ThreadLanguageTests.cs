using System.Globalization;
using System.Windows.Interop;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>After a change of the UI language the dialogs of the decompiler stayed in the old one until a restart.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class ThreadLanguageTests
{
	static readonly CultureInfo Old = CultureInfo.GetCultureInfo("en"), New = CultureInfo.GetCultureInfo("ru");

	/// <summary>As the resource service does it, called by the async OK of the Options dialog.</summary>
	static async Task ChangeLanguage(bool keep)
	{
		CultureInfo.CurrentUICulture = New;
		CultureInfo.DefaultThreadCurrentUICulture = New;
		if (keep)
			ThreadLanguage.Keep(Dispatcher.CurrentDispatcher);
		await Task.CompletedTask;
	}

	static void RunOperations()
	{
		var frame = new DispatcherFrame();
		Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
		Dispatcher.PushFrame(frame);
	}

	static void InTwoLanguages(Action test)
	{
		var chosenBefore = CultureInfo.DefaultThreadCurrentUICulture;
		var threadBefore = CultureInfo.CurrentUICulture;
		try {
			CultureInfo.CurrentUICulture = Old;
			test();
		} finally {
			CultureInfo.DefaultThreadCurrentUICulture = chosenBefore;
			CultureInfo.CurrentUICulture = threadBefore;
		}
	}

	[UITheory]
	[InlineData(false, "en")]
	[InlineData(true, "ru")]
	public void TheThreadKeepsTheLanguageOnlyWithAnOperationOfItsOwn(bool keep, string expected) => InTwoLanguages(() => {
		_ = ChangeLanguage(keep);
		Assert.Equal("en", CultureInfo.CurrentUICulture.Name);

		RunOperations();

		Assert.Equal(expected, CultureInfo.CurrentUICulture.Name);
	});

	[UIFact]
	public void TheLanguageIsSetAgainAfterADialogThatAsyncCodeOpened() => InTwoLanguages(() => {
		async Task Open()
		{
			ComponentDispatcher.PushModal();
			_ = ChangeLanguage(keep: true);
			RunOperations();
			ComponentDispatcher.PopModal();
			await Task.CompletedTask;
		}
		_ = Open();
		Assert.Equal("en", CultureInfo.CurrentUICulture.Name);

		RunOperations();

		Assert.Equal("ru", CultureInfo.CurrentUICulture.Name);
	});
}
