using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace ICSharpCode.AspNetCore;

/// <summary>The addresses an ASP.NET Core program says it listens at, read from what it prints: "Now listening on: http://localhost:5000".</summary>
public sealed partial class ListeningAddresses
{
	// Longer than any line with an address; the rest of the output is not kept.
	const int KeptLength = 1000;
	// The program tells its addresses one after the other.
	static readonly TimeSpan OthersFollow = TimeSpan.FromMilliseconds(500);

	readonly List<Uri> addresses = new();
	string text = "";
	long lastAddress;

	// Colors or quotes may stand around the address (other loggers, the JSON console), and it must have ended: output comes in pieces.
	[GeneratedRegex("""Now listening on: (?:\e\[[0-9;]*m|")*(?<address>https?://[^\s\e",;]+)(?=[\s\e",;])""")]
	private static partial Regex Line();

	/// <summary>Takes a piece of the output, on any thread.</summary>
	public void Read(string output)
	{
		lock (addresses) {
			text += output;
			int read = 0;
			foreach (Match match in Line().Matches(text)) {
				read = match.Index + match.Length;
				// "*" and "+" stand for every address of the machine. A socket ("http://unix:/...") has no page to open.
				string address = Regex.Replace(match.Groups["address"].Value, @"(?<=//)[*+](?=[:/]|$)", "localhost");
				if (!address.Contains("//unix:", StringComparison.Ordinal) && Uri.TryCreate(address, UriKind.Absolute, out var uri)) {
					addresses.Add(uri);
					lastAddress = Environment.TickCount64;
				}
			}
			text = text[Math.Max(read, text.Length - KeptLength)..];
		}
	}

	/// <summary>
	/// The page <paramref name="url"/> of the launch profile, once the program listens; at another address if the program chose one itself. Null
	/// while it has not said so.
	/// </summary>
	public string Find(string url)
	{
		var wanted = new Uri(url);
		lock (addresses) {
			if (addresses.Exists(address => address.Port == wanted.Port && address.Scheme == wanted.Scheme))
				return url;
			if (addresses.Count == 0 || Environment.TickCount64 - lastAddress < OthersFollow.TotalMilliseconds)
				return null;
			var other = addresses.Find(address => address.Scheme == wanted.Scheme) ?? addresses[0];
			bool isEveryAddress = other.Host is "0.0.0.0" or "[::]";
			return new UriBuilder(wanted) { Scheme = other.Scheme, Host = isEveryAddress ? "localhost" : other.Host, Port = other.Port }.Uri.AbsoluteUri;
		}
	}
}
