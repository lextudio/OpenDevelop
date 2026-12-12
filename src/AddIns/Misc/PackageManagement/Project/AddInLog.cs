using System.Diagnostics;
using OpenDevelop.Extensibility;

namespace ICSharpCode.PackageManagement
{
	/// <summary>This add-in's log: an <see cref="ExtensionLog"/> trace source, which the IDE writes to its own log.</summary>
	static class AddInLog
	{
		public static readonly TraceSource Log = ExtensionLog.For(typeof(AddInLog).Assembly);
	}
}
