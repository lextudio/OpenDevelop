using System;
using System.Collections.Generic;
using ICSharpCode.Core;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ICSharpCode.SharpDevelop.Gui
{
	public partial class AboutDialog : Window
	{
		readonly string[] quotes =
		{
			"\"The most successful method of programming is to begin a program as simply as possible, test it, and then add to the program until it performs the required job.\"\n    -- PDP8 handbook, Pg 9-64",
			"\"The primary purpose of the DATA statement is to give names to constants; instead of referring to pi as 3.141592653589793 at every appearance, the variable PI can be given that value with a DATA statement and used instead of the longer form of the constant. This also simplifies modifying the program, should the value of pi change.\"\n    -- FORTRAN manual for Xerox computers",
			"\"No proper program contains an indication which as an operator-applied occurrence identifies an operator-defining occurrence which as an indication-applied occurrence identifies an indication-defining occurrence different from the one identified by the given indication as an indication-applied occurrence.\"\n   -- ALGOL 68 Report",
			"\"The '#pragma' command is specified in the ANSI standard to have an arbitrary implementation-defined effect. In the GNU C preprocessor, `#pragma' first attempts to run the game rogue; if that fails, it tries to run the game hack; if that fails, it tries to run GNU Emacs displaying the Tower of Hanoi; if that fails, it reports a fatal error. In any case, preprocessing does not continue.\"\n   --From an old GNU C Preprocessor document",
			"\"There are two ways of constructing a software design: one way is to make it so simple that there are obviously no deficiencies; the other is to make it so complicated that there are no obvious deficiencies.\"\n    -- C.A.R. Hoare",
			"\"On two occasions, I have been asked [by members of Parliament], 'Pray, Mr. Babbage, if you put into the machine wrong figures, will the right answers come out?' I am not able to rightly apprehend the kind of confusion of ideas that could provoke such a question.\"\n   -- Charles Babbage (1791-1871)"
		};

		readonly Random rng = new Random();
		int quoteIndex;
		double scrollY;
		DispatcherTimer timer;

		public AboutDialog()
		{
			InitializeComponent();

			var assembly = typeof(AboutDialog).Assembly;
			var fileVersion = FileVersionInfo.GetVersionInfo(assembly.Location);

			// The full Semantic Version (6.0.0-rc2), so a pre-release is named as such; the numeric
			// AssemblyVersion has no room for the label.
			VersionText.Text = string.Format(CultureInfo.CurrentCulture, ResourceService.GetString("AboutDialog.VersionLine"), RevisionClass.FullVersion);

			// One notice for the whole product (ProductCopyright): this is the same string the Start
			// Page footer prints, so the two surfaces cannot disagree, and the year ranges are not
			// restated here. The English clauses also sit in the assembly attribute, which is what
			// ProductCopyrightTests hold against ProductCopyright.AssemblyNotice.
			CopyrightText.Text = ProductCopyright.Notice;
			if (ShellProduct.Current is ShellProduct product) {
				// The product first, then the host it is built on with the host's own notice.
				Title = product.Name;
				aboutImage.Text = product.Name;
				DescriptionText.Text = product.Name + " " + product.Version + "\n" + product.Publisher;
				VersionText.Text = "Built on OpenDevelop " + RevisionClass.FullVersion;
			}

			VersionInfoBox.Text = BuildVersionInformation(assembly, fileVersion);
			AssemblyList.ItemsSource = LoadAssemblyList();

			// Shuffle quotes
			for (int i = 0; i < quotes.Length; i++)
			{
				int j = rng.Next(i, quotes.Length);
				var tmp = quotes[i];
				quotes[i] = quotes[j];
				quotes[j] = tmp;
			}

			Loaded += OnLoaded;
			Unloaded += OnUnloaded;
		}

		void OnLoaded(object sender, RoutedEventArgs e)
		{
			scrollY = -quoteCanvas.ActualHeight;
			StartScrolling();
		}

		void OnUnloaded(object sender, RoutedEventArgs e)
		{
			timer?.Stop();
		}

		void StartScrolling()
		{
			timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
			timer.Tick += OnTimerTick;
			timer.Start();
		}

		void OnTimerTick(object sender, EventArgs e)
		{
			if (quoteCanvas.ActualWidth < 10 || quoteCanvas.ActualHeight < 10)
				return;

			scrollY += 1.0;
			double canvasH = quoteCanvas.ActualHeight;

			if (scrollY > canvasH)
			{
				scrollY = -canvasH;
				quoteIndex = (quoteIndex + 1) % quotes.Length;
			}

			quoteCanvas.Children.Clear();

			var tb = new TextBlock
			{
				Text = quotes[quoteIndex],
				TextWrapping = TextWrapping.Wrap,
				FontSize = 11,
				FontFamily = new FontFamily("Segoe UI"),
				Width = quoteCanvas.ActualWidth - 10
			};
			// This canvas has ToolWindowBackground, which is near-black in the dark theme.
			// A dynamic resource keeps newly created quote text readable and updates it if the
			// user changes the IDE theme while this dialog is open.
			tb.SetResourceReference(TextBlock.ForegroundProperty, "Foreground");

			Canvas.SetLeft(tb, 5);
			Canvas.SetTop(tb, scrollY);
			quoteCanvas.Children.Add(tb);
		}

		static string BuildVersionInformation(Assembly assembly, FileVersionInfo fileVersion)
		{
			var rows = new List<KeyValuePair<string, string>>();

			var infoVersion = assembly
				.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false)
				.OfType<AssemblyInformationalVersionAttribute>()
				.FirstOrDefault();
			if (infoVersion is not null)
				rows.Add(Row("AboutDialog.OpenDevelopVersion", infoVersion.InformationalVersion));

			rows.Add(Row("AboutDialog.DotNetVersion", RuntimeInformation.FrameworkDescription));
			rows.Add(Row("AboutDialog.OsVersion", Environment.OSVersion.ToString()));
			rows.Add(Row("AboutDialog.CurrentCulture", $"{CultureInfo.CurrentCulture.EnglishName} ({CultureInfo.CurrentCulture.Name})"));
			rows.Add(Row("AboutDialog.RunningAs", Format("AboutDialog.BitProcess", IntPtr.Size * 8)));
			rows.Add(Row("AboutDialog.WorkingSetMemory", Format("AboutDialog.KiloBytes", Environment.WorkingSet / 1024)));
			rows.Add(Row("AboutDialog.GcHeapMemory", Format("AboutDialog.KiloBytes", GC.GetTotalMemory(false) / 1024)));

			// The values line up in a monospaced box, so pad by display width: CJK labels are two cells per character.
			int labelWidth = rows.Max(r => DisplayWidth(r.Key));
			var sb = new StringBuilder();
			foreach (var row in rows)
				sb.Append(row.Key).Append(' ', labelWidth - DisplayWidth(row.Key)).Append(" : ").AppendLine(row.Value);
			return sb.ToString();
		}

		static KeyValuePair<string, string> Row(string labelKey, string value)
		{
			return new KeyValuePair<string, string>(ResourceService.GetString(labelKey), value);
		}

		static string Format(string templateKey, object value)
		{
			return string.Format(CultureInfo.CurrentCulture, ResourceService.GetString(templateKey), value);
		}

		static int DisplayWidth(string text)
		{
			int width = 0;
			foreach (char c in text) {
				bool wide = (c >= 0x1100 && c <= 0x115F) || (c >= 0x2E80 && c <= 0xA4CF) || (c >= 0xAC00 && c <= 0xD7A3)
					|| (c >= 0xF900 && c <= 0xFAFF) || (c >= 0xFE30 && c <= 0xFE6F) || (c >= 0xFF00 && c <= 0xFF60)
					|| (c >= 0xFFE0 && c <= 0xFFE6);
				width += wide ? 2 : 1;
			}
			return width;
		}

		static List<AssemblyInfo> LoadAssemblyList()
		{
			return AppDomain.CurrentDomain.GetAssemblies()
				.Select(asm =>
				{
					var name = asm.GetName();
					string location;
					try { location = asm.Location; }
					catch (NotSupportedException) { location = "dynamic"; }
					return new AssemblyInfo
					{
						Name = name.Name,
						Version = name.Version?.ToString() ?? "",
						Location = location
					};
				})
				.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}

		void OnOkClick(object sender, RoutedEventArgs e)
		{
			DialogResult = true;
		}

		void OnCopyClick(object sender, RoutedEventArgs e)
		{
			var sb = new StringBuilder();
			foreach (var asm in (System.Collections.IEnumerable)AssemblyList.ItemsSource)
			{
				if (asm is AssemblyInfo ai)
					sb.AppendLine($"{ai.Name},{ai.Version},{ai.Location}");
			}
			Clipboard.SetText(sb.ToString());
		}

		class AssemblyInfo
		{
			public string Name { get; set; }
			public string Version { get; set; }
			public string Location { get; set; }
		}
	}
}
