using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

public class CSharpSourceMembersTests
{
    // One line per type or member, indented as nested.
    static string[] Shown(string text, params string[] symbols)
    {
        return [.. Lines(CSharpSourceMembers.Parse(text, symbols), "")];

        static IEnumerable<string> Lines(IEnumerable<SourceMember> members, string indent)
            => members.SelectMany(member => Lines(member.Children, indent + "  ")
                .Prepend(indent + member.Kind + " " + member.Access + (member.IsStatic ? " static" : "") + (member.IsExtension ? " extension" : "") + " | " + member.Name));
    }

    [Fact]
    public void TypesAndMembers_StandInTheOrderOfTheFile_WithoutNamespaces()
        => Assert.Equal([
            "Class Public | Customer",
            "  Field Private | id : int",
            "  Property Public | Name : string",
            "  Method Public | Save() : void",
            "  Method Private | Validate() : bool",
            "Enum Internal | CustomerKind",
            "  EnumValue Public | Private",
            "  EnumValue Public | Business",
        ], Shown("""
            namespace MyApp.Models
            {
                public class Customer
                {
                    int id;
                    public string Name { get; set; }
                    public void Save() { }
                    private bool Validate() => true;
                }
            }
            namespace MyApp.Other { enum CustomerKind { Private, Business } }
            """));

    [Fact]
    public void EveryAccess_IsToldApart_AndTheDefaultDependsOnThePlace()
        => Assert.Equal([
            "Class Internal | C",
            "  Field Internal | a : int",
            "  Field Protected | b : int",
            "  Field ProtectedInternal | c : int",
            "  Field PrivateProtected | d : int",
            "  Class Private | Nested",
            "    Method Private static | M() : void",
            "Interface Public | I",
            "  Method Public | M() : void",
        ], Shown("""
            namespace N;
            class C {
                internal int a; protected int b; protected internal int c; private protected int d;
                class Nested { static void M() { } }
            }
            public interface I { void M(); }
            """));

    [Fact]
    public void EveryKindOfMember_IsNamedAsInTheDecompiler()
        => Assert.Equal([
            "Class Public | C<T>",
            "  Literal Private | Max : int",
            "  FieldReadOnly Private | a : string",
            "  FieldReadOnly Private | b : string",
            "  Event Public | Changed : EventHandler",
            "  Constructor Public | C(int, List<string>)",
            "  Constructor Private static | C()",
            "  Method Private | ~C()",
            "  Indexer Public | this[int] : string",
            "  VirtualMethod Protected | OnLoaded(object, ref int) : void",
            "  VirtualMethod Public | ToString() : string",
            "  Method Public | Map<U>(Func<T, U>) : U[]",
            "  Method Private | IDisposable.Dispose() : void",
            "  PInvokeMethod Private static | Beep() : bool",
            "  Operator Public | operator +(C<T>, C<T>) : C<T>",
            "  Operator Public | explicit operator int(C<T>)",
            "Delegate Public | Handler<T>",
            "Struct Public | Point",
            "  Property Public | X : int",
            "Class Internal static | Extensions",
            "  Method Public extension | Twice(int) : int",
            "  Property Public extension | IsBlank : bool",
        ], Shown("""
            public class C<T> : IDisposable {
                const int Max = 1;
                readonly string a, b;
                public event EventHandler Changed;
                public C(int count, List<string> names) { }
                static C() { }
                ~C() { }
                public string this[int index] => "";
                protected virtual void OnLoaded(object sender, ref int count) { }
                public override string ToString() => "";
                public U[] Map<U>(Func<T, U> map) => null;
                void IDisposable.Dispose() { }
                static extern bool Beep();
                public static C<T> operator +(C<T> left, C<T> right) => left;
                public static explicit operator int(C<T> value) => 0;
            }
            public delegate void Handler<T>(T value);
            public record struct Point(int X);
            static class Extensions {
                public static int Twice(this int value) => 2 * value;
                extension(string text) { public bool IsBlank => true; }
            }
            """));

    [Fact]
    public void AFileInTheMiddleOfAnEdit_ShowsWhatCanBeMadeOut()
    {
        Assert.Empty(Shown(""));
        Assert.Empty(Shown("using System;\nConsole.WriteLine(1);"));
        string[] shown = Shown("class A { public void First() { if ( } public int Second; ");
        Assert.Contains("Class Internal | A", shown);
        Assert.Contains("  Method Public | First() : void", shown);
    }

    [Fact]
    public void CodeLeftOutByTheProject_IsLeftOut()
    {
        const string text = "class A { }\n#if EXTRA\nclass B { }\n#endif";
        Assert.Equal(["Class Internal | A"], Shown(text));
        Assert.Equal(["Class Internal | A", "Class Internal | B"], Shown(text, "EXTRA"));
    }

    [Fact]
    public void Places_AreThoseOfTheNames()
    {
        const string text = "/// <summary>A type.</summary>\n[Obsolete] public class A\r\n{\n\tpublic A(int a) { }\n    int x, y;\n}";
        var type = Assert.Single(CSharpSourceMembers.Parse(text, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal((2, 25), (type.Line, type.Column));
        Assert.Equal([(4, 9), (5, 9), (5, 12)], type.Children.Select(member => (member.Line, member.Column)));
    }
}
