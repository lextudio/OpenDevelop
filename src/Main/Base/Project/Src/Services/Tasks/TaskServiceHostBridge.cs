using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.Gui
{
	public enum HostTaskType
	{
		Error,
		Warning,
		Message
	}

	public class HostTask
	{
		public HostTask(FileName fileName, string message, int column, int line, HostTaskType taskType)
		{
			FileName = fileName;
			Message = message;
			Column = column;
			Line = line;
			TaskType = taskType;
		}

		public FileName FileName { get; }
		public string Message { get; }
		public int Column { get; }
		public int Line { get; }
		public HostTaskType TaskType { get; }
	}

	public interface ITaskListService
	{
		void Add(HostTask task);
		void ClearExceptCommentTasks();
		bool SomethingWentWrong { get; }
		bool HasCriticalErrors(bool treatWarningsAsErrors);
	}

}
