using System;
using System.Collections.Generic;
using System.Windows.Media;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Base.Tests;
using OpenDevelop.Extensibility.Editor;
using Xunit;

namespace OpenDevelop.Base.Tests;

// ClassificationStyle.IsUserVisible (VS's): such classifications are listed on Text Editor > Fonts and Colors, whose colors win.
[Collection(ProcessWideStateCollection.Name)]
public class ExtensionClassificationColorsTests
{
	static TextMarkerTag Tag(string name, bool visible) => new ClassificationTag(new TextRange(0, 1), ClassificationType.FromConfiguration(new ClassificationTypeConfiguration(name) {
		Style = new ClassificationStyle("Display " + name) {
			ThemedColors = { [Theme.KnownValues.Light] = new(UIColor.Rgb(1, 2, 3), UIColor.Rgb(4, 5, 6)) },
			IsUserVisible = visible,
		},
	}));

	[Xunit.UIFactAttribute]
	public void VisibleStyles_AreListed_AndTheUsersColorsReplaceTheExtensions()
	{
		var store = new Dictionary<string, string>();
		var (read, write) = (ExtensionClassificationColors.Read, ExtensionClassificationColors.Write);
		ExtensionClassificationColors.Read = key => store.TryGetValue(key, out var v) ? v : null;
		ExtensionClassificationColors.Write = (key, value) => { if (value == null) store.Remove(key); else store[key] = value; };
		try {
			string name = "colorsTests" + Guid.NewGuid().ToString("N");
			var look = ExtensionTextViewTagger.ClassificationLook(Tag(name, true), dark: false);
			Assert.Equal(Color.FromRgb(1, 2, 3), look.Foreground);
			Assert.Contains((name, "Display " + name), ExtensionClassificationColors.Known);
			ExtensionTextViewTagger.ClassificationLook(Tag(name + "hidden", false), dark: false);
			Assert.DoesNotContain(ExtensionClassificationColors.Known, k => k.Name == name + "hidden");

			int changed = 0;
			EventHandler onChanged = (_, _) => changed++;
			ExtensionClassificationColors.Changed += onChanged;
			var warnings = new List<string>();
			var panel = new ExtensionClassificationColorsPanel(warnings.Add);
			panel.LoadOptions();
			Assert.Same(panel.Control, panel.Control);
			var (foreground, background) = panel.Editors(name);
			Assert.Equal(("", ""), (foreground.Text, background.Text));
			foreground.Text = "nonsense";
			Assert.False(panel.SaveOptions());
			Assert.Single(warnings);
			foreground.Text = "#102030";
			Assert.True(panel.SaveOptions());
			ExtensionClassificationColors.Changed -= onChanged;
			Assert.Equal(1, changed);

			look = ExtensionTextViewTagger.ClassificationLook(Tag(name, true), dark: false);
			Assert.Equal((Color.FromRgb(0x10, 0x20, 0x30), (Color?)Color.FromRgb(4, 5, 6)), (look.Foreground!.Value, look.Background));
			panel.LoadOptions();
			Assert.Equal("#102030", panel.Editors(name).Foreground.Text);
			panel.Editors(name).Foreground.Text = "";
			Assert.True(panel.SaveOptions());
			Assert.Equal(Color.FromRgb(1, 2, 3), ExtensionTextViewTagger.ClassificationLook(Tag(name, true), dark: false).Foreground);
		} finally {
			(ExtensionClassificationColors.Read, ExtensionClassificationColors.Write) = (read, write);
		}
	}
}
