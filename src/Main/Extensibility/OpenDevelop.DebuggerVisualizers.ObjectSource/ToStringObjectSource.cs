using System.IO;
using System.Text;

namespace OpenDevelop.DebuggerVisualizers
{
	/// <summary>
	/// An object source that sends the visualized object's <see cref="object.ToString"/> as UTF-8 text, for a visualizer
	/// that needs the whole text of a value rather than the debugger's shortened display. Name it with
	/// <c>new VisualizerObjectSourceType("OpenDevelop.DebuggerVisualizers.ToStringObjectSource, OpenDevelop.DebuggerVisualizers.ObjectSource")</c>.
	/// </summary>
	public sealed class ToStringObjectSource : VisualizerObjectSource
	{
		public override void GetData(object target, Stream outgoingData)
		{
			byte[] text = Encoding.UTF8.GetBytes(target?.ToString() ?? string.Empty);
			outgoingData.Write(text, 0, text.Length);
		}
	}
}
