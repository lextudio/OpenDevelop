using System;
using System.Linq;
using Debugger.AddIn.Service;
using Xunit;

namespace OpenDevelop.Base.Tests;

// What the text of the stopped method says: the variables its lines use, and the lines this call cannot run any more.
// "//>" ends the line the program is stopped on. Lines are named by their code, so the expectations read as the source does.
public sealed class StoppedMethodTests
{
	static (StoppedMethod Method, string[] Lines) At(string source, string file = "a.cs")
	{
		var lines = source.Replace("\r", "").Split('\n');
		string mark = file.EndsWith(".vb", StringComparison.Ordinal) ? "'>" : "//>";
		int line = Array.FindIndex(lines, l => l.EndsWith(mark, StringComparison.Ordinal));
		var method = StoppedMethod.Find(file, source, line + 1, 0);
		Assert.NotNull(method);
		return (method, lines);
	}

	// "4: a, .b": line 4 uses a and the member b.
	static string Names(string source, string file = "a.cs")
	{
		var (method, _) = At(source, file);
		return string.Join(" | ", method.GetNames().GroupBy(n => n.Line).Select(g => g.Key + ": " + string.Join(", ", g.Select(n => (n.IsMember ? "." : "") + n.Name))));
	}

	static string Faded(string source)
	{
		var (method, lines) = At(source);
		return string.Join(" ", method.GetUnreachableLines().Select(l => lines[l - 1].Trim()));
	}

	[Fact]
	public void Names_AreTheVariablesOfEachLineUpToTheStatement()
		=> Assert.Equal("3: x, text | 4: a, x | 5: a, .count, text | 6: .Size, a", Names("""
			class C {
				int count; int Size { get; set; } int Slow => 1;
				void M(int x, string text) {
					var a = x + 1;
					a += count + Slow + text.Length;
					this.Size = a; //>
					var later = 1;
				}
			}
			"""));

	[Fact]
	public void Names_LeaveOutTypesCallsOtherMembersAndNameof()
		=> Assert.Equal("3: s | 4: p, s", Names("""
			class C {
				string P; string s2;
				void M(string s) {
					var p = new C { P = s, s2 = string.Format("{0}", nameof(s2)) };
					M("x"); //>
				}
			}
			"""));

	[Fact]
	public void Names_OfAScopeThatEndedAreLeftOut_AndAFieldBehindALocalToo()
		=> Assert.Equal("3: n | 5: n | 6: i, n | 7: i", Names("""
			class C {
				int i;
				void M(int n) {
					for (int i = 0; i < 2; i++) { }
					n++;
					for (int i = n; i < 9; i++) {
						N(i); //>
					}
				}
			}
			"""));

	// Their getters may be code of a derived type.
	[Fact]
	public void Names_LeaveOutPropertiesOthersCanWrite()
	{
		Assert.Equal("7: .A", Names("""
			abstract class C {
				int A { get; }
				protected abstract int B { get; }
				protected virtual int D { get; set; }
				public override int E { get; }
				void M() {
					M(A, B, D, E); //>
				}
			}
			"""));
		Assert.Equal("", Names("interface I {\n\tint A { get; }\n\tvoid M() {\n\t\tN(A); //>\n\t}\n}"));
		Assert.Equal("5: .A", Names("Class C\n\tProperty A As Integer\n\tOverridable Property B As Integer\n\tSub M()\n\t\tN(A, B) '>\n\tEnd Sub\nEnd Class", "a.vb"));
	}

	[Fact]
	public void Faded_AFilterMayPassTheExceptionOn()
	{
		const string source = """
			class C {
				void M() {
					try {
						A();
					} catch (X) {
						B();
					} catch (Y)
						when (F()) {
						C();
					} catch (Z) {
						D();
					}
				}
			}
			""";
		Assert.Equal("try { A(); } catch (X) { B();", Faded(source.Replace("when (F()) {", "when (F()) { //>")));
		Assert.Equal("try { A(); } catch (X) { B(); } catch (Z) { D(); }", Faded(source.Replace("C();", "C(); //>")));
	}

	[Fact]
	public void Names_WhatTheStatementDeclaresIsNotThereYet()
		=> Assert.Equal("2: x | 3: x", Names("""
			class C {
				void M(int x) {
					var a = x; //>
				}
			}
			"""));

	[Fact]
	public void Names_InALambdaAreItsOwn()
		=> Assert.Equal("5: v | 6: b, v", Names("""
			class C {
				void M(int x) {
					var a = x;
					System.Action<int> f =
						v => {
							var b = v;
							M(1); //>
						};
				}
			}
			"""));

	[Fact]
	public void Names_ALambdaCaptures_AreNotTheFieldsTheyHide()
	{
		Assert.Equal("6: x | 7: .y", Names("""
			class C {
				int x, y;
				void M(int x) {
					{ int y = 1; }
					Action f = () => {
						N(x);
						N(y); //>
					};
				}
			}
			"""));
		Assert.Equal("3: a", Names("var a = 1;\nvoid F() {\n\tG(a); //>\n}"));
	}

	[Fact]
	public void Names_InTopLevelStatements()
		=> Assert.Equal("2: a | 3: a", Names("""
			using System;
			var a = 1;
			Console.WriteLine(a); //>
			"""));

	[Fact]
	public void Names_InVisualBasic_IgnoreCase()
		=> Assert.Equal("3: x | 4: a, x | 5: A, .count", Names("""
			Class C
				Dim count As Integer
				Sub M(x As Integer)
					Dim a = x + 1
					Console.WriteLine(A + count) '>
				End Sub
			End Class
			""", "a.vb"));

	[Fact]
	public void Faded_BeforeTheStatement_AndTheOtherBranch()
		=> Assert.Equal("A(); if (x) { } else { D(); }", Faded("""
			class C {
				void M(bool x) {
					A();
					if (x) {
						B(); //>
						C();
					} else {
						D();
					}
					E();
				}
			}
			"""));

	[Fact]
	public void Faded_ALoopLeadsBack()
		=> Assert.Equal("A();", Faded("""
			class C {
				void M() {
					A();
					foreach (var i in L) {
						B();
						C(); //>
					}
					D();
				}
			}
			"""));

	[Fact]
	public void Faded_AfterBreakReturnAndThrow()
	{
		Assert.Equal("A(); while (true) { B(); C(); D();", Faded("""
			class C {
				void M() {
					A();
					while (true) {
						B();
						break; //>
						C();
					}
					return;
					D();
				}
			}
			"""));
		Assert.Equal("A(); B(); D();", Faded("""
			class C {
				void M() {
					A();
					{
						throw new E(); //>
						B();
					}
					D();
				}
			}
			"""));
	}

	[Fact]
	public void Faded_AnEndlessLoopIsNotLeft()
		=> Assert.Equal("C();", Faded("""
			class C {
				void M() {
					for (;;) {
						A(); //>
						B();
					}
					C();
				}
			}
			"""));

	[Fact]
	public void Faded_NotHandlersLocalFunctionsAndLambdas()
		=> Assert.Equal("A(); Action f = () => { }; try {", Faded("""
			class C {
				void M() {
					A();
					Action f = () => {
						Later();
					};
					void Local() {
						B();
					}
					try {
						return; //>
					} catch (X) {
						C();
					} finally {
						D();
					}
					E();
				}
			}
			"""));

	[Fact]
	public void Faded_NotWhatIsReadLater()
		=> Assert.Equal("A(); var q = L var r = from i in L", Faded("""
			class C {
				void M() {
					A();
					var q = L
						.Where(x => x > 0)
						.Select(x => x * 2);
					var r = from i in L
						where i > 0
						select i;
					foreach (var i in q) //>
						B();
				}
			}
			"""));

	[Fact]
	public void Faded_AJumpGoesOnAfterFinally()
		=> Assert.Equal("while (x) { try { break;", Faded("""
			class C {
				void M(bool x) {
					while (x) {
						try {
							break;
						} finally {
							A(); //>
						}
						return;
					}
					B();
				}
			}
			"""));

	[Theory]
	[InlineData("do {\n\tA(); //>\n\tB();\n} while (x);\nC();", "")]
	[InlineData("do {\n\tA();\n\tcontinue; //>\n} while (x);\nC();", "")]
	[InlineData("A();\nyield break; //>\nC();", "A(); C();")]
	[InlineData("while (x) {\n\tcontinue;\n\tB();\n}\nC(); //>", "while (x) { continue; B(); }")]
	public void Faded_LoopsAndIterators(string statements, string expected)
		=> Assert.Equal(expected, Faded("class C {\nvoid M() {\n" + statements + "\n}\n}"));

	[Fact]
	public void Faded_InASwitch()
	{
		Assert.Equal("switch (x) { case 2: B(); break;", Faded("""
			class C {
				void M(int x) {
					switch (x) {
						case 1:
							break; //>
						case 2:
							B();
							break;
					}
					D();
				}
			}
			"""));
		Assert.Equal("", Faded("""
			class C {
				void M(int x) {
					switch (x) {
						case 1:
							goto case 2; //>
						case 2:
							B();
							break;
					}
				}
			}
			"""));
	}

	[Fact]
	public void Faded_AtTheClosingBraceAll_AtTheOpeningOneNothing_WithALabelNothing()
	{
		Assert.Equal("A();", Faded("class C {\n\tvoid M() {\n\t\tA();\n\t} //>\n}"));
		Assert.Equal("", Faded("class C {\n\tvoid M()\n\t{ //>\n\t\tA();\n\t}\n}"));
		Assert.Equal("", Faded("class C {\n\tvoid M() {\n\t\tagain:\n\t\tA();\n\t\tB(); //>\n\t\tgoto again;\n\t}\n}"));
	}

	[Fact]
	public void ConditionalCompilation_FollowsTheSymbols_AndFadesNothing()
	{
		const string source = "class C {\nvoid M(int x) {\nA();\nB(x);\n#if !DEBUG\nreturn;\n#else\nvar y = x;\n#endif\nC();\n}\n}";
		var method = StoppedMethod.Find("a.cs", source, 10, 1, new[] { "DEBUG" });
		Assert.Empty(method.GetUnreachableLines());
		Assert.Equal("2 x, 4 x, 8 y, 8 x", string.Join(", ", method.GetNames().Select(n => n.Line + " " + n.Name)));
		// Stopped in code that is off with the symbols known here.
		Assert.Null(StoppedMethod.Find("a.cs", source, 8, 1));
		Assert.NotNull(StoppedMethod.Find("a.cs", source, 8, 1, new[] { "DEBUG" }));
	}

	[Theory]
	[InlineData("a.fs")]
	[InlineData("a.razor")]
	public void OtherLanguages_HaveNone(string file) => Assert.Null(StoppedMethod.Find(file, "class C { void M() { } }", 1, 1));
}
