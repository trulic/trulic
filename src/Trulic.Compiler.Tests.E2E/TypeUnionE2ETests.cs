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
        var rows = ListSlotElementGridTests.RunRows(["""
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
            """], withActual: true);

        Assert.Equal(["one: Pass", "many: Pass"], rows);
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
