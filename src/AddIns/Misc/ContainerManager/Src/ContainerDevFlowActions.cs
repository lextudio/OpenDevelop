using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.ContainerManager
{
	[DevFlowUIThread]
	public static class ContainerDevFlowActions
	{
		static ContainerService Service => ContainerService.Default;

		static string Result(bool success) => JsonSerializer.Serialize(new { success, error = Service.LastError });

		[DevFlowAction("od.containers.system-status", Description = "Report whether the container tool is installed and its service is running")]
		public static async Task<string> SystemStatus()
		{
			await Service.RefreshAsync();
			var s = Service.Status;
			return JsonSerializer.Serialize(new { available = s.Available, serviceRunning = s.ServiceRunning, version = s.Version, detail = s.Detail });
		}

		[DevFlowAction("od.containers.list", Description = "List containers (id, image, state, address, ports) and image references from the shared snapshot")]
		public static string List() => JsonSerializer.Serialize(new {
			containers = Service.Containers.Select(c => new {
				id = c.Id, image = c.Image, state = c.State.ToString(), address = c.Address,
				ports = c.Ports.Select(p => p.ToString()).ToArray(),
			}).ToArray(),
			images = Service.Images.Select(i => i.Reference).ToArray(),
		});

		[DevFlowAction("od.containers.refresh", Description = "Re-read the container tool and publish the new snapshot")]
		public static async Task<string> Refresh()
		{
			await Service.RefreshAsync();
			return JsonSerializer.Serialize(new { success = true, containers = Service.Containers.Count, images = Service.Images.Count });
		}

		[DevFlowAction("od.containers.run", Description = "Run a detached container from an image, with an optional name and one host:container port")]
		public static async Task<string> Run(string image, string name = "", string port = "")
		{
			var options = new RunOptions {
				Image = image,
				Name = name.Length > 0 ? name : null,
				Ports = port.Length > 0 ? new[] { port } : System.Array.Empty<string>(),
			};
			return Result(await Service.ExecuteAsync(r => r.RunAsync(options)));
		}

		[DevFlowAction("od.containers.select", Description = "Select a container row in the Containers pad by id, so the pad's Stop/Shell/Logs/Inspect buttons act on it")]
		public static string Select(string id) =>
			JsonSerializer.Serialize(new { success = ContainerPad.Current?.SelectContainer(id) ?? false });

		[DevFlowAction("od.containers.toggle-details", Description = "Show or hide the pad's details panel and report whether it is now visible")]
		public static string ToggleDetails()
		{
			ContainerPad.Current?.Execute(PadAction.ToggleDetails);
			return JsonSerializer.Serialize(new { visible = ContainerPad.Current?.DetailsVisible });
		}

		[DevFlowAction("od.containers.stop", Description = "Stop a container by id")]
		public static async Task<string> Stop(string id) => Result(await Service.ExecuteAsync(r => r.StopAsync(id)));

		[DevFlowAction("od.containers.delete", Description = "Delete a container by id")]
		public static async Task<string> Delete(string id) => Result(await Service.ExecuteAsync(r => r.DeleteAsync(id)));
	}
}
