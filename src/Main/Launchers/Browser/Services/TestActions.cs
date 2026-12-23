using System.Reflection;
using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using System.Windows;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Runs the IDE's named actions for Tests, see Page/wwwroot/test-actions.js.</summary>
static partial class TestActions
{
	const string Attribute = "DevFlowActionAttribute";

	sealed record Call(int Id, string Name, JsonElement[] Arguments);

	[JSImport("globalThis.shell.option")]
	private static partial string Option(string name);

	[JSImport("globalThis.shell.testActions.connect")]
	private static partial void Connect([JSMarshalAs<JSType.Function<JSType.String>>] Action<string> start);

	[JSImport("globalThis.shell.testActions.answer")]
	private static partial void Answer(int id, string? result, string? error);

	public static void ConnectIfWanted()
	{
		if (Option("test") != "")
			Connect(json => Application.Current.Dispatcher.BeginInvoke(async () => await Run(JsonSerializer.Deserialize<Call>(json, JsonSerializerOptions.Web)!)));
	}

	static async Task Run(Call call)
	{
		string? result;
		try {
			MethodInfo method = Find(call.Name) ?? throw new MissingMethodException($"No loaded assembly has the action {call.Name}.");
			object?[] arguments = [.. method.GetParameters().Select((parameter, index) => index < call.Arguments.Length
				? call.Arguments[index].Deserialize(parameter.ParameterType) : parameter.DefaultValue)];
			object? returned = method.Invoke(null, arguments);
			if (returned is Task task) {
				await task;
				returned = task.GetType().GetProperty("Result")?.GetValue(task);
			}
			result = returned?.ToString();
		} catch (Exception e) {
			Answer(call.Id, null, (e as TargetInvocationException)?.InnerException?.ToString() ?? e.ToString());
			return;
		}
		Answer(call.Id, result, null);
	}

	/// <summary>By name, so that this project does not need DevFlow.</summary>
	static MethodInfo? Find(string name) => AppDomain.CurrentDomain.GetAssemblies()
		.Where(assembly => assembly.GetReferencedAssemblies().Any(reference => reference.Name!.Contains("DevFlow")))
		.SelectMany(assembly => assembly.GetTypes())
		.Where(type => type.Name.EndsWith("DevFlowActions"))
		.SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.Public))
		.FirstOrDefault(method => method.CustomAttributes.Any(attribute => attribute.AttributeType.Name == Attribute && attribute.ConstructorArguments is [{ Value: string found }, ..] && found == name));
}
