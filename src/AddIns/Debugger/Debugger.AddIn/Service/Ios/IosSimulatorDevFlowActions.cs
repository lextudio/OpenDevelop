using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Devices;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace Debugger.AddIn.Ios
{
	/// <summary>The Debug &gt; iOS Device menu for tests: the same choices and the same selection it makes.</summary>
	[DevFlowUIThread]
	public static class IosSimulatorDevFlowActions
	{
		[DevFlowAction("od.ios-simulator.choices", Description = "List the Debug > iOS Device choices for the startup project (refreshes the device list first)")]
		public static async Task<string> GetChoicesAsync()
		{
			var project = SD.ProjectService.CurrentSolution?.StartupProject;
			if (project == null)
				return JsonSerializer.Serialize(new { success = false, error = "No startup project." });
			var devices = await DeviceService.Default.RefreshAsync();
			var preferred = project.Preferences.Get(IosSimulatorProjectBehavior.SimulatorPreferenceKey, string.Empty);
			var choices = IosSimulatorAnchor.BuildChoices(devices, preferred, "Automatic", await IosDevices.RefreshAsync());
			return JsonSerializer.Serialize(new {
				success = true,
				project = project.Name,
				menuVisible = IosSimulatorStartupProjectCondition.IsValid(),
				choices = choices.Select(c => new { label = c.Label, udid = c.Udid, isChecked = c.IsChecked })
			});
		}

		[DevFlowAction("od.ios-simulator.select", Description = "Choose the simulator or physical device F5 uses for the startup project, as Debug > iOS Device does (empty = Automatic)")]
		public static string Select(string udid)
		{
			var project = SD.ProjectService.CurrentSolution?.StartupProject;
			if (project == null)
				return JsonSerializer.Serialize(new { success = false, error = "No startup project." });
			IosSimulatorAnchor.Select(project, udid);
			return JsonSerializer.Serialize(new { success = true, project = project.Name, udid = udid ?? string.Empty });
		}
	}
}
