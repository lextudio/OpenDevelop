using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

namespace OpenDevelop.Terminal
{
	/// <summary>
	/// The keys that the on-screen keyboard of a phone or tablet lacks and a shell needs, in a row below the terminal. Ctrl and Alt stay down
	/// until the next key, which may come from this row or from the keyboard.
	/// </summary>
	sealed class TerminalKeyBar : Border
	{
		static readonly (string label, Key key)[] Keys = {
			("Esc", Key.Escape), ("Tab", Key.Tab), ("Ctrl", Key.LeftCtrl), ("Alt", Key.LeftAlt), ("←", Key.Left), ("↓", Key.Down), ("↑", Key.Up),
			("→", Key.Right), ("Home", Key.Home), ("End", Key.End), ("PgUp", Key.PageUp), ("PgDn", Key.PageDown),
		};

		readonly Func<TerminalView> activeView;
		readonly Dictionary<ModifierKeys, Border> modifierFaces = new Dictionary<ModifierKeys, Border>();

		public TerminalKeyBar(Func<TerminalView> activeView)
		{
			this.activeView = activeView;
			Visibility = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() ? Visibility.Visible : Visibility.Collapsed;
			var row = new UniformGrid { Rows = 1 };
			foreach (var (label, key) in Keys) {
				// Plain buttons only: the IDE's theme styles them, a toggle or repeat button would look pressed beside them.
				var button = new Button();
				var face = new Border { Child = new TextBlock { Text = label, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
				button.Content = face;
				button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
				button.VerticalContentAlignment = VerticalAlignment.Stretch;
				System.Windows.Automation.AutomationProperties.SetName(button, label);
				button.MinHeight = 36; // a finger's size
				button.Padding = new Thickness(0);
				button.Margin = new Thickness(1);
				button.Focusable = false; // the terminal keeps the focus, and with it the on-screen keyboard
				if (ModifierOf(key) != ModifierKeys.None)
					modifierFaces[ModifierOf(key)] = face;
				if (key is Key.Left or Key.Right or Key.Up or Key.Down)
					RepeatWhilePressed(button, () => Press(key));
				else
					button.Click += (_, _) => Press(key);
				row.Children.Add(button);
			}
			Child = row;
		}

		static void RepeatWhilePressed(Button button, Action press)
		{
			var repeat = new DispatcherTimer(DispatcherPriority.Input);
			repeat.Tick += (_, _) => {
				repeat.Interval = TimeSpan.FromMilliseconds(60);
				if (button.IsPressed)
					press();
				else
					repeat.Stop();
			};
			button.ClickMode = ClickMode.Press;
			button.Click += (_, _) => {
				press();
				repeat.Interval = TimeSpan.FromMilliseconds(400);
				repeat.Start();
			};
		}

		static ModifierKeys ModifierOf(Key key) => key == Key.LeftCtrl ? ModifierKeys.Control : key == Key.LeftAlt ? ModifierKeys.Alt : ModifierKeys.None;

		/// <summary>Ctrl and Alt that wait for the next key.</summary>
		public ModifierKeys Latched { get; private set; }

		/// <summary>The waiting modifiers, for a key that is pressed now: they are up afterwards.</summary>
		public ModifierKeys TakeLatched()
		{
			var taken = Latched;
			SetLatched(ModifierKeys.None);
			return taken;
		}

		void SetLatched(ModifierKeys value)
		{
			Latched = value;
			// On the face, not on the button: the theme's colors for a button under the pointer would hide it.
			foreach (var (modifier, face) in modifierFaces) {
				if ((value & modifier) != 0) {
					face.SetResourceReference(BackgroundProperty, SystemColors.HighlightBrushKey);
					face.SetResourceReference(TextElement.ForegroundProperty, SystemColors.HighlightTextBrushKey);
				} else {
					face.ClearValue(BackgroundProperty);
					face.ClearValue(TextElement.ForegroundProperty);
				}
			}
		}

		/// <summary>What a tap on the key does; false for a key that is not in the row.</summary>
		public bool Press(Key key)
		{
			if (!Keys.Any(k => k.key == key))
				return false;
			if (ModifierOf(key) is var modifier && modifier != ModifierKeys.None)
				SetLatched(Latched ^ modifier);
			else
				activeView()?.HandleKey(key, TakeLatched());
			return true;
		}

		/// <summary>What a shell gets for a typed text whose first character is pressed together with <paramref name="modifiers"/>.</summary>
		public static string Apply(ModifierKeys modifiers, string text)
		{
			if (string.IsNullOrEmpty(text) || modifiers == ModifierKeys.None)
				return text;
			var result = new StringBuilder();
			if ((modifiers & ModifierKeys.Alt) != 0)
				result.Append('\u001b');
			char c = text[0];
			if ((modifiers & ModifierKeys.Control) != 0) {
				char upper = char.ToUpperInvariant(c);
				if (upper is >= '@' and <= '_')
					c = (char)(upper & 0x1f);
				else if (c == ' ')
					c = '\0';
				else if (c == '?')
					c = '\u007f';
			}
			return result.Append(c).Append(text, 1, text.Length - 1).ToString();
		}
	}
}
