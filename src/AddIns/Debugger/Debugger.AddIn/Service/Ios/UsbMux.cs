using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace Debugger.AddIn.Ios
{
	/// <summary>
	/// Connects to a port of an iOS device through its USB cable: macOS's usbmuxd takes property lists, each behind a 16-byte header, on a
	/// Unix socket, and after a successful Connect that socket is the connection to the port.
	/// </summary>
	public static class UsbMux
	{
		const string SocketPath = "/var/run/usbmuxd";
		const int HeaderLength = 16, PropertyListMessage = 8, MaximumLength = 1 << 24;
		const int ConnectionRefused = 3;

		/// <returns>The connection, or null when nothing on the device listens on the port.</returns>
		public static async Task<Stream> ConnectAsync(string udid, int port, CancellationToken cancellationToken)
		{
			int device = await FindUsbDeviceAsync(udid, cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException("The iOS device is not connected with a USB cable.");
			var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
			try {
				// The port number is in network byte order
				var answer = await AskAsync(connection, new Dictionary<string, object> {
					["MessageType"] = "Connect", ["DeviceID"] = device, ["PortNumber"] = (int)BinaryPrimitives.ReverseEndianness((ushort)port)
				}, cancellationToken).ConfigureAwait(false);
				int result = (int?)Value(answer.Root?.Element("dict"), "Number") ?? -1;
				if (result == 0)
					return connection;
				await connection.DisposeAsync().ConfigureAwait(false);
				return result == ConnectionRefused ? null : throw new IOException("The connection to the iOS device failed (usbmuxd " + result + ").");
			} catch {
				await connection.DisposeAsync().ConfigureAwait(false);
				throw;
			}
		}

		/// <summary>usbmuxd's number for a device, or null when it is not connected by USB.</summary>
		public static async Task<int?> FindUsbDeviceAsync(string udid, CancellationToken cancellationToken)
		{
			await using var stream = await OpenAsync(cancellationToken).ConfigureAwait(false);
			return FindUsbDevice(await AskAsync(stream, new Dictionary<string, object> { ["MessageType"] = "ListDevices" }, cancellationToken).ConfigureAwait(false), udid);
		}

		/// <summary>usbmuxd's number for a device that is connected by USB, in its answer to ListDevices.</summary>
		public static int? FindUsbDevice(XDocument answer, string udid)
		{
			foreach (var item in Value(answer.Root?.Element("dict"), "DeviceList")?.Elements("dict") ?? Enumerable.Empty<XElement>()) {
				var properties = Value(item, "Properties");
				if ((string)Value(properties, "ConnectionType") == "USB" && SameUdid((string)Value(properties, "SerialNumber"), udid))
					return (int?)Value(item, "DeviceID");
			}
			return null;
		}

		static bool SameUdid(string one, string other) =>
			string.Equals(one?.Replace("-", ""), other?.Replace("-", ""), StringComparison.OrdinalIgnoreCase);

		static XElement Value(XElement dictionary, string key) =>
			dictionary?.Elements("key").FirstOrDefault(k => k.Value == key)?.ElementsAfterSelf().FirstOrDefault();

		static async Task<NetworkStream> OpenAsync(CancellationToken cancellationToken)
		{
			var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
			try {
				await socket.ConnectAsync(new UnixDomainSocketEndPoint(SocketPath), cancellationToken).ConfigureAwait(false);
				return new NetworkStream(socket, ownsSocket: true);
			} catch {
				socket.Dispose();
				throw;
			}
		}

		static async Task<XDocument> AskAsync(Stream stream, Dictionary<string, object> message, CancellationToken cancellationToken)
		{
			await stream.WriteAsync(Encode(message), cancellationToken).ConfigureAwait(false);
			var header = new byte[HeaderLength];
			await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
			long length = BinaryPrimitives.ReadUInt32LittleEndian(header) - (long)HeaderLength;
			if (length is <= 0 or > MaximumLength)
				throw new InvalidDataException("usbmuxd sent an invalid answer.");
			var body = new byte[length];
			await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
			// A property list names a DTD, which is not needed to read it
			using var reader = XmlReader.Create(new MemoryStream(body), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
			return XDocument.Load(reader);
		}

		/// <summary>A message with its header: length, protocol version 1, message type 8 (property list), tag; all little-endian.</summary>
		public static byte[] Encode(IReadOnlyDictionary<string, object> message)
		{
			var dictionary = new XElement("dict", message.Concat(new Dictionary<string, object> {
				["ClientVersionString"] = "OpenDevelop", ["ProgName"] = "OpenDevelop", ["kLibUSBMuxVersion"] = 3
			}).SelectMany(entry => new[] { new XElement("key", entry.Key), new XElement(entry.Value is int ? "integer" : "string", entry.Value) }));
			var body = Encoding.UTF8.GetBytes(new XElement("plist", new XAttribute("version", "1.0"), dictionary).ToString(SaveOptions.DisableFormatting));
			var result = new byte[HeaderLength + body.Length];
			BinaryPrimitives.WriteInt32LittleEndian(result, result.Length);
			BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), 1);
			BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(8), PropertyListMessage);
			BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(12), 1);
			body.CopyTo(result, HeaderLength);
			return result;
		}
	}
}
