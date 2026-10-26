using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A union that lists existing types as its cases, run on the host (#1241,
/// D8, D8a, D8b): a value of a case type fills the union's slot as it is, the
/// case whose type is the value's own winning; a <c>match</c> binds,
/// matches and destructures a type case; a union mixes type cases and inline
/// cases; a container is a case, matched by its spelling; two branches of
/// two cases join at the union that lists both; and the value round-trips
/// through the tagged wire form <c>{ "case": …, "value": … }</c>.
/// </summary>
public class TypeUnionE2ETests
{
    private const string Pay = """
        shape Card {
          Number: Integer
        }

        shape Invoice {
          Total: Integer
        }

        union Pay(Card, Invoice) {
          Cash(Amount: Integer)
        }
        """;

    [Fact]
    public void ALiteralFillsItsOwnTypesCase_AndAnAliasValueItsAliasCase()
    {
        var rows = ListSlotElementGridTests.RunRows(["""
            module Test.Mail

            type Email: String

            union Mail(Email, String)

            pure Kind(m: Mail): Integer
              verify "a literal" { ("a@b") == 2 }
            {
              return match m {
                Email e => 1
                String s => 2
              };
            }

            pure FromEmail(e: Email): Integer
              verify "an email" { ("a@b") == 1 }
            {
              return Kind(e);
            }
            """], withActual: true);

        Assert.Equal(["literal: Pass", "email: Pass"], rows);
    }

    [Fact]
    public void AMatchBindsMatchesAndDestructuresTypeCases_BesideAnInlineCase()
    {
        var rows = ListSlotElementGridTests.RunRows([$$"""
            module Test.Pay

            {{Pay}}

            pure Amount(p: Pay): Integer
              verify "a card" { (Card { Number: 3 }) == 3 }
              verify "an invoice" { (Invoice { Total: 40 }) == 40 }
              verify "cash" { (Cash(5)) == 5 }
            {
              return match p {
                Card c when c.Number > 100 => 0
                Card c => c.Number
                Invoice { Total: t } => t
                Cash(amount) => amount
              };
            }

            pure Spelled(card: Card): Integer
              verify "the explicit spelling" { (Card { Number: 7 }) == 7 }
            {
              return Amount(Pay.Card(card));
            }
            """], withActual: true);

        Assert.Equal(["card: Pass", "invoice: Pass", "cash: Pass", "spelling: Pass"], rows);
    }

    [Fact]
    public void AContainerCase_IsMatchedByItsSpelling()
    {
        var rows = RunClean("""
            module Test.Amount

            union Amount(Integer, List<Integer>)

            pure Size(a: Amount): Integer
              verify "one" { (7) == 7 }
              verify "many" { ([1, 2, 3]) == 3 }
            {
              return match a {
                Integer n => n
                List<Integer> xs => xs.length
              };
            }
            """);

        Assert.Equal(["one: Pass", "many: Pass"], rows);
    }

    /// <summary>
    /// A case is read by the wrapper's tag, not by the held value's runtime
    /// type (#1241, Codex P1). A card is a <c>Totalled</c>, so a
    /// <c>Totalled</c> that is a card fills the <c>Totalled</c> case, and a
    /// card fills the <c>Card</c> case; a C# type pattern over <c>Value</c>
    /// alone would let each arm take the other's value, whichever comes
    /// first.
    /// </summary>
    [Fact]
    public void ACaseIsReadByItsTag_NotByTheHeldValuesType()
    {
        var rows = ListSlotElementGridTests.RunRows(["""
            module Test.Tagged

            trait Totalled {
              Number: Integer
            }

            shape Card : Totalled {
              Number: Integer
            }

            union Pay(Card, Totalled)

            pure CardFirst(p: Pay): Integer {
              return match p {
                Card c => 1
                Totalled t => 2
              };
            }

            pure TotalFirst(p: Pay): Integer {
              return match p {
                Totalled t => 2
                Card c => 1
              };
            }

            pure HeldAsATotal(t: Totalled): Integer
              verify "cardfirst" { (Card { Number: 3 }) == 2 }
            {
              return CardFirst(t);
            }

            pure HeldAsACard(card: Card): Integer
              verify "totalfirst" { (Card { Number: 3 }) == 1 }
            {
              return TotalFirst(card);
            }
            """], withActual: true);

        Assert.Equal(["cardfirst: Pass", "totalfirst: Pass"], rows);
    }

    /// <summary>
    /// The same for a container whose host type is covariant (#1241, review
    /// S3): a <c>List&lt;Card&gt;</c> is an <c>IReadOnlyList&lt;Totalled&gt;</c>
    /// on the host, so only the tag tells the two cases apart.
    /// </summary>
    [Fact]
    public void ACovariantContainerCase_IsReadByItsTag()
    {
        var rows = RunClean("""
            module Test.Hand

            trait Totalled {
              Number: Integer
            }

            shape Card : Totalled {
              Number: Integer
            }

            union Hand(List<Card>, List<Totalled>)

            pure Kind(h: Hand): Integer {
              return match h {
                List<Totalled> ts => 2
                List<Card> cs => 1
              };
            }

            pure OfCards(cards: List<Card>): Integer
              verify "cards" { ([Card { Number: 3 }]) == 1 }
            {
              return Kind(cards);
            }
            """);

        Assert.Equal(["cards: Pass"], rows);
    }

    private static readonly JsonSerializerOptions Unescaped =
        new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The generic unions of the cells below: a list, a map and an
    /// option over <c>T</c> beside a shape, and a nested list over <c>T</c>.</summary>
    private const string Generic = """
        shape Card {
          Number: Integer
        }

        union Loaded<T>(List<T>, Map<String, T>, Option<T>, Card)

        union Nested<T>(List<List<T>>, Card)
        """;

    /// <summary>
    /// A generic union's container case at an instantiation (#1241, D8):
    /// <c>[n, n]</c> fills the <c>List&lt;T&gt;</c> case of a
    /// <c>Loaded&lt;Integer&gt;</c>, and the arm <c>List&lt;Integer&gt; xs</c>
    /// matches it; the same for a map, an option and a nested list. The
    /// matches name every case and need no <c>_</c>, and nothing is reported.
    /// </summary>
    [Fact]
    public void AGenericUnionsContainerCases_AreFilledAndMatched_AtTheirInstantiation()
    {
        var rows = RunClean($$"""
            module Test.Generic

            {{Generic}}

            pure Size(l: Loaded<Integer>): Integer {
              return match l {
                List<Integer> xs => xs.length
                Map<String, Integer> m => 10
                Option<Integer> o => 20
                Card c => c.Number
              };
            }

            pure OfList(n: Integer): Integer
              verify "list" { (3) == 2 }
            {
              return Size([n, n]);
            }

            pure OfMap(n: Integer): Integer
              verify "map" { (3) == 10 }
            {
              return Size(Map { "a": n });
            }

            pure OfOption(n: Integer): Integer
              verify "option" { (3) == 20 }
            {
              return Size(Some(n));
            }

            pure OfCard(n: Integer): Integer
              verify "card" { (7) == 7 }
            {
              return Size(Card { Number: n });
            }

            pure Depth(x: Nested<Integer>): Integer {
              return match x {
                List<List<Integer>> xss => xss.length
                Card c => 0
              };
            }

            pure OfNested(n: Integer): Integer
              verify "nested" { (3) == 2 }
            {
              return Depth([[n], [n, n]]);
            }
            """);

        Assert.Equal(["list: Pass", "map: Pass", "option: Pass", "card: Pass", "nested: Pass"], rows);
    }

    /// <summary>
    /// A generic union's value in the wire form (#1241, D8): a
    /// <c>Loaded&lt;Integer&gt;</c> and a <c>Nested&lt;Integer&gt;</c> held by a
    /// union that is no generic, so <c>JsonSerializer</c> reads and writes
    /// them. A generic case is tagged as the union declares it,
    /// <c>List&lt;T&gt;</c>, at every instantiation.
    /// </summary>
    [Fact]
    public void AGenericUnionsValue_RoundTripsThroughTheTaggedWireForm()
    {
        var holder = Compile($$"""
            module Test.Generic

            {{Generic}}

            union Holder(Loaded<Integer>, Nested<Integer>)
            """).GetType("Test.Generic.Holder") ?? throw new InvalidOperationException("Holder not emitted");

        foreach (var json in new[]
        {
            """{"case":"Loaded<Integer>","value":{"case":"List<T>","value":[1,2]}}""",
            """{"case":"Loaded<Integer>","value":{"case":"Map<String, T>","value":{"a":3}}}""",
            """{"case":"Loaded<Integer>","value":{"case":"Option<T>","value":4}}""",
            """{"case":"Loaded<Integer>","value":{"case":"Option<T>","value":null}}""",
            """{"case":"Loaded<Integer>","value":{"case":"Card","value":{"Number":5}}}""",
            """{"case":"Nested<Integer>","value":{"case":"List<List<T>>","value":[[1],[2,3]]}}""",
        })
        {
            // The default encoder escapes `<` and `>` (`\u003C`); the text
            // is compared unescaped, and the escaped text reads back the same.
            var read = JsonSerializer.Deserialize(json, holder);
            Assert.Equal(json, JsonSerializer.Serialize(read, holder, Unescaped));
            Assert.Equal(read, JsonSerializer.Deserialize(JsonSerializer.Serialize(read, holder), holder));
        }
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"case":"Loaded<Integer>","value":{"case":"List<Integer>","value":[1]}}""", holder));
    }

    [Fact]
    public void BranchesOfTwoCases_JoinAtTheUnion_AndRunThere()
    {
        var rows = ListSlotElementGridTests.RunRows([$$"""
            module Test.Pay

            {{Pay}}

            pure Pick(flag: Boolean, n: Integer): Integer
              verify "a card" { (true, 3) == 3 }
              verify "an invoice" { (false, 3) == 4 }
            {
              let p = if (flag) { Card { Number: n } } else { Invoice { Total: n + 1 } };
              return match p {
                Card c => c.Number
                Invoice i => i.Total
                Cash(amount) => amount
              };
            }
            """], withActual: true);

        Assert.Equal(["card: Pass", "invoice: Pass"], rows);
    }

    [Fact]
    public void TheValue_RoundTripsThroughTheTaggedWireForm()
    {
        var assembly = Compile($$"""
            module Test.Wire

            {{Pay}}
            """);
        var pay = assembly.GetType("Test.Wire.Pay") ?? throw new InvalidOperationException("Pay not emitted");

        foreach (var (input, json) in new (Dictionary<string, object?> Input, string Json)[]
        {
            (new() { ["case"] = "Card", ["value"] = new Dictionary<string, object?> { ["Number"] = 5L } },
                """{"case":"Card","value":{"Number":5}}"""),
            (new() { ["case"] = "Invoice", ["value"] = new Dictionary<string, object?> { ["Total"] = 9L } },
                """{"case":"Invoice","value":{"Total":9}}"""),
            (new() { ["case"] = "Cash", ["value"] = new Dictionary<string, object?> { ["Amount"] = 3L } },
                """{"case":"Cash","value":{"Amount":3}}"""),
        })
        {
            var parsed = Parse(pay, input);
            Assert.Equal(json, JsonSerializer.Serialize(parsed, pay));
            var read = JsonSerializer.Deserialize(json, pay);
            Assert.Equal(parsed, read);
        }

        // A case's value is written in the form its parser reads (review S1):
        // an alias as its base, an inline union tagged with `$type`, a nested
        // union with type cases tagged with `case`, a shape through its
        // fields, each recursively.
        var mail = Compile($$"""
            module Test.Mail

            type Email: String

            shape Stamp {
              At: Instant
              Took: Duration
              Tags: List<Email>
              Note: Option<String>
            }

            union Shade {
              Light
              Dark(Level: Integer)
            }

            {{Pay}}

            union Mail(Email, String, Shade, Pay, Stamp) {
              Bounced(Reason: Email, Was: Option<Shade>)
            }
            """).GetType("Test.Mail.Mail") ?? throw new InvalidOperationException("Mail not emitted");

        foreach (var json in new[]
        {
            """{"case":"Email","value":"a@b"}""",
            """{"case":"String","value":"a@b"}""",
            """{"case":"Shade","value":{"$type":"Dark","Level":2}}""",
            """{"case":"Shade","value":{"$type":"Light"}}""",
            """{"case":"Pay","value":{"case":"Card","value":{"Number":5}}}""",
            """{"case":"Pay","value":{"case":"Cash","value":{"Amount":3}}}""",
            """{"case":"Stamp","value":{"At":"2024-05-01T10:00:00Z","Took":"00:00:05","Tags":["a@b"],"Note":null}}""",
            """{"case":"Bounced","value":{"Reason":"a@b","Was":{"$type":"Light"}}}""",
            """{"case":"Bounced","value":{"Reason":"a@b","Was":null}}""",
        })
        {
            var read = JsonSerializer.Deserialize(json, mail);
            Assert.Equal(json, JsonSerializer.Serialize(read, mail));
        }
    }

    /// <summary>
    /// An optional value reads absent or null as <c>None</c> (null, absent and
    /// <c>None</c> are one, #379), whether it is an inline case's field (#1241,
    /// Codex P2) or a type case whose type is an <c>Option</c> (review S3), as
    /// the inline union's parser reads its fields; a required field stays
    /// <c>MissingRequired</c>.
    /// </summary>
    [Fact]
    public void AnOptionalFieldOrCase_ReadsAbsentOrNullAsNone()
    {
        var assembly = Compile("""
            module Test.Wire

            union Tip(Option<Integer>, String) {
              Cash(Amount: Integer, Note: Option<String>)
            }
            """);
        var tip = assembly.GetType("Test.Wire.Tip") ?? throw new InvalidOperationException("Tip not emitted");

        foreach (var input in new Dictionary<string, object?>[]
        {
            new() { ["case"] = "Cash", ["value"] = new Dictionary<string, object?> { ["Amount"] = 3L } },
            new() { ["case"] = "Cash", ["value"] = new Dictionary<string, object?> { ["Amount"] = 3L, ["Note"] = null } },
        })
        {
            var cash = Held(Parse(tip, input));
            Assert.True(IsNone(cash.GetType().GetProperty("Note")!.GetValue(cash)!));
        }
        foreach (var input in new Dictionary<string, object?>[]
        {
            new() { ["case"] = "Option<Integer>", ["value"] = null },
            new() { ["case"] = "Option<Integer>" },
        })
            Assert.True(IsNone(Held(Parse(tip, input))));
        Assert.False(IsNone(Held(Parse(tip, new Dictionary<string, object?> { ["case"] = "Option<Integer>", ["value"] = 4L }))));

        var missing = ParseErrors(tip, new Dictionary<string, object?> { ["case"] = "Cash", ["value"] = new Dictionary<string, object?> { ["Note"] = "x" } });
        var error = Assert.Single(missing);
        Assert.Contains("MissingRequired", error, StringComparison.Ordinal);
        Assert.Contains("Amount", error, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownTag_IsAParseErrorThatNamesTheCases()
    {
        var assembly = Compile($$"""
            module Test.Wire

            {{Pay}}
            """);
        var pay = assembly.GetType("Test.Wire.Pay")!;
        var result = pay.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [new Dictionary<string, object?> { ["case"] = "Coupon", ["value"] = null }])!;

        Assert.False((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!);
        var error = Assert.Single(((IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!).Cast<object>());
        Assert.Contains("UnknownUnionTag", error.ToString(), StringComparison.Ordinal);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"case":"Coupon","value":1}""", pay));
    }

    [Theory]
    [InlineData("union Twice(Card, Card)", DiagnosticCodes.UnionCaseOverlap)]
    [InlineData("union Loaded<T>(T, Card)", DiagnosticCodes.TypeParameterUnionCase)]
    public void ADeclarationThatCannotTellItsCasesApart_IsRefused(string union, string code)
    {
        var error = Assert.Single(Errors($$"""
            module Test.Bad

            shape Card {
              Number: Integer
            }

            {{union}}
            """));
        Assert.Equal(code, error.Code);
        Assert.Equal(7, error.Location.Line);
    }

    [Fact]
    public void AValueThatConvertsToTwoCases_IsRefusedAtTheUse()
    {
        var error = Assert.Single(Errors("""
            module Test.Bad

            type Count: Integer

            type Age: Integer

            union Tally(Count, Age)

            pure F(): Integer
              verify "one" { () == 1 }
            {
              let t: Tally = 5;
              return 1;
            }
            """));
        Assert.Equal(DiagnosticCodes.AmbiguousUnionCase, error.Code);
        Assert.Equal(12, error.Location.Line);
    }

    /// <summary>
    /// Runs the rows of a program whose analysis reports nothing at all, not
    /// even a warning: a match over every case must not read as missing one
    /// (TRULIC2077), which <see cref="ListSlotElementGridTests.RunRows"/>
    /// alone would let through.
    /// </summary>
    private static List<string> RunClean(string source)
    {
        var reported = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity != DiagnosticSeverity.Info
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Severity} {d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}")
            .ToList();
        Assert.True(reported.Count == 0, "The program is not clean:\n" + string.Join("\n", reported));
        return ListSlotElementGridTests.RunRows([source], withActual: true);
    }

    private static List<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    private static object Parse(Type type, IReadOnlyDictionary<string, object?> input)
    {
        var result = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [input])!;
        var errors = ((IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!).Cast<object>().ToList();
        Assert.True((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!, string.Join("; ", errors));
        return result.GetType().GetProperty("Value")!.GetValue(result)!;
    }

    private static object Held(object union) =>
        union.GetType().GetProperty("Value")!.GetValue(union)!;

    private static bool IsNone(object option) =>
        (bool)option.GetType().GetProperty("IsNone")!.GetValue(option)!;

    private static List<string> ParseErrors(Type type, IReadOnlyDictionary<string, object?> input)
    {
        var result = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [input])!;
        Assert.False((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!);
        return [.. ((IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!).Cast<object>().Select(e => e.ToString()!)];
    }

    private static Assembly Compile(string source)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis rejected the fixture:\n" + string.Join("\n", errors));
        var emitted = CodeGenPipeline
            .EmitProject(analysis.Modules, [.. analysis.Modules.Select(m => m.Name + ".trulic")], config: null)
            .ToList();
        var compilation = CSharpCompilation.Create(
            "TypeUnion_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "The fixture did not compile");
        return Assembly.Load(peStream.ToArray());
    }
}
