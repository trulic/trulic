using System.Text;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// Rule-level tests for the Ast-to-Doc visitor and facade. Each test feeds a
/// small source through
/// <see cref="Formatter.Format(string, FormattingOptions?)"/> and asserts one
/// canonical-style rule.
/// <para>
/// Every assertion pins the WHOLE output. A <c>Contains</c> on the one token a
/// rule is about leaves every other character of the file free to mutate
/// undetected.
/// </para>
/// </summary>
public class FormatterTests
{
    private static string Fmt(string src, IndentStyle style = IndentStyle.Spaces2, int width = 100) =>
        Formatter.FormatOrThrow(src, new FormattingOptions(width, style));

    [Fact]
    public void FunctionTagsKeepTheirSite()
    {
        const string expected = """
            module M

            @Secret
            private pure F(n: @Input Integer): @Output Integer {
              return n
            }

            """;
        Assert.Equal(expected, Fmt(expected));
    }

    [Fact]
    public void FunctionRowLabels_PreserveTheirWrittenOrderAndCase()
    {
        const string expected = """
            module M

            contextual F(left: Integer, right: Integer): Integer
              using [Moment]
            {
              return left + right

              verify "labels" { (right: 2, left: 1, Moment: "2026-01-01T00:00:00Z") == 3 }
            }

            """;
        Assert.Equal(expected, Fmt("""
            module M
            contextual F(left: Integer,right: Integer): Integer using [Moment]
            {
              return left+right

              verify "labels"{(right:2,left:1,Moment:"2026-01-01T00:00:00Z")==3}
            }
            """));
    }

    [Fact]
    public void ALaw_FormatsAsAssertAndItsCondition_AndIsAFixedPoint()
    {
        const string expected = """
            module M

            pure Max(a: Integer, b: Integer): Integer {
              return a >= b ? a : b

              verify "bound" forall (a, b) {
                assert it(a, b) >= a && it(a, b) >= b
                (a, b) == it(b, a)
              }
            }

            """;
        var formatted = Fmt("""
            module M
            pure Max(a: Integer, b: Integer): Integer {
              return a>=b ? a : b
              verify "bound" forall (a, b) {
                assert   it(a,b)>=a&&it(a,b)>=b
                (a,b)==it(b,a)
              }
            }
            """);

        Assert.Equal(expected, formatted);
        Assert.Equal(expected, Fmt(formatted));
    }

    /// <summary>
    /// A path in a record pattern parses as the destructure it abbreviates,
    /// and the formatter and the expression printer write it as the path.
    /// </summary>
    [Fact]
    public void APathInARecordPattern_KeepsItsSpelling()
    {
        const string expected = """
            module M

            pure F(b: Box): Integer {
              return match b {
                Box { N: 1, In.A: 3, In.B: 2, Out.X.Y: 4 } => 1
                { In.A: 5 } => 2
                Wrap.Boxed { B.In.A: 6 } => 3
                _ => 0
              }
            }

            """;
        Assert.Equal(expected, Fmt(expected));
        var body = Trulic.Compiler.Syntax.TrulicParser.Parse(expected).Declarations.OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>().Single().Body!;
        var arms = ((Trulic.Compiler.Syntax.Views.MatchExpressionSyntax)((Trulic.Compiler.Syntax.Views.ReturnStatementSyntax)body.Statements[0]).Value!).Arms;
        Assert.Equal(
            ["Box { N: 1, In.A: 3, In.B: 2, Out.X.Y: 4 }", "{ In.A: 5 }", "Wrap.Boxed { B.In.A: 6 }"],
            arms.Take(3).Select(arm => Trulic.Compiler.Syntax.SyntaxSpelling.Spell(arm.Pattern)).ToArray());
    }

    /// <summary>
    /// The written spelling of a path survives formatting in every shape the
    /// parser merges or keeps: paths that share a head around a same-named
    /// field of the outer record, three segments, fields on their own lines
    /// with a trailing comma, and names outside ASCII. Formatting is a fixed
    /// point, and the expression printer writes the arm as the source does.
    /// </summary>
    [Theory]
    [InlineData("Box { In.A: 1, A: 2, In.B: 3 }")]
    [InlineData("Outer { Bx.In.A: 1, Bx.N: 2 }")]
    [InlineData("Größe { Maß.Wert: 1, Maß.Ä: 2 }")]
    public void APathInARecordPattern_RoundTripsAndIsAFixedPoint(string pattern)
    {
        var source = $"module M\n\npure F(b: Box): Integer {{\n  return match b {{\n    {pattern} => 1\n    _ => 0\n  }}\n}}\n";
        Assert.Equal(source, Fmt(source));
        Assert.Equal(Fmt(source), Fmt(Fmt(source)));
        var body = Trulic.Compiler.Syntax.TrulicParser.Parse(source).Declarations.OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>().Single().Body!;
        var arm = ((Trulic.Compiler.Syntax.Views.MatchExpressionSyntax)((Trulic.Compiler.Syntax.Views.ReturnStatementSyntax)body.Statements[0]).Value!).Arms[0];
        Assert.Equal(pattern, Trulic.Compiler.Syntax.SyntaxSpelling.Spell(arm.Pattern));
    }

    /// <summary>One parameter loses its parentheses, several keep them, and a block body breaks onto its own
    /// lines (#1670).</summary>
    [Fact]
    public void LambdaHeads_AndBlockBodies_TakeOneLayout()
    {
        const string source = "module M\n\npure F(xs: List<Integer>): Integer\n{\n  let ys = xs.map((x) => x + 1)\n"
            + "  return ys.fold(0, ( acc ,x ) => { if (x > 2) { return acc } return acc + x })\n}\n";
        const string expected = """
            module M

            pure F(xs: List<Integer>): Integer {
              let ys = xs.map(x => x + 1)
              return ys.fold(0, (acc, x) => {
                if (x > 2) {
                  return acc
                }
                return acc + x
              })
            }

            """;
        Assert.Equal(expected, Fmt(source));
        Assert.Equal(expected, Fmt(expected));
    }

    [Fact]
    public void APathInARecordPattern_OnItsOwnLines_KeepsItsLines()
    {
        const string source = "module M\n\npure F(b: Box): Integer {\n  return match b {\n    Box {\n      In.A: 1\n      A: 2\n      In.B: 3\n    } => 1\n    _ => 0\n  }\n}\n";
        Assert.Equal(source, Fmt(source));
        Assert.Equal(source, Fmt(Fmt(source)));
    }

    [Fact]
    public void TypeAliasVerify_RoundTripsAsAttachedBlocks()
    {
        Assert.Equal(
            "module M\n\nerror Bad {\n  Invalid\n}\n\ntype Positive: Integer\n  check value > 0 rejects Bad.Invalid\n  verify \"boundary\" {\n    (0) rejects Bad.Invalid\n    (1) == 1\n  }\n",
            Fmt("module M\nerror Bad { Invalid }\ntype Positive: Integer\n"
                + "check value>0 rejects Bad.Invalid\nverify \"boundary\"{\n"
                + "(0) rejects Bad.Invalid\n(1)==1\n}\n"));
    }

    /// <summary>
    /// A row's <c>is value</c> and <c>is not value</c> keep the keyword they
    /// were written with (#744; local review N6): they mean <c>== value</c>
    /// and <c>!= value</c>, and the formatter used to write them so, on a
    /// function's rows and on a row of facts, <c>from</c> or not.
    /// </summary>
    [Fact]
    public void AnIsRow_KeepsItsKeyword()
    {
        const string src = """
            module M

            union Ev {
              Ping
            }

            union S {
              A
              B

              transitions {
                init A
                Ev {
                  Ping: A => B when true
                  Ping: _ => unchanged
                }

                verify "rows" {
                  [Ev.Ping] == B
                  [Ev.Ping] from B == B
                  [Ev.Ping] == B
                }
              }
            }

            pure Inc(n: Integer): Integer {
              return n + 1

              verify "adds one" {
                (1) == 2
                (1) != 3
                (2) == 3
                (2) != 4
              }
            }

            """;
        Assert.Equal(src, Fmt(src));
    }

    [Fact]
    public void VerifyHeaderFulfills_RoundTripsOnEverySite()
    {
        // #977: the header keeps its `fulfills(...)` list on a function, a
        // transition block and a projection, so a format is a no-op.
        const string src = """
            module M

            union Status {
              Draft
              Active
            }

            shape Order {
              Status: Status
              transitions on Status {
                Activate: Draft => Active

                verify "activates" fulfills("JIRA-42") {
                  Activate(Order.Draft) == Order.Draft with { Status: Status.Active }
                }
              }
            }

            pure Inc(n: Integer): Integer {
              return n + 1

              verify "adds one" fulfills("SPEC-104-B", "GH-123") { (1) == 2 }
            }

            projection Count handles OrderEvent {
              init {
                Total: 0
              }

              when Placed(evt) {
                return state with { Total: state.Total + 1 }
              }

              verify "counts" fulfills("REQ-9") { [OrderEvent.Placed { Id: 1 }] is { Total: 1 } }
            }

            """;
        Assert.Equal(src, Fmt(src));
    }

    /// <summary>A character that no reader can see stays an escape. A raw one becomes an escape too.</summary>
    [Theory]
    [InlineData(@"\x01", @"\u0001")]
    [InlineData(@"\0", @"\0")]
    [InlineData(@"\u202e", @"\u202E")]
    [InlineData(@"\u2028", @"\u2028")]
    [InlineData("\u200b", @"\u200B")]
    [InlineData("\u00a0", @"\u00A0")]
    [InlineData(@"\ufeff", @"\uFEFF")]
    [InlineData(@"\uDB40\uDC67", @"\uDB40\uDC67")]
    [InlineData(@"\uD83D", @"\uD83D")]
    [InlineData(@"\uD83D\uDE00", "\U0001F600")]
    [InlineData("\u0645\u200c\u062e", "\u0645\u200c\u062e")]
    [InlineData(@"\x41\\\"" // é", @"A\\\"" // é")]
    public void AStringLiteral_ShowsEachCharacter(string written, string formatted)
    {
        string Module(string text) => $"module M\n\nconst Text: String = \"{text}\"\n";
        Assert.Equal(Module(formatted), Fmt(Module(written)));
        Assert.Equal(Module(formatted), Fmt(Module(formatted)));
    }

    /// <summary>An index before the last name of a `with` path is part of the path.</summary>
    [Fact]
    public void AnIndexInsideAWithPath_RoundTrips()
    {
        const string src = """
            module M

            pure Set(k: Box, i: Integer): Box {
              return k with { Kept.Lines[i].Qty: 5 }
            }

            """;
        Assert.Equal(src, Fmt(src));
    }

    [Fact]
    public void ExampleType_RoundTrips()
    {
        // #700: a spelled example type is kept, and a bare example stays bare.
        const string src = """
            module M

            shape Box<T> {
              Payload: T

              example One: Box<Map<String, Integer>> {
                Payload: Map<String, Integer> { "a": 1 }
              }
            }

            shape Point {
              X: Integer

              example Origin: Point {
                X: 0
              }

              example Unit {
                X: 1
              }
            }

            """;
        Assert.Equal(src, Fmt(src));
        Assert.Equal(src, Fmt(src.Replace("example One: Box<Map<String, Integer>>", "example One :Box< Map<String,Integer> >", StringComparison.Ordinal)));
    }

    [Fact]
    public void BareConstruction_RoundTripsWithoutAType()
    {
        // #1241, D14: `{ … }` names no type, and the format writes none.
        const string src = """
            module M

            shape Point {
              X: Integer
            }

            pure Origin(x: Integer): Point {
              return { X: x }

              verify "origin" { (0) == Point { X: 0 } }
            }

            """;
        Assert.Equal(src, Fmt(src));
        Assert.Equal(src, Fmt(src.Replace("return { X: x };", "return {X:x};", StringComparison.Ordinal)));
    }

    [Fact]
    public void Imports_AreSortedByModulePath_AndTypeListsAlphabetized()
    {
        var src = "module M\nimport B.Two { Zeta, Alpha }\nimport A.One\n";
        var output = Fmt(src);
        Assert.Equal(
            "module M\n\nimport A.One\nimport B.Two { Alpha, Zeta }\n",
            output);
    }

    [Fact]
    public void NfdIdentifiers_AreCanonicalizedToNfc()
    {
        // #579: the lexer normalizes identifier text to NFC, thus the formatter
        // converges an NFD-saved file to the canonical spelling. Compare
        // ordinal, because a culture compare makes the two forms equal.
        var src = "module M\ntype Cafe\u0301: String\n";
        Assert.False(
            src.IsNormalized(NormalizationForm.FormC),
            "The input identifier must stay decomposed. Write it with escapes. A literal accent lets "
            + "a tool normalize this file. The test then compares NFC to NFC, and proves nothing.");

        var output = Fmt(src);

        Assert.Equal("module M\n\ntype Caf\u00e9: String\n", output, StringComparer.Ordinal);
    }

    [Fact]
    public void TopLevelDeclarations_AreSeparatedByExactlyOneBlankLine()
    {
        var src = "module M\n\n\n\ntrait A { X: Integer }\n\n\n\ntrait B { Y: Integer }\n";
        var output = Fmt(src);
        Assert.Equal(
            "module M\n\ntrait A {\n  X: Integer\n}\n\ntrait B {\n  Y: Integer\n}\n",
            output);
    }

    [Fact]
    public void NoTrailingComma_StaysInlineWhenItFits()
    {
        var src = "module M\nshape S { A: Integer }\npure F(s: S): S\n{\n  return s\n\n  verify \"v\" { (S.X) is { A: 1 } }\n}\n";
        var output = Fmt(src);
        Assert.Equal(
            "module M\n\nshape S {\n  A: Integer\n}\n\npure F(s: S): S {\n  return s\n\n  verify \"v\" { (S.X) is { A: 1 } }\n}\n",
            output,
            StringComparer.Ordinal);
    }

    /// <summary>A list stays on one line when it fits. A list that holds a record puts one element on each line when it
    /// does not fit, or when a record in it is written over lines; a list of plain values wraps only after a trailing
    /// comma, which keeps any list over lines (#785).</summary>
    [Theory]
    [InlineData("[P { X: 1, Y: 2 }, P { X: 3, Y: 4 }]", "[P { X: 1, Y: 2 }, P { X: 3, Y: 4 }]")]
    [InlineData(
        "[P { X: 1000000000, Y: 2000000000 }, P { X: 3000000000, Y: 4000000000 }, P { X: 5000000000, Y: 6000000000 }]",
        "[\n    P { X: 1000000000, Y: 2000000000 },\n    P { X: 3000000000, Y: 4000000000 },\n    P { X: 5000000000, Y: 6000000000 },\n  ]")]
    [InlineData(
        "[P { X: 1, Y: 2 }, P {\n  X: 3\n  Y: 4\n}]",
        "[\n    P { X: 1, Y: 2 },\n    P {\n      X: 3\n      Y: 4\n    },\n  ]")]
    [InlineData("[P {\n  X: 3\n  Y: 4\n}]", "[P {\n    X: 3\n    Y: 4\n  }]")]
    [InlineData("[P { X: 1, Y: 2 }, ]", "[\n    P { X: 1, Y: 2 },\n  ]")]
    [InlineData("[1, 2, ]", "[\n    1,\n    2,\n  ]")]
    [InlineData("[1,\n  2]", "[1, 2]")]
    [InlineData(
        "[1000000000, 2000000000, 3000000000, 4000000000, 5000000000, 6000000000, 7000000000, 8000000000, 9000000000]",
        "[1000000000, 2000000000, 3000000000, 4000000000, 5000000000, 6000000000, 7000000000, 8000000000, 9000000000]")]
    public void AListOfRecords_PutsOneElementOnEachLine_WhenItDoesNotFit(string written, string formatted)
    {
        const string head = "module M\n\nshape P {\n  X: Integer\n  Y: Integer\n}\n\npure F(): List<P> {\n  return ";
        var expected = head + formatted + "\n}\n";

        Assert.Equal(expected, Fmt(head + written + "\n}\n"), StringComparer.Ordinal);
        Assert.Equal(expected, Fmt(expected), StringComparer.Ordinal);
    }

    [Fact]
    public void OperatorPrecedence_ParenthesesArePreserved()
    {
        var src = "module M\npure F(a: Decimal, b: Decimal): Decimal { return a * (1.0 - b) }\n";
        var output = Fmt(src);
        Assert.Equal(
            "module M\n\npure F(a: Decimal, b: Decimal): Decimal {\n  return a * (1.0 - b)\n}\n",
            output,
            StringComparer.Ordinal);
    }

    [Fact]
    public void OperatorPrecedence_RedundantParensAreDropped()
    {
        var src = "module M\npure F(a: Integer, b: Integer): Integer { return (a + b) + 1 }\n";
        var output = Fmt(src);
        Assert.Equal(
            "module M\n\npure F(a: Integer, b: Integer): Integer {\n  return a + b + 1\n}\n",
            output,
            StringComparer.Ordinal);
    }

    [Fact]
    public void LeadingComment_SticksToTheDeclaration()
    {
        var src = "module M\n\n// note\ntrait A { X: Integer }\n";
        var output = Fmt(src);
        Assert.Equal("module M\n\n// note\ntrait A {\n  X: Integer\n}\n", output, StringComparer.Ordinal);
    }

    [Fact]
    public void TrailingComment_StaysOnTheSameLine()
    {
        var src = "module M\nshape S {\n  A: Integer  // the field\n}\n";
        var output = Fmt(src);
        Assert.Equal("module M\n\nshape S {\n  A: Integer  // the field\n}\n", output, StringComparer.Ordinal);
    }

    [Fact]
    public void StandaloneCommentBlock_IsPreservedBetweenBlankLines()
    {
        var src = "module M\n\n// ---\n// section\n// ---\n\ntrait A { X: Integer }\n";
        var output = Fmt(src);
        Assert.Equal(
            "module M\n\n// ---\n// section\n// ---\n\ntrait A {\n  X: Integer\n}\n",
            output,
            StringComparer.Ordinal);
    }

    [Fact]
    public void IndentStyle_Tab_IsHonored()
    {
        var src = "module M\ntrait A { X: Integer }\n";
        var output = Fmt(src, IndentStyle.Tab);
        Assert.Equal("module M\n\ntrait A {\n\tX: Integer\n}\n", output, StringComparer.Ordinal);
    }

    [Fact]
    public void IndentStyle_Spaces4_IsHonored()
    {
        var src = "module M\ntrait A { X: Integer }\n";
        var output = Fmt(src, IndentStyle.Spaces4);
        Assert.Equal("module M\n\ntrait A {\n    X: Integer\n}\n", output, StringComparer.Ordinal);
    }

    [Fact]
    public void Output_AlwaysEndsWithExactlyOneTrailingNewline()
    {
        var output = Fmt("module M\ntrait A { X: Integer }\n\n\n");
        Assert.Equal("module M\n\ntrait A {\n  X: Integer\n}\n", output, StringComparer.Ordinal);
    }

    [Fact]
    public void EmptyBlock_RendersWithOneSpace()
    {
        Assert.Equal("module M\n\nshape S { }\n", Fmt("module M\nshape S { }\n"), StringComparer.Ordinal);
    }

    [Fact]
    public void ComparisonPatternInTable_RendersWithoutWildcardPlaceholder()
    {
        var src = "module M\npure F(x: Integer): Integer {\n  return match (x, x) {\n    (>= 10, _) => 1\n    (_, _) => 0\n  }\n}\n";
        var output = Fmt(src);
        Assert.Equal(
            "module M\n\npure F(x: Integer): Integer {\n  return match (x, x) {\n    (>= 10, _) => 1\n    (_, _) => 0\n  }\n}\n",
            output,
            StringComparer.Ordinal);
    }

    [Fact]
    public void ComparisonPatternInAnExpectedItem_RendersWithoutWildcardPlaceholder()
    {
        var src = "module M\n\npure F(x: Integer): Row {\n  return Row { Items: [x] }\n\n  verify \"row\" { (9) is { Items: [Item { Price: >= 10 }] } }\n}\n";
        Assert.Equal(src, Fmt(src), StringComparer.Ordinal);
    }

    [Fact]
    public void ComparisonPatternInMatch_RendersWithoutWildcardPlaceholder()
    {
        // #289: match arms admit the same comparison-predicate patterns as
        // table rows; the synthetic `_` placeholder must not leak into output.
        var src = "module M\npure F(x: Integer): Integer {\n  return match x {\n    >= 10 => 1\n    _ => 0\n  }\n}\n";
        var output = Fmt(src);
        Assert.Equal(
            "module M\n\npure F(x: Integer): Integer {\n  return match x {\n    >= 10 => 1\n    _ => 0\n  }\n}\n",
            output,
            StringComparer.Ordinal);
    }

    [Fact]
    public void ParseError_BailsWithDiagnostic_NoOutput()
    {
        var result = Formatter.Format("module M\ntrait {{{ broken");

        Assert.Null(result.Output);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.UnexpectedToken, error.Code);
        Assert.Equal(2, error.Location.Line);
        Assert.True(error.Location.Column > 0);
    }

    [Fact]
    public void Format_IsIdempotent_OnAReflowedSnippet()
    {
        var src = "module M\n\n\nimport Z\nimport A\n// c\npure F(aaaaaaaaaa: Integer, bbbbbbbbbb: Integer, cccccccccc: Integer, dddddddddd: Integer): Integer { return aaaaaaaaaa }\n";
        var once = Fmt(src);
        var twice = Fmt(once);
        Assert.Equal(once, twice);
        Assert.Equal(
            "module M\n\nimport A\nimport Z\n\n// c\n"
            + "pure F(\n  aaaaaaaaaa: Integer,\n  bbbbbbbbbb: Integer,\n  cccccccccc: Integer,\n  dddddddddd: Integer\n): Integer {\n"
            + "  return aaaaaaaaaa\n}\n",
            once,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Format_PreservesCrlf_WhenInputUsesCrlf()
    {
        var output = Fmt("module M\r\ntrait A { X: Integer }\r\n");
        Assert.Equal("module M\r\n\r\ntrait A {\r\n  X: Integer\r\n}\r\n", output, StringComparer.Ordinal);
    }

    [Fact]
    public void Format_PreservesLf_WhenInputUsesLf()
    {
        var output = Fmt("module M\ntrait A { X: Integer }\n");
        Assert.Equal("module M\n\ntrait A {\n  X: Integer\n}\n", output, StringComparer.Ordinal);
    }

    [Fact]
    public void DecoratedDivision_ScaleTarget_IsFormatted()
    {
        var output = Fmt("module M\npure Ratio(a: Integer, b: Integer): Decimal\n{ return a / b rounded HalfUp to 2 }\n");
        Assert.Equal(
            "module M\n\npure Ratio(a: Integer, b: Integer): Decimal {\n  return a / b rounded HalfUp to 2\n}\n",
            output,
            StringComparer.Ordinal);
    }

    [Fact]
    public void DecoratedDivision_IncrementTarget_IsFormatted()
    {
        var output = Fmt("module M\npure Price(raw: Decimal): Decimal\n{ return raw rounded HalfUp by 0.05 }\n");
        Assert.Equal(
            "module M\n\npure Price(raw: Decimal): Decimal {\n  return raw rounded HalfUp by 0.05\n}\n",
            output,
            StringComparer.Ordinal);
    }

    [Fact]
    public void EmptyList_IsFormatted()
    {
        var output = Fmt("module M\npure Empty(): List<Integer>\n{ return [] }\n");
        Assert.Equal(
            "module M\n\npure Empty(): List<Integer> {\n  return []\n}\n",
            output,
            StringComparer.Ordinal);
    }

    // #370: the projection header round-trips its `rejects` contract, and a
    // total projection gains no phantom clause.
    [Fact]
    public void ProjectionRejectsContract_RoundTripsInTheHeader()
    {
        var output = Fmt(
            "module M\nprojection L handles E rejects Err { init { X: 0 }\nwhen A(e) { return state } }\n");
        Assert.Equal(
            "module M\n\nprojection L handles E rejects Err {\n  init { X: 0 }\n\n"
            + "  when A(e) {\n    return state\n  }\n}\n",
            output,
            StringComparer.Ordinal);
    }

    [Fact]
    public void TotalProjection_HeaderCarriesNoRejectsClause()
    {
        var output = Fmt(
            "module M\nprojection L handles E { init { X: 0 }\nwhen A(e) { return state } }\n");
        Assert.Equal(
            "module M\n\nprojection L handles E {\n  init { X: 0 }\n\n"
            + "  when A(e) {\n    return state\n  }\n}\n",
            output,
            StringComparer.Ordinal);
    }
}
