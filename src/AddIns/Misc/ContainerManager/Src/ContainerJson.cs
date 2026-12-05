using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// Tolerant parsing of <c>container list|image list --format json</c>. The CLI's JSON is not a documented
	/// contract, so keys are matched case-insensitively against several candidates and missing fields become null.
	/// </summary>
	public static class ContainerJson
	{
		public static IReadOnlyList<ContainerInfo> ParseContainers(string json)
		{
			var result = new List<ContainerInfo>();
			foreach (var item in Items(json)) {
				var cfg = Find(item, "configuration") ?? item;
				var id = Str(cfg, "id") ?? Str(item, "id") ?? Str(item, "name");
				if (string.IsNullOrEmpty(id))
					continue;
				var imageNode = Find(cfg, "image");
				var image = imageNode is { ValueKind: JsonValueKind.String }
					? imageNode.Value.GetString()
					: imageNode is { } n ? Str(n, "reference") ?? Str(n, "name") : null;
				var resources = Find(cfg, "resources");
				result.Add(new ContainerInfo(
					id!,
					image ?? "",
					ParseState(StateText(item)),
					Address(item),
					Ports(Find(cfg, "publishedPorts") ?? Find(cfg, "ports")),
					resources is { } r ? Int(r, "cpus") : null,
					resources is { } m ? Long(m, "memoryInBytes") ?? Long(m, "memory") : null));
			}
			return result;
		}

		public static IReadOnlyList<ImageInfo> ParseImages(string json)
		{
			var result = new List<ImageInfo>();
			foreach (var item in Items(json)) {
				var cfg = Find(item, "configuration") ?? item;
				var reference = Str(cfg, "name") ?? Str(cfg, "reference") ?? Str(item, "reference") ?? Str(item, "name");
				if (string.IsNullOrEmpty(reference))
					continue;
				var descriptor = Find(cfg, "descriptor") ?? Find(item, "descriptor");
				var variants = Find(item, "variants");
				long? variantSize = variants is { ValueKind: JsonValueKind.Array } va && va.GetArrayLength() > 0 ? Long(va[0], "size") : null;
				result.Add(new ImageInfo(
					reference!,
					(descriptor is { } d ? Str(d, "digest") : null) ?? Str(item, "digest"),
					variantSize ?? (descriptor is { } d2 ? Long(d2, "size") : null) ?? Long(item, "size")));
			}
			return result;
		}

		public static ContainerState ParseState(string? value) => value?.Trim().ToLowerInvariant() switch {
			"running" => ContainerState.Running,
			"stopped" or "exited" => ContainerState.Stopped,
			"stopping" => ContainerState.Stopping,
			"created" => ContainerState.Created,
			_ => ContainerState.Unknown,
		};

		internal static IEnumerable<JsonElement> Items(string json)
		{
			if (string.IsNullOrWhiteSpace(json))
				return Array.Empty<JsonElement>();
			JsonDocument doc;
			try {
				doc = JsonDocument.Parse(json);
			} catch (JsonException ex) {
				// Some CLIs print one JSON object per line instead of one array.
				var lines = json.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
				var items = new List<JsonElement>();
				try {
					foreach (var line in lines) {
						using var d = JsonDocument.Parse(line);
						if (d.RootElement.ValueKind == JsonValueKind.Object)
							items.Add(d.RootElement.Clone());
					}
				} catch (JsonException) {
					throw new ContainerOperationException("The container tool returned output that is not JSON: " + ex.Message);
				}
				return items;
			}
			var root = doc.RootElement.Clone();
			doc.Dispose();
			return root.ValueKind switch {
				JsonValueKind.Array => root.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).ToList(),
				JsonValueKind.Object => new[] { root },
				_ => Array.Empty<JsonElement>(),
			};
		}

		/// <summary>Real CLI output nests the state as <c>status.state</c>; a plain string status is also accepted.</summary>
		static string? StateText(JsonElement item)
		{
			var status = Find(item, "status");
			if (status is { ValueKind: JsonValueKind.String } s)
				return s.GetString();
			return (status is { } o ? Str(o, "state") : null) ?? Str(item, "state");
		}

		static string? Address(JsonElement item)
		{
			var status = Find(item, "status");
			var networks = (status is { } st ? Find(st, "networks") : null) ?? Find(item, "networks");
			if (networks is { ValueKind: JsonValueKind.Array } arr) {
				foreach (var n in arr.EnumerateArray()) {
					var a = n.ValueKind == JsonValueKind.String ? n.GetString() : Str(n, "ipv4Address") ?? Str(n, "address");
					if (!string.IsNullOrEmpty(a))
						return a;
				}
			}
			return null;
		}

		static IReadOnlyList<PublishedPort> Ports(JsonElement? node)
		{
			var list = new List<PublishedPort>();
			if (node is { ValueKind: JsonValueKind.Array } arr) {
				foreach (var p in arr.EnumerateArray()) {
					var host = Int(p, "hostPort");
					var container = Int(p, "containerPort");
					if (host is null || container is null)
						continue;
					list.Add(new PublishedPort(Str(p, "hostAddress") ?? "0.0.0.0", host.Value, container.Value, Str(p, "proto") ?? Str(p, "protocol") ?? "tcp"));
				}
			}
			return list;
		}

		internal static JsonElement? Find(JsonElement element, string name)
		{
			if (element.ValueKind != JsonValueKind.Object)
				return null;
			foreach (var p in element.EnumerateObject())
				if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
					return p.Value;
			return null;
		}

		internal static string? Str(JsonElement element, string name) =>
			Find(element, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

		internal static long? Long(JsonElement element, string name) => Find(element, name) switch {
			{ ValueKind: JsonValueKind.Number } v when v.TryGetInt64(out var l) => l,
			_ => null,
		};

		static int? Int(JsonElement element, string name) => Long(element, name) is { } l && l <= int.MaxValue ? (int)l : null;
	}
}
