using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A name a module neither declares nor imports, which another module of the
/// system declares (#1365): the undefined-name diagnostic keeps its code and
/// names the declaring module and the import, a name several modules declare
/// lists them, the edit-distance suggestion stays for a name no module
/// declares, and a member read or a construction that only follows from the
/// missing type reports nothing of its own. Each case pins the module's whole
/// diagnostic list, and the rewrite that <c>trulic compile fix</c> and the
/// editor's quick fix apply.
/// </summary>
public class UnimportedNameTests
{
    private const string Lines = "module R.C\n\nshape Line {\n  Price: Decimal\n  Qty: Integer\n}\n\nshape Other {\n  N: Integer\n}\n\nunion Color {\n  Red\n  Green\n}\n\npure Double(n: Integer): Integer\n  verify \"d\" {\n    (1) == 2\n  }\n{\n  return n * 2;\n}\n";

    private const string Issue = "module R.E\n\npure Uses(l: Line): Decimal\n  verify \"uses\" {\n    (Line { Price: 1.0, Qty: 1 }) == 1.0\n  }\n{\n  return l.Price;\n}\n";

    private static string Render(Diagnostic d) =>
        $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message} | {d.MissingImport?.Module}.{d.MissingImport?.Name}";

    /// <summary>The diagnostics of the module named <paramref name="module"/>,
    /// in source order, less the formatting and coverage findings no case
    /// here is about.</summary>
    private static string[] DiagnosticsOf(string module, params string[] sources) =>
        [.. SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).ModuleDiagnostics
            .Where(d => d.ModuleName == module && !d.Diagnostic.Code.StartsWith("TRULIC3", StringComparison.Ordinal))
            .Select(d => d.Diagnostic)
            .OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column)
            .Select(Render)];

    private static string Line(int line, int column, string help = "add `import R.C { Line }`") =>
        $"TRULIC2001 {line}:{column} Type 'Line' is not defined in this module; `R.C` declares it: {help} | R.C.Line";

    [Fact]
    public void TheIssueProgram_NamesTheDeclaringModuleAtEachUse_AndNothingElse()
    {
        Assert.Equal([Line(3, 14), Line(5, 6)], DiagnosticsOf("R.E", Lines, Issue));
    }

    public static TheoryData<string, string, string[]> Uses => new()
    {
        { "a construction in a body, read through a member",
            "module R.E\n\npure Uses(): Decimal\n  verify \"u\" {\n    () == 1.0\n  }\n{\n  return Line { Price: 1.0, Qty: 1 }.Price;\n}\n",
            [Line(8, 10)] },
        { "a let over a construction, and a let that writes the type",
            "module R.E\n\npure Uses(): Decimal\n  verify \"u\" {\n    () == 1.0\n  }\n{\n  let l = Line { Price: 1.0, Qty: 1 };\n  let m: Line = l;\n  return l.Price + m.Price;\n}\n",
            [Line(8, 11), Line(9, 10)] },
        { "a type argument",
            "module R.E\n\npure Count(xs: List<Line>): Integer\n  verify \"c\" {\n    ([]) == 0\n  }\n{\n  return xs.Length;\n}\n",
            [Line(3, 21)] },
        { "a function",
            "module R.E\n\npure Quad(n: Integer): Integer\n  verify \"q\" {\n    (1) == 4\n  }\n{\n  return Double(Double(n));\n}\n",
            [
                "TRULIC2002 8:10 Function 'Double' is not defined in this module; `R.C` declares it: add `import R.C { Double }` | R.C.Double",
                "TRULIC2002 8:17 Function 'Double' is not defined in this module; `R.C` declares it: add `import R.C { Double }` | R.C.Double",
            ] },
        { "a variant of a union",
            "module R.E\n\npure IsRed(c: Color): Boolean\n  verify \"r\" {\n    (Color.Red) == true\n  }\n{\n  return c == Color.Red;\n}\n",
            [
                "TRULIC2001 3:15 Type 'Color' is not defined in this module; `R.C` declares it: add `import R.C { Color }` | R.C.Color",
                "TRULIC2002 5:6 Qualified name 'Color.Red' is not defined in this module; `R.C` declares 'Color': add `import R.C { Color }` | R.C.Color",
                "TRULIC2002 8:15 Qualified name 'Color.Red' is not defined in this module; `R.C` declares 'Color': add `import R.C { Color }` | R.C.Color",
            ] },
        { "a case of a union in a match arm",
            "module R.E\n\npure Name(c: Color): String\n  verify \"n\" {\n    (Color.Red) == \"r\"\n    (Color.Green) == \"g\"\n  }\n{\n  return match c {\n    Color.Red => \"r\"\n    Color.Green => \"g\"\n  };\n}\n",
            [
                "TRULIC2001 3:14 Type 'Color' is not defined in this module; `R.C` declares it: add `import R.C { Color }` | R.C.Color",
                "TRULIC2002 5:6 Qualified name 'Color.Red' is not defined in this module; `R.C` declares 'Color': add `import R.C { Color }` | R.C.Color",
                "TRULIC2002 6:6 Qualified name 'Color.Green' is not defined in this module; `R.C` declares 'Color': add `import R.C { Color }` | R.C.Color",
                "TRULIC2002 10:5 Qualified name 'Color.Red' is not defined in this module; `R.C` declares 'Color': add `import R.C { Color }` | .",
                "TRULIC2002 11:5 Qualified name 'Color.Green' is not defined in this module; `R.C` declares 'Color': add `import R.C { Color }` | .",
            ] },
        { "a case of a union in a match arm, beside a selective import that leaves the union out",
            "module R.E\n\nimport R.C { Other }\n\npure Name(c: Color): String\n  verify \"n\" {\n    (Color.Red) == \"r\"\n  }\n{\n  return match c {\n    Color.Red => \"r\"\n    Color.Green => \"g\"\n  };\n}\n",
            [
                "TRULIC2001 5:14 Type 'Color' is not defined in this module; `R.C` declares it: add `Color` to `import R.C { Other }` | R.C.Color",
                "TRULIC2002 7:6 Qualified name 'Color.Red' is not defined in this module; `R.C` declares 'Color': add `Color` to `import R.C { Other }` | R.C.Color",
                "TRULIC2002 11:5 Qualified name 'Color.Red' is not defined in this module; `R.C` declares 'Color': add `Color` to `import R.C { Other }` | .",
                "TRULIC2002 12:5 Qualified name 'Color.Green' is not defined in this module; `R.C` declares 'Color': add `Color` to `import R.C { Other }` | .",
            ] },
        // A selective import of the declaring module that leaves the name out
        // takes the name into its list.
        { "a selective import that leaves the type out",
            "module R.E\n\nimport R.C as C { Other }\n\npure Uses(l: Line): Decimal\n  verify \"u\" {\n    (Line { Price: 1.0, Qty: 1 }) == 1.0\n  }\n{\n  return l.Price;\n}\n",
            [Line(5, 14, "add `Line` to `import R.C as C { Other }`"), Line(7, 6, "add `Line` to `import R.C as C { Other }`")] },
    };

    [Theory]
    [MemberData(nameof(Uses))]
    public void AnUnimportedName_NamesTheModuleThatDeclaresIt(string form, string user, string[] expected)
    {
        _ = form;
        Assert.Equal(expected, DiagnosticsOf("R.E", Lines, user));
    }

    [Fact]
    public void ANameSeveralModulesDeclare_ListsThem_AndOffersNoImport()
    {
        var other = "module R.D\n\nshape Line {\n  Price: Decimal\n}\n";
        var also = "module R.B\n\nshape Line {\n  Price: Decimal\n}\n";

        Assert.Equal(
            [
                "TRULIC2001 3:14 Type 'Line' is not defined in this module; `R.B`, `R.C` and `R.D` declare it: import it from one of them | .",
                "TRULIC2001 5:6 Type 'Line' is not defined in this module; `R.B`, `R.C` and `R.D` declare it: import it from one of them | .",
            ],
            DiagnosticsOf("R.E", Lines, other, also, Issue));
    }

    /// <summary>The main path: a private declaration is no module's to offer,
    /// and a name no module declares keeps its edit-distance suggestion and
    /// the member findings that follow from it. A row input whose parameter's
    /// type names nothing follows that type's refusal, as a read of the
    /// parameter already does, so it reports no TRULIC2157 of its own.</summary>
    [Fact]
    public void APrivateDeclaration_AndATypo_KeepTheSuggestion()
    {
        var hidden = Lines.Replace("shape Line", "private shape Line", StringComparison.Ordinal);
        Assert.Equal(
            [
                "TRULIC2001 3:14 Type 'Line' is not defined; did you mean 'Time'? | .",
                "TRULIC2123 8:12 Member 'Price' is not declared for this value | .",
            ],
            DiagnosticsOf("R.E", hidden, Issue));
        var typo = "module R.E\n\npure Uses(l: Lien): Integer\n  verify \"u\" {\n    (Lien { N: 1 }) == 1\n  }\n{\n  return l.N;\n}\n";
        Assert.Equal(
            [
                "TRULIC2001 3:14 Type 'Lien' is not defined; did you mean 'List'? | .",
                "TRULIC2001 5:6 Type 'Lien' is not defined; did you mean 'List'? | .",
                "TRULIC2123 8:12 Member 'N' is not declared for this value | .",
            ],
            DiagnosticsOf("R.E", Lines, typo));
    }

    /// <summary>A module the user imports whole already brings the name, so
    /// it is not offered again; the import fixes nothing there.</summary>
    [Fact]
    public void AModuleImportedWhole_IsNotOfferedAgain()
    {
        var user = "module R.E\n\nimport R.C\n\npure Uses(l: Line): Decimal\n  verify \"u\" {\n    (Line { Price: 1.0, Qty: 1 }) == 1.0\n  }\n{\n  return l.Price;\n}\n";
        Assert.Empty(DiagnosticsOf("R.E", Lines, user));
    }

    public static TheoryData<string, string, int> Fixes => new()
    {
        { "module R.E\n\npure Uses(l: Line): Decimal {\n  return l.Price;\n}\n",
            "module R.E\n\nimport R.C { Line }\n\npure Uses(l: Line): Decimal {\n  return l.Price;\n}\n", 1 },
        { "module R.E\n\nimport R.D\n\npure Uses(l: Line, c: Color): Decimal {\n  return l.Price;\n}\n",
            "module R.E\n\nimport R.D\nimport R.C { Color, Line }\n\npure Uses(l: Line, c: Color): Decimal {\n  return l.Price;\n}\n", 1 },
        { "module R.E\n\nimport R.C as C { Other }\n\npure Uses(l: Line): Decimal {\n  return l.Price + Double(1);\n}\n",
            "module R.E\n\nimport R.C as C { Other, Double, Line }\n\npure Uses(l: Line): Decimal {\n  return l.Price + Double(1);\n}\n", 1 },
    };

    [Theory]
    [MemberData(nameof(Fixes))]
    public void TheRewrite_AddsTheImport_AndTheModuleThenAnalyzesClean(string user, string expected, int applied)
    {
        var other = "module R.D\n\nshape Unrelated {\n  N: Integer\n}\n";
        var results = MissingImportRewriter.Rewrite([Lines, other, user]);

        Assert.Equal((Lines, 0), (results[0].Output, results[0].Applied));
        Assert.Equal((expected, applied), (results[2].Output, results[2].Applied));
        Assert.DoesNotContain(DiagnosticsOf("R.E", Lines, other, results[2].Output),
            d => d.StartsWith("TRULIC2001", StringComparison.Ordinal) || d.StartsWith("TRULIC2002", StringComparison.Ordinal));
    }

    [Fact]
    public void TheRewrite_LeavesANameSeveralModulesDeclare()
    {
        var other = "module R.D\n\nshape Line {\n  Price: Decimal\n}\n";
        var results = MissingImportRewriter.Rewrite([Lines, other, Issue]);

        Assert.All(results, result => Assert.Equal(0, result.Applied));
        Assert.Equal(Issue, results[2].Output);
    }

    /// <summary>A name its import already lists, which stays undefined for
    /// another reason, is not added again, so the rewrite ends.</summary>
    [Fact]
    public void TheRewrite_NeverAddsANameTheListHolds()
    {
        Assert.Empty(MissingImportRewriter.Plan(
            "module R.E\n\nimport R.C { Line }\n", [new MissingImport("R.C", "Line")]));
    }
    /// <summary>A member read whose receiver follows from an unimported name
    /// reports nothing of its own: a call of an unimported function, a
    /// <c>let</c> over one, and a field of a local record written with an
    /// unimported type. A call of an unimported type names it as a type.</summary>
    [Fact]
    public void AReadThroughAnUnimportedCallOrField_ReportsOnlyTheName()
    {
        const string library = "module R.C\n\nshape Line {\n  Price: Decimal\n}\n\ntype Code: String\n\npure MakeLine(): Line {\n  return Line { Price: 1.0 };\n}\n";
        const string user = "module R.E\n\nshape Box {\n  L: Line\n}\n\npure ViaCall(): Decimal {\n  return MakeLine().Price;\n}\n\npure ViaLet(): Decimal {\n  let x = MakeLine();\n  return x.Price;\n}\n\npure ViaField(b: Box): Decimal {\n  return b.L.Price;\n}\n\npure ViaAlias(): Integer {\n  return Code(\"x\").Length;\n}\n";
        static string Of(int line, int column, string subject, string name) =>
            $"TRULIC{(subject == "Function" || name == "Code" ? "2002" : "2001")} {line}:{column} {subject} '{name}' is not defined in this module; `R.C` declares it: add `import R.C {{ {name} }}` | R.C.{name}";

        Assert.Equal(
            [Of(4, 6, "Type", "Line"), Of(8, 10, "Function", "MakeLine"), Of(12, 11, "Function", "MakeLine"), Of(21, 10, "Type", "Code")],
            DiagnosticsOf("R.E", library, user));
    }

    /// <summary>A module that imports this one is named but not offered:
    /// importing it back is a cycle (TRULIC2081), so the message says so, the
    /// rewrite adds nothing, and a member read through the name stays
    /// silent.</summary>
    [Fact]
    public void AModuleThatImportsThisOne_IsNamedButNotOffered()
    {
        var cyclic = Lines.Replace("module R.C\n", "module R.C\n\nimport R.E { Uses }\n", StringComparison.Ordinal);
        const string cycle = "Type 'Line' is not defined in this module; `R.C` declares it but imports this module, so an import would be a cycle | .";

        Assert.Equal([$"TRULIC2001 3:14 {cycle}", $"TRULIC2001 5:6 {cycle}"], DiagnosticsOf("R.E", cyclic, Issue));
        Assert.All(MissingImportRewriter.Rewrite([cyclic, Issue]), result => Assert.Equal(0, result.Applied));
    }

    /// <summary>Two modules that each lack a name of the other are both
    /// offered the other's import, but one pass of the rewrite adds only the
    /// first: the second would close a cycle, so its module keeps the cycle
    /// message and the system has no TRULIC2081.</summary>
    [Fact]
    public void TwoModulesThatEachLackTheOthersName_GetOneImport_AndNoCycle()
    {
        const string a = "module R.A\n\nshape Line {\n  N: Integer\n}\n\npure UsesB(t: Tag): Integer {\n  return t.N;\n}\n";
        const string b = "module R.B\n\nshape Tag {\n  N: Integer\n}\n\npure UsesA(l: Line): Integer {\n  return l.N;\n}\n";

        var fixedSources = MissingImportRewriter.Rewrite([a, b]).Select(result => result.Output).ToArray();

        Assert.Contains("import R.B { Tag }", fixedSources[0], StringComparison.Ordinal);
        Assert.DoesNotContain("import", fixedSources[1], StringComparison.Ordinal);
        Assert.Empty(DiagnosticsOf("R.A", fixedSources));
        Assert.Equal(
            ["TRULIC2001 7:15 Type 'Line' is not defined in this module; `R.A` declares it but imports this module, so an import would be a cycle | ."],
            DiagnosticsOf("R.B", fixedSources));
    }

    /// <summary>A read further down a value whose type holds the missing
    /// name as an argument (<c>b.V.Price</c> over <c>Box&lt;Line&gt;</c>), from
    /// a parameter or a <c>let</c>, follows from the missing name and reports
    /// nothing of its own, also where the deeper member shares the first
    /// one's name (<c>b.V.V</c>).</summary>
    [Theory]
    [InlineData("Price")]
    [InlineData("V")]
    public void AReadDownATypeArgumentOfTheMissingType_ReportsOnlyTheName(string field)
    {
        var library = Lines.Replace("  Qty: Integer\n", "  Qty: Integer\n  V: Decimal\n", StringComparison.Ordinal);
        var user = $"module R.E\n\nshape Box<T> {{\n  V: T\n}}\n\npure Count(b: Box<Line>): Decimal {{\n  let m: Box<Line> = b;\n  return b.V.{field} + m.V.{field};\n}}\n";

        var diagnostics = DiagnosticsOf("R.E", library, user);

        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, d => Assert.StartsWith("TRULIC2001 ", d, StringComparison.Ordinal));
    }

    /// <summary>A misspelt member of a value whose type only holds the
    /// missing name as an argument is still reported: the members of
    /// <c>List&lt;Line&gt;</c> do not depend on <c>Line</c>.</summary>
    [Fact]
    public void AMisspeltMemberOfAListOfTheMissingType_IsStillReported()
    {
        const string user = "module R.E\n\npure Count(xs: List<Line>): Integer {\n  return xs.Lenght;\n}\n";

        var diagnostics = DiagnosticsOf("R.E", Lines, user);

        Assert.Equal(Line(3, 21), diagnostics[0]);
        Assert.Contains(diagnostics, d => d.StartsWith("TRULIC2123 4:", StringComparison.Ordinal) && d.Contains("Lenght", StringComparison.Ordinal));
    }

    /// <summary>An arm over a subject of another union keeps its own
    /// refusal, whatever its head names (an import's alias, a function, a
    /// union a selective import hides): the arm resolves through the
    /// subject, and an import would not fix it.</summary>
    [Theory]
    [InlineData("module R.App\n\nimport R.Other as Color\n\nunion Shade {\n  Red\n  Blue\n}\n\npure Name(s: Shade): Integer {\n  return match s {\n    Color.Red => 1\n    _ => 2\n  };\n}\n")]
    [InlineData("module R.App\n\nunion Shade {\n  Red\n  Blue\n}\n\npure Color(n: Integer): Integer {\n  return n;\n}\n\npure Name(s: Shade): Integer {\n  return match s {\n    Color.Red => 1\n    _ => 2\n  };\n}\n")]
    [InlineData("module R.App\n\nunion Shade {\n  Red\n  Blue\n}\n\npure Name(s: Shade): Integer {\n  return match s {\n    Color.Red => 1\n    _ => 2\n  };\n}\n")]
    [InlineData("module R.App\n\nimport R.Lib { Other }\n\nunion Shade {\n  Red\n  Blue\n}\n\npure Name(s: Shade): Integer {\n  return match s {\n    Color.Red => 1\n    _ => 2\n  };\n}\n")]
    public void APatternHeadTheModuleNamesOtherwise_KeepsItsRefusal(string user)
    {
        const string library = "module R.Lib\n\nunion Color {\n  Red\n  Green\n}\n\nshape Other {\n  N: Integer\n}\n";
        const string other = "module R.Other\n\nshape Thing {\n  N: Integer\n}\n";

        var diagnostics = DiagnosticsOf("R.App", library, other, user);

        Assert.Contains(diagnostics, d => d.StartsWith("TRULIC2157 ", StringComparison.Ordinal) && d.Contains("`Color.Red` names nothing here", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics, d => d.Contains("declares", StringComparison.Ordinal));
    }
    /// <summary>A module of the system whose path starts with the head's
    /// name, which this module does not import, gives the head no other
    /// meaning, so the arm still names the declaring module.</summary>
    [Fact]
    public void AnUnimportedModulePathNamedLikeTheHead_ChangesNothing()
    {
        const string user = "module R.E\n\npure Name(c: Color): String {\n  return match c {\n    Color.Red => \"r\"\n    Color.Green => \"g\"\n  };\n}\n";
        var diagnostics = DiagnosticsOf("R.E", Lines, "module Color.Util\n\nshape Tone {\n  N: Integer\n}\n", user);

        Assert.Equal(
            [
                "TRULIC2001 3:14 Type 'Color' is not defined in this module; `R.C` declares it: add `import R.C { Color }` | R.C.Color",
                "TRULIC2002 5:5 Qualified name 'Color.Red' is not defined in this module; `R.C` declares 'Color': add `import R.C { Color }` | .",
                "TRULIC2002 6:5 Qualified name 'Color.Green' is not defined in this module; `R.C` declares 'Color': add `import R.C { Color }` | .",
            ],
            diagnostics);
    }
}
