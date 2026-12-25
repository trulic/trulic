using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The edges of the two field-name rules (#1353): what is NOT a repeat, and
/// the words of each refusal.
/// </summary>
public class FieldNameAnalyzerTests
{
    private const string Types = """
        module Test.Names

        shape Inner {
          A: Integer
          B: Integer
        }

        shape Item {
          Qty: Integer
          In: Inner
          Lines: List<Inner>
        }

        """;

    private static List<Diagnostic> FieldDiagnostics(string declarations) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(Types + declarations)]).Diagnostics
            .Where(d => d.Code is DiagnosticCodes.DuplicateFieldName or DiagnosticCodes.InvalidFieldAccess)
            .ToList();

    private static string Copy(string update) => $$"""
        pure F(i: Item): Item {
          return i with { {{update}} }
        }
        """;

    /// <summary>§5.6: two deep paths that share a prefix set two fields.
    /// Two indexes written differently name two elements, even where they are
    /// equal at run time, and so do two the rule does not read node by node
    /// (an <c>if</c>).</summary>
    [Theory]
    [InlineData("In.A: 1, In.B: 2")]
    [InlineData("Lines[0].A: 1, Lines[1].A: 2")]
    [InlineData("Lines[0].A: 1, Lines[0].B: 2")]
    [InlineData("Qty: 1, In.A: 2")]
    [InlineData("Lines[0]: Inner { A: 1, B: 2 }, Lines[1].A: 2")]
    [InlineData("Lines[0]: Inner { A: 1, B: 2 }, Lines[1]: Inner { A: 1, B: 2 }")]
    [InlineData("Lines[i.Qty].A: 1, Lines[i.Qty + 0].A: 2")]
    [InlineData("Lines[i.Qty > 0 ? 0 : 1].A: 1, Lines[i.Qty > 0 ? 1 : 0].A: 2")]
    public void PathsThatSetDifferentFields_AreNoRepeat(string update)
    {
        Assert.Empty(FieldDiagnostics(Copy(update)));
    }

    [Theory]
    [InlineData("Qty: 1, Qty: 2", "This `with` sets 'Qty' twice; the first is at line 14, column 19.", "set 'Qty' once")]
    [InlineData("In.A: 1, In.A: 2", "This `with` sets 'In.A' twice; the first is at line 14, column 19.", "set 'In.A' once")]
    [InlineData("Lines[0].A: 1, Lines[0].A: 2", "This `with` sets 'Lines[0].A' twice; the first is at line 14, column 19.", "set 'Lines[0].A' once")]
    [InlineData("Lines[i.Qty + 0].A: 1, Lines[i.Qty + 0].A: 2", "This `with` sets 'Lines[i.Qty + 0].A' twice; the first is at line 14, column 19.", "set 'Lines[i.Qty + 0].A' once")]
    [InlineData("In: i.In, In.A: 2", "This `with` sets 'In' twice, whole and through 'In.A'; the first is at line 14, column 19.", "set 'In' whole once, or set only its fields")]
    [InlineData("In.A: 2, In: i.In", "This `with` sets 'In' twice, whole and through 'In.A'; the first is at line 14, column 19.", "set 'In' whole once, or set only its fields")]
    [InlineData("Lines: [], Lines[0]: Inner { A: 1, B: 2 }", "This `with` sets 'Lines' twice, whole and through 'Lines[0]'; the first is at line 14, column 19.", "set 'Lines' whole once, or set only its fields")]
    [InlineData("Lines[0]: Inner { A: 1, B: 2 }, Lines: []", "This `with` sets 'Lines' twice, whole and through 'Lines[0]'; the first is at line 14, column 19.", "set 'Lines' whole once, or set only its fields")]
    [InlineData("Lines[0]: Inner { A: 1, B: 2 }, Lines[0].A: 2", "This `with` sets 'Lines[0]' twice, whole and through 'Lines[0].A'; the first is at line 14, column 19.", "set 'Lines[0]' whole once, or set only its fields")]
    public void APathSetTwice_IsRefusedAtTheSecond(string update, string message, string help)
    {
        var diagnostic = Assert.Single(FieldDiagnostics(Copy(update)));

        Assert.Equal(DiagnosticCodes.DuplicateFieldName, diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(help, diagnostic.Help);
        Assert.Equal(14, diagnostic.Location.Line);
        Assert.True(diagnostic.Location.Column > 19);
    }

    [Theory]
    [InlineData("Qyt: 1", "Field 'Qyt' does not exist on 'Item'.", "did you mean `Qty`? 'Item' declares `Qty`, `In`, `Lines`")]
    [InlineData("In.Zed: 1", "Field 'Zed' does not exist on 'Inner'.", "'Inner' declares `A`, `B`")]
    [InlineData("Lines[0].Zed: 1", "Field 'Zed' does not exist on 'Inner'.", "'Inner' declares `A`, `B`")]
    public void AnUnknownSegment_NamesTheRecordAndItsFields(string update, string message, string help)
    {
        var diagnostic = Assert.Single(FieldDiagnostics(Copy(update)));

        Assert.Equal(DiagnosticCodes.InvalidFieldAccess, diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(help, diagnostic.Help);
    }

    /// <summary>§5.6: a list that builds its record sets each field whole, so
    /// a path there is refused once, at the path, even where it also runs
    /// through a field the list sets whole.</summary>
    [Theory]
    [InlineData("shape Box {\n  I: Item\n\n  example Ex {\n    I.Qty: 1\n  }\n}",
        "Example 'Ex' sets 'I.Qty', a path; it builds the record, so it sets each field whole.",
        "write 'I: { Qty: … }' (the short form sets 'I' whole); only a `with` sets a field through a path", 17, 5)]
    [InlineData("pure G(): Item {\n  return Item { Qty: 1, In: Inner { A: 1, B: 2 }, In.A: 3, Lines: [] }\n}",
        "This construction sets 'In.A', a path; it builds the record, so it sets each field whole.",
        "write 'In: { A: … }' (the short form sets 'In' whole); only a `with` sets a field through a path", 14, 51)]
    [InlineData("shape Box {\n  N: Integer\n  In: Inner\n\n  transitions {\n    init { N: 0, In.O.A: 1 }\n  }\n}",
        "The `init` of this `transitions` block sets 'In.O.A', a path; it builds the record, so it sets each field whole.",
        "write 'In: { O: { A: … } }' (the short form sets 'In' whole); only a `with` sets a field through a path", 18, 18)]
    [InlineData("tag Level {\n  N: Integer\n}\n@Level(N.X: 1)\nshape Box {\n  N: Integer\n}",
        "The tag '@Level' sets 'N.X', a path; it builds the record, so it sets each field whole.",
        "a tag argument names one of the tag's fields; write 'N: …'", 16, 8)]
    public void APathInAListThatBuilds_IsRefusedAtThePath(
        string declarations, string message, string help, int line, int column)
    {
        var diagnostic = Assert.Single(FieldDiagnostics(declarations));

        Assert.Equal(DiagnosticCodes.InvalidFieldAccess, diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(help, diagnostic.Help);
        Assert.Equal((line, column), (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    private static List<string> Errors(string declarations) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(Types + declarations)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal))
            .OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column).ThenBy(d => d.Code, StringComparer.Ordinal)
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}) {d.Message}")
            .ToList();

    /// <summary>A path whose head names no field is the unknown name it is,
    /// once: the list's own rule names it, with its "did you mean", and no
    /// path error stands beside it. `self.` keeps its own help.</summary>
    [Theory]
    [InlineData("pure G(): Item {\n  return Item { Qty: 1, In: Inner { A: 1, B: 2 }, Lines: [], Inn.A: 3 }\n}",
        "TRULIC2010 (14,62) Field 'Inn' does not exist on 'Item'.")]
    [InlineData("shape Box {\n  N: Integer\n\n  example Ex {\n    N: 1\n    Zz.A: 1\n  }\n}",
        "TRULIC2010 (18,5) Example 'Ex' assigns unknown field 'Zz' on shape 'Box'")]
    [InlineData("shape Box {\n  N: Integer\n\n  transitions {\n    init { N: 0, Zz.A: 1 }\n  }\n}",
        "TRULIC2010 (17,18) `init` of the `transitions` block of shape 'Box' sets 'Zz', which is not a field of 'Box'")]
    [InlineData("tag Level {\n  N: Integer\n}\n@Level(N: 1, M.X: 1)\nshape Box {\n  N: Integer\n}",
        "TRULIC2010 (16,14) Field 'M' does not exist on '@Level'.")]
    public void APathWithAnUnknownName_IsThatUnknownName_Once(string declarations, string error)
    {
        Assert.Equal([error], Errors(declarations));
    }

    [Fact]
    public void SelfInAConstruction_KeepsItsHelp()
    {
        var diagnostic = Assert.Single(FieldDiagnostics(
            "pure G(): Item {\n  return Item { self.Qty: 1, In: Inner { A: 1, B: 2 }, Lines: [] }\n}"));

        Assert.Equal("Field 'self' does not exist on 'Item'.", diagnostic.Message);
        Assert.Equal("a list of fields names the field itself: write `Qty: …` without `self.`", diagnostic.Help);
    }

    /// <summary>Bare braces that build no record are TRULIC2157's: a dotted
    /// key at a <c>Map</c> slot asks for the map's type before the brace, not
    /// for a field set whole.</summary>
    [Fact]
    public void BareBracesAtAMapSlot_AreNoRecordBuild()
    {
        Assert.Equal(
            ["TRULIC2157 (14,10) `{ … }` builds a shape or an entity, and this slot is `Map<String, Decimal>`: write the type before the brace, `Name { … }`"],
            Errors("pure Spend(): Map<String, Decimal> {\n  return { Region.North: 1.0 }\n}"));
    }

    /// <summary>A known head with a tail the field does not declare is the
    /// path's error in every list that builds: the remedy is to set the head
    /// whole, whatever the tail names.</summary>
    [Theory]
    [InlineData("pure G(): Item {\n  return Item { Qty: 1, In.Zz: 1, Lines: [] }\n}",
        "TRULIC2010 (14,25) This construction sets 'In.Zz', a path; it builds the record, so it sets each field whole.")]
    [InlineData("shape Box {\n  I: Item\n\n  example Ex {\n    I.Zz: 1\n  }\n}",
        "TRULIC2010 (17,5) Example 'Ex' sets 'I.Zz', a path; it builds the record, so it sets each field whole.")]
    public void AKnownHeadWithAnUnknownTail_IsThePathError(string declarations, string error)
    {
        Assert.Equal([error], Errors(declarations));
    }

    private const string Payloads = "union Status {\n  Held(H: Inner)\n  Pair(H: Inner, N: Integer)\n  Done\n}\n"
        + "error E {\n  Bad(In: Inner, Code: Integer)\n}\n";

    /// <summary>A variant's and an error's payload builds its case too: a
    /// path there is one TRULIC2010, and its head counts as written, so only
    /// a field the payload truly leaves out is missing. An unknown head is the
    /// payload's unknown field, and a field set whole and through a path is
    /// the path's one error.</summary>
    [Theory]
    [InlineData("pure Make(): Status {\n  return Status.Held { H.A: 1 }\n}",
        new[] { "TRULIC2010 (22,24) This construction sets 'H.A', a path; it builds the record, so it sets each field whole." })]
    [InlineData("pure Make(): Status {\n  return Status.Pair { H.A: 1 }\n}",
        new[] { "TRULIC2070 (22,10) Variant 'Status.Pair' construction is missing field 'N'.",
            "TRULIC2010 (22,24) This construction sets 'H.A', a path; it builds the record, so it sets each field whole." })]
    [InlineData("pure Make(): Status {\n  return Status.Held { Hx.A: 1 }\n}",
        new[] { "TRULIC2070 (22,10) Variant 'Status.Held' construction is missing field 'H'.",
            "TRULIC2070 (22,24) Variant 'Status.Held' has no field 'Hx'. Declared fields: H." })]
    [InlineData("pure Make(): Status {\n  return Status.Held { H.Zz: 1 }\n}",
        new[] { "TRULIC2010 (22,24) This construction sets 'H.Zz', a path; it builds the record, so it sets each field whole." })]
    [InlineData("pure Make(): Status {\n  return Status.Held { H: Inner { A: 1, B: 2 }, H.A: 1 }\n}",
        new[] { "TRULIC2010 (22,49) This construction sets 'H.A', a path; it builds the record, so it sets each field whole." })]
    [InlineData("pure Check(n: Integer): Integer\n  rejects E\n{\n  if (n < 0) {\n    reject E.Bad { In.A: 1, Code: 1 }\n  }\n  return n\n}",
        new[] { "TRULIC2010 (25,20) This construction sets 'In.A', a path; it builds the record, so it sets each field whole." })]
    [InlineData("shape M {\n  S: Status\n\n  transitions on S {\n    Go: Done => Held { H.A: 1 }\n  }\n}",
        new[] { "TRULIC2010 (25,24) This construction sets 'H.A', a path; it builds the record, so it sets each field whole." })]
    public void APathInAPayload_IsOneError(string declarations, string[] errors)
    {
        Assert.Equal(errors, Errors(Payloads + declarations));
    }

    [Theory]
    [InlineData("Bad { Code: 1 }", "TRULIC2070 Variant 'E.Bad' construction is missing field 'In'.")]
    [InlineData("Bad { }", "TRULIC2070 Variant 'E.Bad' construction is missing field 'In'.",
        "TRULIC2070 Variant 'E.Bad' construction is missing field 'Code'.")]
    [InlineData("Bad { In: Inner { A: 1, B: 2 }, Code: 1, Zz: 1 }",
        "TRULIC2070 Variant 'E.Bad' has no field 'Zz'. Declared fields: In, Code.")]
    [InlineData("Bad { In.A: 1, Code: 1 }",
        "TRULIC2010 This construction sets 'In.A', a path; it builds the record, so it sets each field whole.")]
    [InlineData("Late { Code: 1 }", "TRULIC2070 Variant 'E.Late' has no field 'Code'. It declares no fields.")]
    public void TheRejectionOfACheck_BuildsItsPayloadAsARejectDoes(string rejection, params string[] errors)
    {
        string[] places =
        [
            "pure Check(n: Integer): Integer\n  rejects E\n{\n  if (n < 0) { reject E.$ }\n  return n\n}",
            "pure Check(n: Integer): Integer\n  rejects E\n  check n >= 0 rejects E.$\n{\n  return n\n}",
            "type Level: Integer\n  check value >= 0 rejects E.$",
            "shape Level {\n  N: Integer\n  check N >= 0 rejects E.$\n}",
        ];
        foreach (var place in places)
            Assert.Equal(
                errors,
                Errors("error E {\n  Late\n  Bad(In: Inner, Code: Integer)\n}\n" + place.Replace("$", rejection, StringComparison.Ordinal))
                    .Select(error => error[..11] + error[(error.IndexOf(')') + 2)..]));
    }

    /// <summary>A payload in a pattern destructures and builds nothing, so a
    /// path there is no build's TRULIC2010: it reads the field at its end
    /// (#1414, §4.7.6), and the pattern compiles.</summary>
    [Fact]
    public void APayloadInAPattern_IsNoBuild()
    {
        Assert.Empty(
            Errors(Payloads + "shape Wrap {\n  S: Status\n}\n"
                + "pure One(w: Wrap): Boolean {\n  return match w {\n    Wrap { S: Status.Held { H.A: 1 } } => true\n    _ => false\n  }\n}"));
    }

    /// <summary>The value of a payload path is typed at the field at its
    /// end, as in a record build: `{ A: 1, B: 2 }` is an `Inner`, so the path
    /// is the one error.</summary>
    [Fact]
    public void APayloadPathsValue_IsTypedAtItsLeaf()
    {
        Assert.Equal(
            ["TRULIC2010 (18,24) This construction sets 'I.In', a path; it builds the record, so it sets each field whole."],
            Errors("union Status {\n  Held(I: Item)\n  Done\n}\npure Make(): Status {\n  return Status.Held { I.In: { A: 1, B: 2 } }\n}"));
    }

    /// <summary>The short form sets a record whole; a head of another type
    /// is set whole with a value of its type.</summary>
    [Theory]
    [InlineData("union Status {\n  Done\n  Open\n}\nshape Box {\n  N: Integer\n  St: Status\n}\npure G(): Box {\n  return Box { N.X: 1, St.Done: 1 }\n}",
        new[] { "set 'N' whole: write 'N: …'", "set 'St' whole: write 'St: …'" })]
    [InlineData("shape Box {\n  N: Integer\n\n  example Ex {\n    N.X: 1\n  }\n}",
        new[] { "set 'N' whole: write 'N: …'" })]
    public void APathWhoseHeadIsNoRecord_AsksForTheWholeValue(string declarations, string[] helps)
    {
        Assert.Equal(helps, FieldDiagnostics(declarations).Select(d => d.Help));
    }

    /// <summary>One path written twice is the path's error at each, not a
    /// repeat besides.</summary>
    [Fact]
    public void APathWrittenTwiceInABuild_IsThePathErrorAtEach()
    {
        Assert.Equal(
            [
                "TRULIC2010 (14,25) This construction sets 'In.A', a path; it builds the record, so it sets each field whole.",
                "TRULIC2010 (14,34) This construction sets 'In.A', a path; it builds the record, so it sets each field whole.",
            ],
            Errors("pure G(): Item {\n  return Item { Qty: 1, In.A: 1, In.A: 2, Lines: [] }\n}"));
    }

    /// <summary>A path's value fills the field at the end of the path, so a
    /// value that fits it adds no error to the path's own.</summary>
    [Theory]
    [InlineData("shape Box {\n  I: Item\n\n  example Ex {\n    I.In: { A: 1, B: 2 }\n  }\n}",
        "TRULIC2010 (17,5) Example 'Ex' sets 'I.In', a path; it builds the record, so it sets each field whole.")]
    [InlineData("shape Box {\n  I: Item\n}\npure G(): Box {\n  return Box { I.In: { A: 1, B: 2 } }\n}",
        "TRULIC2010 (17,16) This construction sets 'I.In', a path; it builds the record, so it sets each field whole.")]
    [InlineData("shape Point {\n  X: Integer\n}\nshape Outer {\n  O: Point\n  B: Integer\n}\nshape Box {\n  N: Integer\n  In: Outer\n\n  transitions {\n    init { N: 0, In.O: { X: 1 } }\n  }\n}",
        "TRULIC2010 (25,18) The `init` of this `transitions` block sets 'In.O', a path; it builds the record, so it sets each field whole.")]
    public void APathsValue_FillsTheFieldAtItsEnd(string declarations, string error)
    {
        Assert.Equal([error], Errors(declarations));
    }

    /// <summary>A pattern and an expectation read their names, so a path
    /// there is no path a build sets.</summary>
    [Fact]
    public void APathInAPatternOrAnExpectation_IsNotABuild()
    {
        Assert.Empty(FieldDiagnostics("""
            error E {
              Bad(In: Inner)
            }
            pure G(n: Integer): Item
              rejects E
            {
              if (n < 0) {
                reject E.Bad { In: Inner { A: 1, B: 2 } }
              }
              return match Item { Qty: n, In: Inner { A: 1, B: 2 }, Lines: [] } {
                Item { In.A: 1 } => Item { Qty: n, In: Inner { A: 1, B: 2 }, Lines: [] }
                _ => Item { Qty: 0, In: Inner { A: 1, B: 2 }, Lines: [] }
              }

              verify "v" {
                (1) is { In.A: 1 }
                (-1) rejects E.Bad { In.A: 1 }
              }
            }
            """));
    }

    /// <summary>An `is { … }` states one condition per field: two chains on
    /// one field are refused with the conjunction that joins them.</summary>
    [Fact]
    public void TwoChainsOnOneField_AreJoinedWithAnd()
    {
        var diagnostic = Assert.Single(FieldDiagnostics("""
            pure G(n: Integer): Item
            {
              return Item { Qty: n, In: Inner { A: 1, B: 2 }, Lines: [] }

              verify "v" { (1) is { Qty: > 0, Qty: < 5 } }
            }
            """));

        Assert.Equal(DiagnosticCodes.DuplicateFieldName, diagnostic.Code);
        Assert.StartsWith("This `is { … }` names 'Qty' twice", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal("state one condition for 'Qty': join the two with `&&`, as in `Qty: > 0 && < 10`", diagnostic.Help);
    }

    /// <summary>A nested block names the fields its dotted items would.</summary>
    [Theory]
    [InlineData("In: { A: 1, A: 1 }")]
    [InlineData("In: { A: 1 }, In.A: 1")]
    [InlineData("In.A: > 0, In: { B: 2, A: < 5 }")]
    public void AFieldNamedInANestedBlockAndAgain_IsRefusedAtTheSecond(string items)
    {
        var row = $"  verify \"v\" {{ (1) is {{ {items} }} }}";
        var diagnostic = Assert.Single(FieldDiagnostics($$"""
            pure G(n: Integer): Item
            {
              return Item { Qty: n, In: Inner { A: 1, B: 2 }, Lines: [] }

            {{row}}
            }
            """));

        Assert.Equal(DiagnosticCodes.DuplicateFieldName, diagnostic.Code);
        Assert.StartsWith("This `is { … }` names 'In.A' twice", diagnostic.Message, StringComparison.Ordinal);
        var second = items.StartsWith("In: { A: 1 }", StringComparison.Ordinal)
            ? row.LastIndexOf("In.A", StringComparison.Ordinal)
            : row.LastIndexOf("A:", StringComparison.Ordinal);
        Assert.Equal(second + 1, diagnostic.Location.Column);
    }

    /// <summary>An `is { … }` reads its path: a list's own member is no
    /// field, and no field is missing (#1358's note).</summary>
    [Theory]
    [InlineData("Lines.Length: 0")]
    public void AnExpectationThatReadsAMemberNoRecordDeclares_IsNoUnknownField(string item)
    {
        Assert.Empty(FieldDiagnostics($$"""
            pure G(n: Integer): Item
            {
              return Item { Qty: n, In: Inner { A: 1, B: 2 }, Lines: [] }

              verify "v" { (1) is { {{item}} } }
            }
            """));
    }

    /// <summary>A shape has no implicit <c>Text</c> (#1353): its rendering is
    /// never what a row means, so <c>Text</c> is a field it declares or an
    /// unknown field.</summary>
    [Theory]
    [InlineData("In.Text: \"x\"", "Inner")]
    [InlineData("Text: \"x\"", "Item")]
    public void TextOffAShape_IsAnUnknownField(string item, string owner)
    {
        var diagnostic = Assert.Single(FieldDiagnostics($$"""
            pure G(n: Integer): Item
            {
              return Item { Qty: n, In: Inner { A: 1, B: 2 }, Lines: [] }

              verify "v" { (1) is { {{item}} } }
            }
            """));

        Assert.Equal(DiagnosticCodes.InvalidFieldAccess, diagnostic.Code);
        Assert.Equal($"Field 'Text' does not exist on '{owner}'.", diagnostic.Message);
    }

    [Fact]
    public void TextOffATrait_IsAnUnknownField()
    {
        var diagnostic = Assert.Single(FieldDiagnostics("""
            trait Named {
              Name: String
            }
            shape Person : Named {
              Name: String
            }
            pure Anyone(): Named
            {
              return Person { Name: "a" }

              verify "v" { () is { Text: "x" } }
            }
            """));

        Assert.Equal(DiagnosticCodes.InvalidFieldAccess, diagnostic.Code);
        Assert.Equal("Field 'Text' does not exist on 'Named'.", diagnostic.Message);
    }

    /// <summary>A path that steps into a built-in value: an <c>is { … }</c>
    /// reads only a member the binder types there, and a <c>with</c> sets
    /// nothing there. A list behind an alias indexes as the list does.</summary>
    [Theory]
    [InlineData("pure G(n: Integer): Item\n{\n  return Item { Qty: n, In: Inner { A: 1, B: 2 }, Lines: [] }\n\n  verify \"v\" { (1) is { Lines.Lenght: 0 } }\n}",
        "'List<Inner>' has no member 'Lenght'.", "did you mean `Length`?")]
    [InlineData("pure G(i: Item): Item {\n  return i with { Lines.Length: 0 }\n}",
        "'List<Inner>' has no field 'Length' to set.", "a built-in value has no fields: set it whole, `Lines: …`")]
    [InlineData("type Rows: List<Inner>\nshape Held {\n  Rows: Rows\n}\npure G(h: Held): Held {\n  return h with { Rows[0].Zed: 1 }\n}",
        "Field 'Zed' does not exist on 'Inner'.", "'Inner' declares `A`, `B`")]
    public void APathIntoABuiltInValue_ReadsOnlyItsMembers(string declarations, string message, string help)
    {
        var diagnostic = Assert.Single(FieldDiagnostics(declarations));

        Assert.Equal(DiagnosticCodes.InvalidFieldAccess, diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(help, diagnostic.Help);
    }

    /// <summary>A whole union or enum value has no member: a case's field is
    /// read off the case, as in a body (TRULIC2123), so an <c>is { … }</c>
    /// that reads it off the whole value is refused before the host refuses
    /// it.</summary>
    [Theory]
    [InlineData("union Pick {\n  One(Who: String)\n  Two\n}\npure G(): Pick\n{\n  return Pick.One(\"ab\")\n\n  verify \"v\" { () is { Who: \"ab\" } }\n}",
        "'Pick' has no member 'Who'.", "`Who` belongs to the case `One`, not to every 'Pick': compare the value whole, `== Pick.One(…)`")]
    [InlineData("type Choice: Pick\nunion Pick {\n  One(Who: String)\n  Two\n}\npure G(): Choice\n{\n  return Pick.One(\"ab\")\n\n  verify \"v\" { () is { Who: \"ab\" } }\n}",
        "'Choice' has no member 'Who'.", "`Who` belongs to the case `One`, not to every 'Choice': compare the value whole, `== Choice.One(…)`")]
    [InlineData("enum Shade {\n  Light\n  Dark\n}\npure G(): Shade\n{\n  return Shade.Light\n\n  verify \"v\" { () is { Light: true } }\n}",
        "'Shade' has no member 'Light'.", "a 'Shade' value is one of its cases and has no member a path can read; compare it whole, or `match` on its cases")]
    public void APathOffAWholeUnionOrEnum_IsRefused(string declarations, string message, string help)
    {
        var diagnostic = Assert.Single(FieldDiagnostics(declarations));

        Assert.Equal(DiagnosticCodes.InvalidFieldAccess, diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(help, diagnostic.Help);
    }

    /// <summary><c>Text</c> reads on every value, a whole enum value too, and
    /// an alias over a union or an enum reads its base through <c>Value</c>
    /// (§3.3.1), whose own members are judged in turn.</summary>
    [Theory]
    [InlineData("enum Shade {\n  Light\n  Dark\n}\npure G(): Shade\n{\n  return Shade.Light\n\n  verify \"v\" { () is { Text: \"Light\" } }\n}")]
    [InlineData("enum Shade {\n  Light\n  Dark\n}\ntype Tone: Shade\npure G(): Tone\n{\n  return Shade.Light\n\n  verify \"v\" { () is { Value.Text: \"Light\" } }\n}")]
    [InlineData("union Pick {\n  One(Who: String)\n  Two\n}\ntype Choice: Pick\npure G(): Choice\n{\n  return Pick.One(\"ab\")\n\n  verify \"v\" { () is { Value: Pick.One(\"ab\") } }\n}")]
    public void TextOrValueOffAWholeValue_IsNoRefusal(string declarations) =>
        Assert.Empty(FieldDiagnostics(declarations));

    /// <summary>Past the <c>Value</c> hop, the base's case field is refused as
    /// it is off the base itself.</summary>
    [Fact]
    public void ACaseFieldPastAnAliasValue_IsRefused() =>
        Assert.Equal(
            "'Pick' has no member 'Who'.",
            Assert.Single(FieldDiagnostics(
                "union Pick {\n  One(Who: String)\n  Two\n}\ntype Choice: Pick\npure G(): Choice\n{\n  return Pick.One(\"ab\")\n\n  verify \"v\" { () is { Value.Who: \"ab\" } }\n}")).Message);

    /// <summary>A <c>with</c> over a built-in value itself is refused once,
    /// by the type checker.</summary>
    [Fact]
    public void AWithOverABuiltInValue_IsRefusedOnce() =>
        Assert.Single(FieldDiagnostics("pure G(s: String): String {\n  return s with { Length: 1 }\n}"));

    /// <summary>The payload a <c>rejects</c> row expects builds nothing: its
    /// repeat is named, not set.</summary>
    [Fact]
    public void ARejectsPayloadNamedTwice_IsAnExpectation()
    {
        var diagnostic = Assert.Single(FieldDiagnostics("""
            error E {
              Bad(Code: Integer, Why: String)
            }

            pure R(n: Integer): Integer
              rejects E
            {
              if (n < 0) {
                reject E.Bad { Code: 1, Why: "neg" }
              }
              return n

              verify "v" { (-1) rejects E.Bad { Code: 1, Code: 2 } }
            }
            """));

        Assert.StartsWith("This expectation names 'Code' twice", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal("name 'Code' once", diagnostic.Help);
    }

    /// <summary>
    /// Every place a tag can be written, as the property that holds it: a
    /// list of tags, or a list of fields or parameters, each of which holds
    /// tags. Each site writes one tag that sets <c>N</c> twice.
    /// </summary>
    private static readonly (string Site, string Source)[] TagSites =
    [
        ("BoundShapeDecl.Tags", "@Level(N: 1, N: 2)\nshape S1 {\n  A: Integer\n}"),
        ("BoundConstDecl.Tags", "@Level(N: 1, N: 2)\nconst C1: Integer = 1"),
        ("BoundShapeDecl.Fields", "shape S2 {\n  @Level(N: 1, N: 2)\n  A: Integer\n}"),
        ("BoundEntityDecl.Tags", "@Level(N: 1, N: 2)\nentity E1 {\n  Id: Integer\n}"),
        ("BoundEntityDecl.Fields", "entity E2 {\n  @Level(N: 1, N: 2)\n  Id: Integer\n}"),
        ("BoundVariant.Fields", "union U1 {\n  A(@Level(N: 1, N: 2) X: Integer)\n}"),
        ("BoundTraitDecl.Fields", "trait T1 {\n  @Level(N: 1, N: 2)\n  X: Integer\n}"),
        ("BoundTagDecl.Fields", "tag Other {\n  @Level(N: 1, N: 2)\n  X: Integer\n}"),
        ("BoundFunctionDecl.Parameters", "pure P1(n: @Level(N: 1, N: 2) Integer): Integer {\n  return n\n}"),
        ("BoundFunctionDecl.Tags", "@Level(N: 1, N: 2)\npure P3(n: Integer): Integer {\n  return n\n}"),
        ("BoundFunctionDecl.ReturnTags", "pure P2(n: Integer): @Level(N: 1, N: 2) Integer {\n  return n\n}"),
        ("BoundTransitionEntry.Parameters", "union St {\n  Draft\n  Done\n}\n\nshape H1 {\n  Status: St\n\n  transitions on Status {\n    Go(a: @Level(N: 1, N: 2) Integer) { Draft => Done }\n  }\n}"),
    ];

    /// <summary>The sites above are every property of the HIR tree that holds
    /// tags, found by reflection, so a new place to write a tag fails here
    /// until it has a site.</summary>
    [Fact]
    public void TagSites_AreEveryPropertyThatHoldsTags()
    {
        static bool ListOf(Type type, Type element)
        {
            var unwrapped = Nullable.GetUnderlyingType(type) ?? type;
            return unwrapped == element
                || unwrapped.IsGenericType && unwrapped.GetGenericArguments() is [var e] && e == element;
        }
        var sites = typeof(Trulic.Compiler.Hir.BoundNode).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(Trulic.Compiler.Hir.BoundNode)))
            .SelectMany(t => t.GetProperties().Select(p => (Type: t, Property: p)))
            .Where(tp => tp.Type != typeof(Trulic.Compiler.Hir.BoundField) && tp.Type != typeof(Trulic.Compiler.Hir.BoundParameter))
            .Where(tp => ListOf(tp.Property.PropertyType, typeof(Trulic.Compiler.Hir.BoundTag))
                || ListOf(tp.Property.PropertyType, typeof(Trulic.Compiler.Hir.BoundField))
                || ListOf(tp.Property.PropertyType, typeof(Trulic.Compiler.Hir.BoundParameter)))
            .Select(tp => $"{tp.Type.Name}.{tp.Property.Name}")
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(sites, TagSites.Select(s => s.Site).Order(StringComparer.Ordinal).ToList());
    }

    public static TheoryData<string> TagSiteNames() => [.. TagSites.Select(s => s.Site)];

    [Theory]
    [MemberData(nameof(TagSiteNames))]
    public void ATagSettingAFieldTwice_IsRefusedWhereverItIsWritten(string site)
    {
        var source = "tag Level {\n  N: Integer\n}\n\n" + TagSites.Single(s => s.Site == site).Source + "\n";

        var diagnostic = Assert.Single(FieldDiagnostics(source));

        Assert.Equal(DiagnosticCodes.DuplicateFieldName, diagnostic.Code);
        Assert.StartsWith("The tag '@Level' sets 'N' twice", diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>An error's payload fields are read apart from a union's.</summary>
    [Fact]
    public void ATagOnAnErrorPayloadField_IsRead()
    {
        var diagnostic = Assert.Single(FieldDiagnostics(
            "tag Level {\n  N: Integer\n}\n\nerror Er {\n  Bad(@Level(N: 1, N: 2) X: Integer)\n}\n"));

        Assert.StartsWith("The tag '@Level' sets 'N' twice", diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>A map literal's entries are keys, not field names.</summary>
    [Fact]
    public void AMapLiteral_IsNoListOfFieldNames()
    {
        Assert.Empty(FieldDiagnostics("""
            pure M(n: Integer): Map<String, Integer> {
              return Map<String, Integer> { "a": n, "a": 2 }
            }
            """));
    }

    /// <summary>#1861: the items in the braces of an expected event read the fields of its case, and name each once.</summary>
    [Theory]
    [InlineData("Ev.Moved { Its.In.Z: 1 }", "TRULIC2010@17:94 Field 'Z' does not exist on 'Inner'.")]
    [InlineData("Ev.Moved { Its.Qty: 1, Its.Qty: > 0 }", "TRULIC2036@17:106 This `Ev.Moved { … }` names 'Its.Qty' twice; the first is at line 17, column 94.")]
    [InlineData("Ev.Moved { Its.In.A: 1, Its.Qty: > 0 }", "")]
    public void APayloadItem_NamesAFieldOfTheCaseOnce(string expected, string diagnostic)
    {
        var found = FieldDiagnostics($$"""
            union Ev { Moved(Its: Item) }
            pure F(i: Item): Integer {
              emit Ev.Moved { Its: i }
              return 1
              verify "v" { (Item { Qty: 1, In: Inner { A: 1, B: 2 }, Lines: [] }) == 1 emits [{{expected}}] }
            }
            """).Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column} {d.Message}");

        Assert.Equal(diagnostic.Length == 0 ? [] : [diagnostic], found);
    }
}
