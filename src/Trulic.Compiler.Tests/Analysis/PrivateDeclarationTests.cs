using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The two analysis rules of the <c>private</c> modifier (#1247), each pinned
/// as the whole diagnostic list of the analysis:
/// <list type="bullet">
///   <item>TRULIC2176: another module cannot import or name a private
///   declaration, in any spelling that reaches it, and the diagnostic names
///   the declaration and its module.</item>
///   <item>TRULIC2177: a declaration another module can reach cannot name a
///   private type of its module in its surface (C# CS0050/CS0052).</item>
/// </list>
/// </summary>
public class PrivateDeclarationTests
{
    /// <summary>Supported channel routes: whole error, member and bare inline.
    /// Module qualifiers are refused by the channel owner (TRULIC2171); ordinary
    /// declarations have no internal source modifier.</summary>
    public static TheoryData<string, string, string, string> ForeignChannels()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var kind in new[] { "error", "alias", "shape", "entity" })
        foreach (var visibility in new[] { "private ", "" })
        foreach (var consumer in new[] { "private ", "" })
        foreach (var spelling in new[] { "member", "bare" })
            data.Add(kind, visibility, consumer, spelling);
        return data;
    }

    [Theory]
    [MemberData(nameof(ForeignChannels))]
    public void ForeignRejectionChannels_RespectTheirSemanticOwners(string kind, string visibility, string consumer, string spelling)
    {
        var declaration = kind switch
        {
            "error" => "error Fault { Bad }",
            "alias" => "type Fault: Integer\n  check value > 0 rejects Bad(\"bad\")",
            "shape" => "shape Fault {\n  N: Integer\n  check N > 0 rejects Bad(\"bad\")\n}",
            _ => "entity Fault {\n  Id: Uuid\n  N: Integer\n  check N > 0 rejects Bad(\"bad\")\n}",
        };
        var lib = TrulicParser.Parse("module Probe.Channels\n" + visibility + declaration + "\n");
        var channel = spelling == "member" ? "Fault.Bad" : kind == "error" ? "Fault" : "Bad";
        var prefix = consumer + "pure F(n: Integer): Integer rejects ";
        var user = TrulicParser.Parse("module Probe.User\nimport Probe.Channels\n\n" + prefix + channel
            + " verify \"f\" { (1) == 1 } { return n; }\n");
        var expected = new List<string>
        {
            kind == "error" && spelling == "bare"
                ? "TRULIC3003 4:1 Rejection variant 'Bad' is declared in 'Fault' but never used in function 'F'"
                : $"TRULIC3003 4:1 Rejection 'Fault.Bad' is declared in `rejects {channel}` but never used in function 'F'",
        };
        if (visibility == "private ")
            expected.Add($"TRULIC2176 4:{prefix.Length + 1} 'Fault' is private to module 'Probe.Channels': another module cannot use it");
        var diagnostics = SemanticAnalyzer.Analyze([lib, user]).Diagnostics;
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Equal(expected.Order(StringComparer.Ordinal), diagnostics.Select(Render).Order(StringComparer.Ordinal));
    }

    private const string Lib = """
        module Probe.Lib

        private type Cents: Integer
          check value >= 0 rejects "negative"

        private shape Box {
          Size: Integer
          example One { Size: 1 }
        }

        private union Light {
          Red
          Green
        }

        private enum Level {
          Low
          High
        }

        private error Oops {
          Bad
        }

        private trait Named {
          Name: String
        }

        private pure Helper(n: Integer): Integer
        {
          return n + 1;
        }

        pure Visible(n: Integer): Integer
          verify "v" {
            (1) == 2
          }
        {
          return Helper(n);
        }
        """;

    private static string Render(Diagnostic d) =>
        $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}";

    /// <summary>Every diagnostic of analysing <see cref="Lib"/> with a user
    /// module made of <paramref name="import"/> on line 3 and
    /// <paramref name="body"/> from line 5.</summary>
    private static string[] AnalyzeUser(string import, string body)
    {
        var user = "module Probe.User\n\n" + import + "\n\n" + body + "\n";
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Lib)!, TrulicParser.Parse(user)!]);
        return [.. analysis.Diagnostics.Select(Render)];
    }

    private static string Used(string name, int line, int column) =>
        $"TRULIC2176 {line}:{column} '{name}' is private to module 'Probe.Lib': another module cannot use it";

    private static string Imported(string name) =>
        $"TRULIC2176 3:1 '{name}' is private to module 'Probe.Lib': another module cannot import it";

    public static TheoryData<string, string, string, string[]> References => new()
    {
        { "bare call", "import Probe.Lib",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 2 } { return Helper(n); }",
            [Used("Helper", 5, 62)] },
        { "qualified call", "import Probe.Lib",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 2 } { return Lib.Helper(n); }",
            [Used("Helper", 5, 62)] },
        { "member call", "import Probe.Lib",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { return n.Helper(); }",
            [Used("Helper", 5, 62)] },
        { "qualified call beside a public one", "import Probe.Lib",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { return Lib.Helper(n) + Lib.Visible(n); }",
            [Used("Helper", 5, 62)] },
        { "parameter type", "import Probe.Lib",
            "pure F(c: Cents): Integer verify \"f\" { (1) == 1 } { return 1; }",
            [Used("Cents", 5, 11)] },
        { "type argument", "import Probe.Lib",
            "pure F(l: List<Box>): Integer verify \"f\" { ([]) == 1 } { return 1; }",
            [Used("Box", 5, 16)] },
        { "return type and constructions", "import Probe.Lib",
            "pure F(n: Integer): Box verify \"f\" { (1) == Box { Size: 1 } } { return Box { Size: n }; }",
            [Used("Box", 5, 21), Used("Box", 5, 45), Used("Box", 5, 72)] },
        { "alias construction", "import Probe.Lib",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { let c = Cents(1); return 1; }",
            [Used("Cents", 5, 63)] },
        { "qualified alias construction", "import Probe.Lib",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { let c = Lib.Cents(1); return 1; }",
            [Used("Cents", 5, 63)] },
        { "qualified shape construction", "import Probe.Lib",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { let b = Lib.Box { Size: 1 }; return b.Size; }",
            [Used("Box", 5, 63)] },
        { "qualified example", "import Probe.Lib as L",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { let b = L.Box.One; return b.Size; }",
            [Used("Box", 5, 63)] },
        // A member read through the example names the private type too (#1441).
        { "member of a qualified example", "import Probe.Lib as L",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { return L.Box.One.Size; }",
            [Used("Box", 5, 62)] },
        { "member of a member of an example behind the module path", "import Probe.Lib",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { let t = Probe.Lib.Box.One.Size.Text; return 1; }",
            [Used("Box", 5, 63)] },
        { "union case", "import Probe.Lib",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { let l = Light.Red; return 1; }",
            [Used("Light", 5, 63)] },
        { "qualified union case", "import Probe.Lib",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { let l = Lib.Light.Red; return 1; }",
            [Used("Light", 5, 63)] },
        { "union case patterns", "import Probe.Lib",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { return match Light.Red {\n Red => 1\n Green => 2\n }; }",
            [Used("Light", 5, 68), Used("Light", 6, 2), Used("Light", 7, 2)] },
        { "enum value", "import Probe.Lib",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { let l = Level.Low; return 1; }",
            [Used("Level", 5, 63)] },
        { "error in rejects, check and row", "import Probe.Lib",
            "pure F(n: Integer): Integer rejects Oops check n > 0 rejects Oops.Bad verify \"f\" {\n (1) == 1\n (0) rejects Oops.Bad\n } { return 1; }",
            [Used("Oops", 5, 37), Used("Oops", 5, 62), Used("Oops", 7, 14)] },
        { "shape field", "import Probe.Lib", "shape S { B: Box }", [Used("Box", 5, 14)] },
        { "alias base", "import Probe.Lib", "type T: Cents", [Used("Cents", 5, 9)] },
        { "union case payload", "import Probe.Lib", "union U { Wrap(L: Level) }", [Used("Level", 5, 19)] },
        { "union type case", "import Probe.Lib", "union U(Box)", [Used("Box", 5, 9)] },
        { "trait", "import Probe.Lib", "shape S: Named { Name: String }", [Used("Named", 5, 10)] },
        { "listed function", "import Probe.Lib { Helper }",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 2 } { return Helper(n); }",
            [Imported("Helper"), Used("Helper", 5, 62)] },
        { "listed type", "import Probe.Lib { Cents }",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { return 1; }",
            [Imported("Cents")] },
        // A private declaration binds no name in the importer, so the
        // importer may declare its own under that name.
        { "own function of the same name", "import Probe.Lib",
            "pure Helper(n: Integer): Integer verify \"f\" { (1) == 2 } { return n + 1; }",
            [] },
        { "own shape of the same name", "import Probe.Lib", "shape Box { Size: Integer }", [] },
        { "listed public function", "import Probe.Lib { Visible }",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 2 } { return Visible(n); }",
            [] },
        // A bare case name would have come with its union, so the finding
        // names the union, as it does at a case pattern.
        { "bare union case", "import Probe.Lib",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { let l = Red; return 1; }",
            [Used("Light", 5, 63)] },
        { "bare error case", "import Probe.Lib",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { let e = Bad; return 1; }",
            [Used("Oops", 5, 63)] },
    };

    [Theory]
    [MemberData(nameof(References))]
    public void AReferenceFromAnotherModule_ToAPrivateDeclaration_IsTRULIC2176(
        string form, string import, string body, string[] expected)
    {
        _ = form;
        Assert.Equal(expected, AnalyzeUser(import, body));
    }

    [Fact]
    public void TRULIC2176_NamesTheDeclarationAndItsModule_AndSaysWhatToDo()
    {
        var user = TrulicParser.Parse("""
            module Probe.User

            import Probe.Lib { Helper }

            pure F(n: Integer): Integer verify "f" { (1) == 2 } { return Lib.Helper(n); }
            """)!;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Lib)!, user]);

        Assert.Equal(
            [
                (DiagnosticCodes.PrivateDeclarationImported, DiagnosticSeverity.Error, 3, 1,
                    "'Helper' is private to module 'Probe.Lib': another module cannot import it",
                    "remove `Helper` from the import list, or drop `private` from its declaration in 'Probe.Lib'"),
                (DiagnosticCodes.PrivateDeclarationImported, DiagnosticSeverity.Error, 5, 62,
                    "'Helper' is private to module 'Probe.Lib': another module cannot use it",
                    "only 'Probe.Lib' reaches `Helper`; drop `private` from its declaration to use it here"),
            ],
            analysis.Diagnostics.Select(d => (d.Code, d.Severity, d.Location.Line, d.Location.Column, d.Message, d.Help)));
    }

    /// <summary>Private types of the module the cells of
    /// <see cref="Surfaces"/> are appended to, from line 17.</summary>
    private const string Prelude = """
        module Probe.Shapes

        private type Cents: Integer

        private shape Box {
          Size: Integer
        }

        private error Oops {
          Bad
        }

        private trait Named {
          Name: String
        }

        """;

    private static string Leak(string name, string visibility, string position, string named, int line, int column) =>
        $"TRULIC2177 {line}:{column} '{name}' is {visibility}, but its {position} names the private type '{named}': "
        + $"a module that reaches '{name}' cannot name '{named}'";

    public static TheoryData<string, string, string[]> Surfaces => new()
    {
        { "parameter",
            "pure F(b: Box): Integer verify \"f\" { (Box { Size: 1 }) == 1 } { return b.Size; }",
            [Leak("F", "public", "parameter 'b'", "Box", 17, 11)] },
        { "type argument of a parameter",
            "pure F(b: List<Box>): Integer verify \"f\" { ([]) == 0 } { return 0; }",
            [Leak("F", "public", "parameter 'b'", "Box", 17, 16)] },
        { "return type",
            "pure F(n: Integer): Box verify \"f\" { (1) == Box { Size: 1 } } { return Box { Size: n }; }",
            [Leak("F", "public", "return type", "Box", 17, 21)] },
        { "rejects clause",
            "pure F(n: Integer): Integer rejects Oops check n > 0 rejects Oops.Bad verify \"f\" {\n (1) == 1\n (0) rejects Oops.Bad\n } { return 1; }",
            [Leak("F", "public", "rejects clause", "Oops", 17, 37)] },
        { "alias base", "type Dollars: Cents", [Leak("Dollars", "public", "base type", "Cents", 17, 15)] },
        { "shape field", "shape S {\n  B: Box\n}", [Leak("S", "public", "field 'B'", "Box", 18, 6)] },
        { "entity field", "entity Order {\n  OrderId: Uuid\n  B: Box\n}",
            [Leak("Order", "public", "field 'B'", "Box", 19, 6)] },
        { "trait field", "trait T {\n  B: Box\n}", [Leak("T", "public", "field 'B'", "Box", 18, 6)] },
        { "union type case", "union U(Box)", [Leak("U", "public", "type case", "Box", 17, 9)] },
        { "union case payload", "union U {\n  Wrap(B: Box)\n}",
            [Leak("U", "public", "case 'Wrap' field 'B'", "Box", 18, 11)] },
        { "error case payload", "error E {\n  Bad(B: Box)\n}",
            [Leak("E", "public", "case 'Bad' field 'B'", "Box", 18, 10)] },
        { "every position of one function",
            "pure F(a: Box, c: Cents): Box rejects Oops check a.Size > 0 rejects Oops.Bad verify \"f\" {\n (Box { Size: 1 }, Cents(1)) == Box { Size: 1 }\n (Box { Size: 0 }, Cents(1)) rejects Oops.Bad\n } { return a; }",
            [
                Leak("F", "public", "parameter 'a'", "Box", 17, 11),
                Leak("F", "public", "parameter 'c'", "Cents", 17, 19),
                Leak("F", "public", "return type", "Box", 17, 27),
                Leak("F", "public", "rejects clause", "Oops", 17, 39),
            ] },
        // A private declaration may name private types: no other module
        // reaches either.
        { "private function", "private pure F(b: Box): Integer { return b.Size; }", [] },
        { "private shape", "private shape S {\n  B: Box\n}", [] },
        { "private alias", "private type Dollars: Cents", [] },
        // A body is no surface: what it uses stays inside the module.
        { "body use",
            "pure F(n: Integer): Integer verify \"f\" { (1) == 1 } { let b = Box { Size: n }; return b.Size; }",
            [] },
        // A public shape may fulfil a private trait, as a public C# class may
        // implement an internal interface: the trait adds no name to the
        // shape's surface that the shape does not declare itself.
        { "public shape of a private trait", "shape S: Named {\n  Name: String\n}", [] },
    };

    [Theory]
    [MemberData(nameof(Surfaces))]
    public void AReachableDeclaration_WhoseSurfaceNamesAPrivateType_IsTRULIC2177(
        string position, string cell, string[] expected)
    {
        _ = position;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Prelude + "\n" + cell + "\n")!]);
        Assert.Equal(expected, analysis.Diagnostics.Select(Render).ToArray());
    }

    [Fact]
    public void TRULIC2177_SaysWhatToDo()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Prelude + "\ntype Dollars: Cents\n")!]);
        var finding = Assert.Single(analysis.Diagnostics);
        Assert.Equal(
            (DiagnosticCodes.InconsistentVisibility, DiagnosticSeverity.Error,
                "write `private` on 'Dollars' too, or drop `private` from 'Cents'"),
            (finding.Code, finding.Severity, finding.Help));
    }
}
