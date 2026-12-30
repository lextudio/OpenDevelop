using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Debugger.AddIn.Breakpoints;
using Debugger.AddIn.Service.Dap;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class ColumnBreakpointTests
{
	const string ThreeStatements = "\t\tvar first = 1; var second = first + 1; var third = second + 1; // note; here";

	[Theory]
	[InlineData(1, 3, true)]    // in the indentation: the line's first statement
	[InlineData(10, 3, true)]
	[InlineData(18, 18, false)] // on the 'v' of the second statement
	[InlineData(30, 18, false)]
	[InlineData(60, 42, false)]
	[InlineData(75, 42, false)] // in the comment: the last statement, the ';' of a comment separates nothing
	public void LineText_PicksTheStatementTheCaretIsIn(int caretColumn, int expectedColumn, bool expectedFirst)
	{
		var statement = BreakpointStatementLocator.FromLineText(ThreeStatements, caretColumn);

		Assert.Equal(expectedColumn, statement.Column);
		Assert.Equal(expectedFirst, statement.IsFirst);
	}

	[Theory]
	[InlineData("Program.cs", "", false)]
	[InlineData("Program.cs", " \t ", false)]
	[InlineData("Program.cs", "\t// a comment; only", false)]
	[InlineData("Program.cs", "\tNext(); // a comment", true)]
	[InlineData("Program.cs", "\t}", true)]
	[InlineData("Page.razor", "  ", false)]
	[InlineData("main.py", "// 2", true)]                                 // not a comment in this language
	public void ABlankOrCommentLineHoldsNoBreakpoint(string fileName, string lineText, bool expected)
		=> Assert.Equal(expected, BreakpointStatementLocator.CanHoldBreakpoint(fileName, lineText));

	[Fact]
	public void LineText_ReportsWhereTheStatementEnds()
	{
		var second = BreakpointStatementLocator.FromLineText(ThreeStatements, 20);

		// The column after its ';'
		Assert.Equal(ThreeStatements.IndexOf("; var third", StringComparison.Ordinal) + 2, second.EndColumn);
	}

	[Theory]
	[InlineData("Console.WriteLine(\"a; b\"); Next();", 22, 1, true)]   // ';' inside a string literal
	[InlineData("Console.WriteLine(\"a; b\"); Next();", 30, 28, false)]
	[InlineData("var c = ';'; Next();", 11, 1, true)]                   // ';' as a character literal
	[InlineData("var s = \"\\\"; x\"; Next();", 14, 1, true)]           // an escaped quote does not end the string
	[InlineData("x = 1", 4, 1, true)]                                   // no separator at all
	[InlineData("", 1, 1, true)]
	public void LineText_IgnoresSeparatorsInLiterals(string line, int caretColumn, int expectedColumn, bool expectedFirst)
	{
		var statement = BreakpointStatementLocator.FromLineText(line, caretColumn);

		Assert.Equal(expectedColumn, statement.Column);
		Assert.Equal(expectedFirst, statement.IsFirst);
	}

	/// <summary>The caret is before the character after the '|'; the statement it is in is what stands between the brackets « ».</summary>
	[Theory]
	[InlineData("app.MapGet(\"/hello/{name}\", (string name) => «|new Greeting(name, 1)»);", false)]
	[InlineData("app.MapGet(\"/hello/{name}\", (string name) => «new Greeting(na|me, 1)»);", false)]
	[InlineData("«app.Map|Get(\"/hello\", (string name) => new Greeting(name));»", true)]
	[InlineData("«app.MapGet(\"/hello\", (string name) => new Greeting(name))|;»", true)]
	[InlineData("Use(x => «x.|A», y => y.B);", false)]
	[InlineData("Use(x => x.A, y => «y.|B»);", false)]
	[InlineData("Use(x => Other(y => «y.|B»));", false)]
	[InlineData("Use(x => «Oth|er(y => y.B)»);", false)]
	[InlineData("Run(() => { «Fir|st();» Second(); });", false)]
	[InlineData("Run(() => { First(); «Sec|ond();» });", false)]
	[InlineData("items.Select(i => «i.|Name»", false)]
	[InlineData("var f = x => «x |+ 1»;", false)]
	[InlineData("«var |f = x => x + 1;»", true)]
	[InlineData("var f = x => x + 1; «f(|2);»", false)]
	[InlineData("button.Click += (s, e) => «Ha|ndle(e, 1)»;", false)]
	[InlineData("next = x => «Oth|er(x)»", false)]
	[InlineData("var f = x => y => «x |+ y»;", false)]
	[InlineData("var f = () => { «Fir|st();» Second(); };", false)]
	// Not run later than the statement: an arm of a switch, the body of a member, a tuple
	[InlineData("«Use(x switch { 1 => \"o|ne\", _ => \"more\" });»", true)]
	[InlineData("«public int Sum() => a |+ b;»", true)]
	[InlineData("«public int Sum(int c = 1) => a |+ c;»", true)]
	[InlineData("«var more = a >= b |== c;»", true)]
	[InlineData("«var s = x switch { 1 => \"o|ne\", _ => \"more\" };»", true)]
	[InlineData("«})|;»", true)]
	public void LineText_FindsTheBodyOfALambda(string line, bool expectedFirst)
	{
		string text = line.Replace("«", "").Replace("»", "").Replace("|", "");
		int Column(char mark) => line[..line.IndexOf(mark)].Count(c => c is not ('«' or '»' or '|')) + 1;

		var statement = BreakpointStatementLocator.FromLineText(text, Column('|'));

		Assert.Equal((Column('«'), Column('»'), expectedFirst), (statement.Column, statement.EndColumn, statement.IsFirst));
	}

	[Fact]
	public void AdapterLocations_PreferTheInnermostStatementCoveringTheCaret()
	{
		// var doubled = items.Select(i => i * 2).ToList();   the statement at 3..52 contains the lambda body at 35..40
		var locations = new[] { (Line: 7, Column: 3, EndLine: 7, EndColumn: 52), (Line: 7, Column: 35, EndLine: 7, EndColumn: 40) };

		var inLambda = BreakpointStatementLocator.FromAdapterLocations(locations, 7, 37)!.Value;
		var afterLambda = BreakpointStatementLocator.FromAdapterLocations(locations, 7, 45)!.Value;

		Assert.Equal((35, 40, false), (inLambda.Column, inLambda.EndColumn, inLambda.IsFirst));
		Assert.Equal((3, 52, true), (afterLambda.Column, afterLambda.EndColumn, afterLambda.IsFirst));
	}

	[Fact]
	public void AdapterLocations_BetweenStatementsTakeTheOneBeforeAndIgnoreOtherLines()
	{
		var locations = new[] {
			(Line: 6, Column: 40, EndLine: 6, EndColumn: 50),
			(Line: 7, Column: 3, EndLine: 7, EndColumn: 10), (Line: 7, Column: 20, EndLine: 7, EndColumn: 30)
		};

		Assert.Equal(3, BreakpointStatementLocator.FromAdapterLocations(locations, 7, 15)!.Value.Column);
		Assert.Equal(20, BreakpointStatementLocator.FromAdapterLocations(locations, 7, 44)!.Value.Column);
		Assert.Equal(3, BreakpointStatementLocator.FromAdapterLocations(locations, 7, 1)!.Value.Column);
		Assert.Null(BreakpointStatementLocator.FromAdapterLocations(locations, 8, 5));
	}

	[Theory]
	[InlineData("/src/Program.cs", true)]
	[InlineData("/src/app.TS", true)]
	[InlineData("/src/MainWindow.xaml", false)]
	[InlineData("/src/script.py", false)]
	[InlineData(null, false)]
	public void ColumnBreakpoints_AreOfferedOnlyWhereSemicolonsSeparateStatements(string? fileName, bool expected)
	{
		Assert.Equal(expected, BreakpointStatementLocator.SupportsColumnBreakpoints(fileName));
	}

	[Fact]
	public async Task Session_SendsTheColumnAndReadsWhereTheAdapterBoundEachBreakpoint()
	{
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		var port = ((IPEndPoint)listener.LocalEndpoint).Port;
		var requests = new List<JsonObject>();
		var server = Task.Run(async () => {
			using var peer = await listener.AcceptTcpClientAsync();
			using var stream = peer.GetStream();
			using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
			int seq = 0;
			async Task Send(JsonObject message)
			{
				message["seq"] = ++seq;
				byte[] body = Encoding.UTF8.GetBytes(message.ToJsonString());
				await stream.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
				await stream.WriteAsync(body);
			}
			while (true) {
				string? header = await reader.ReadLineAsync();
				if (header == null) return;
				int length = int.Parse(header["Content-Length:".Length..].Trim());
				Assert.Equal("", await reader.ReadLineAsync());
				var chars = new char[length];
				Assert.Equal(length, await reader.ReadBlockAsync(chars, 0, length));
				var request = JsonNode.Parse(new string(chars))!.AsObject();
				requests.Add(request);
				string command = request["command"]!.GetValue<string>();
				await Send(new JsonObject {
					["type"] = "response", ["request_seq"] = request["seq"]!.GetValue<int>(), ["success"] = true, ["command"] = command,
					["body"] = command == "setBreakpoints"
						? new JsonObject { ["breakpoints"] = new JsonArray(
							new JsonObject { ["id"] = 1, ["line"] = 9, ["verified"] = false },
							new JsonObject { ["id"] = 2, ["line"] = 9, ["column"] = 18, ["endLine"] = 9, ["endColumn"] = 41, ["verified"] = true }) }
						: new JsonObject()
				});
				if (command == "setBreakpoints") {
					// The module loads later: the adapter then reports the first breakpoint as bound
					await Send(new JsonObject {
						["type"] = "event", ["event"] = "breakpoint",
						["body"] = new JsonObject { ["reason"] = "changed", ["breakpoint"] = new JsonObject {
							["id"] = 1, ["line"] = 9, ["column"] = 3, ["endLine"] = 9, ["endColumn"] = 17, ["verified"] = true } }
					});
				}
				if (command == "disconnect") return;
			}
		});
		using var session = new DapSession();
		var changed = new TaskCompletionSource<DapBreakpointVerification>(TaskCreationOptions.RunContinuationsAsynchronously);
		session.BreakpointChanged += b => changed.TrySetResult(b);
		await session.StartRemoteAsync("127.0.0.1", port, new JsonObject { ["sessionToken"] = "token" });

		var results = await session.SetBreakpointsAsync("/src/Program.cs", new[] {
			new DapSourceBreakpoint { Line = 9 },
			new DapSourceBreakpoint { Line = 9, Column = 20, Condition = "second > 1" }
		});
		var later = await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
		session.Stop();
		await server.WaitAsync(TimeSpan.FromSeconds(5));

		var sent = requests.Single(r => r["command"]!.GetValue<string>() == "setBreakpoints")["arguments"]!["breakpoints"]!.AsArray();
		Assert.Null(sent[0]!["column"]); // a line breakpoint leaves the statement to the adapter
		Assert.Equal(20, sent[1]!["column"]!.GetValue<int>());
		Assert.Equal(9, sent[1]!["line"]!.GetValue<int>());

		Assert.Equal(2, results.Count);
		Assert.False(results[0].Verified);
		Assert.Equal(1, results[0].Id);
		Assert.Equal(0, results[0].Column);
		Assert.True(results[1].Verified);
		Assert.Equal((2, 9, 18, 9, 41), (results[1].Id!.Value, results[1].Line, results[1].Column, results[1].EndLine, results[1].EndColumn));

		Assert.Equal((1, 3, 17, true), (later.Id!.Value, later.Column, later.EndColumn, later.Verified));
	}
}
