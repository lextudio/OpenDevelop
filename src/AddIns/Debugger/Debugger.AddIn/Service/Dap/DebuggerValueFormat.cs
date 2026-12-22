using System;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Services;

namespace Debugger.AddIn.Service.Dap
{
	/// <summary>
	/// "Hexadecimal Display", as in Visual Studio: the Locals, Autos and Watch windows and the data tips show integers in
	/// hexadecimal. The debug adapter formats them (the DAP format option of the variables and evaluate requests); a value
	/// written with the ",d" format specifier stays decimal. Kept between sessions.
	/// </summary>
	public static class DebuggerValueFormat
	{
		const string Property = "Debugger.ShowInHexadecimal";

		public static bool Hex => SD.PropertyService.Get(Property, false);

		public static event EventHandler HexChanged;

		/// <summary>Shows integers in hexadecimal or decimal, and reads the values of the windows again.</summary>
		public static void SetHex(bool hex)
		{
			if (Hex == hex)
				return;
			SD.PropertyService.Set(Property, hex);
			HexChanged?.Invoke(null, EventArgs.Empty);
			WindowsDebugger.RefreshPads();
		}
	}
}
