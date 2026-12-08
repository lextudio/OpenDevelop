using System;
using System.IO;

namespace OpenDevelop.DebuggerVisualizers
{
	/// <summary>
	/// The part of a debugger visualizer that runs in the program being debugged (VS's
	/// Microsoft.VisualStudio.DebuggerVisualizers.VisualizerObjectSource): it turns the visualized object into data for the
	/// visualizer and answers its requests. Name a subclass with the visualizer's VisualizerObjectSourceType; it needs a
	/// public parameterless constructor.
	/// </summary>
	public abstract class VisualizerObjectSource
	{
		/// <summary>Writes the data the visualizer asks for first, without a message (VS's GetData).</summary>
		public virtual void GetData(object target, Stream outgoingData)
			=> throw new NotSupportedException(GetType().FullName + " does not override GetData.");

		/// <summary>Answers a message from the visualizer (VS's TransferData).</summary>
		public virtual void TransferData(object target, Stream incomingData, Stream outgoingData)
			=> throw new NotSupportedException(GetType().FullName + " does not override TransferData.");

		/// <summary>Creates the object that replaces the visualized one, from the visualizer's data (VS's CreateReplacementObject).</summary>
		public virtual object CreateReplacementObject(object target, Stream incomingData)
			=> throw new NotSupportedException(GetType().FullName + " does not override CreateReplacementObject.");
	}
}
