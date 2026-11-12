using System.Text.Encodings.Web;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Docs;

/// <summary>
/// Each expectation a verify row can write maps to one case of the closed
/// <see cref="DocExpected"/> set (#1392), with its operator, its spelling
/// and its sidecars, and a form the parser does not produce stops the build.
/// </summary>
public class DocExpectationTests
{
    private static readonly JsonSerializerOptions Written = new(DocJson.Options) { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private const string Source = """
        module Test.Forms
        tag Owner { Team: String }
        error E { Bad }
        union Evt { Ticked(N: Integer) }
        shape S {
          N: Integer
          M: Integer
        }
        contextual Tick(n: Integer): Integer
          verify "emits" {
            (5) == 5 emits [Evt.Ticked(5)]
          }
        {
          emit Evt.Ticked(n);
          return n;
        }
        pure Id(n: Integer): Integer
          rejects E
          verify "rows" {
            (1) == 1
            (2) is 2
            (3) is not 4
            (4) != 5
            (6) is 6 tagged [@Owner(Team: "a")]
            (7) is 7 not tagged [@Owner(Team: "b")]
            (-1) rejects E.Bad
          }
          verify "bounds" forall (n) where n > 0 {
            (n) < n + 1
            (n) <= n
            (n) > 0
            (n) >= 1
          }
        {
          if (n < 0) { reject E.Bad; }
          return n;
        }
        pure Build(n: Integer): S
          verify "pattern" {
            (1) is { N: 1, M: > 0 }
          }
        {
          return S { N: n, M: n };
        }
        """;

    [Fact]
    public void EveryRowForm_MapsToItsCase()
    {
        var module = TrulicParser.Parse(Source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var docs = DocSystemBuilder.Build([module], analysis).System.Modules.Single();
        var id = docs.Functions.Single(f => f.Name == "Id");
        var rows = id.Verifications.Single().Assertions.Concat(id.ForallClaims.Single().Assertions)
            .Concat(docs.Functions.Single(f => f.Name == "Build").Verifications.Single().Assertions)
            .Concat(docs.Functions.Single(f => f.Name == "Tick").Verifications.Single().Assertions)
            .Select(row => JsonSerializer.Serialize(row.Expected, Written)).ToList();

        const string one = """{"kind":"shown","text":"{0}","type":"Integer"}""";
        string V(string text) => one.Replace("{0}", text, StringComparison.Ordinal);
        Assert.Equal(
            [
                $$$"""{"kind":"compares","op":"==","value":{{{V("1")}}}}""",
                $$$"""{"kind":"compares","op":"==","value":{{{V("2")}}},"spelledIs":true}""",
                $$$"""{"kind":"compares","op":"!=","value":{{{V("4")}}},"spelledIs":true}""",
                $$$"""{"kind":"compares","op":"!=","value":{{{V("5")}}}}""",
                $$$"""{"kind":"compares","op":"==","value":{{{V("6")}}},"spelledIs":true,"tagged":{"tags":["@Owner(Team: \"a\")"]}}""",
                $$$"""{"kind":"compares","op":"==","value":{{{V("7")}}},"spelledIs":true,"tagged":{"tags":["@Owner(Team: \"b\")"],"not":true}}""",
                """{"kind":"rejects","value":{"kind":"shown","text":"E.Bad","type":"E"}}""",
                $$$"""{"kind":"compares","op":"<","value":{{{V("n + 1")}}}}""",
                $$$"""{"kind":"compares","op":"<=","value":{{{V("n")}}}}""",
                $$$"""{"kind":"compares","op":">","value":{{{V("0")}}}}""",
                $$$"""{"kind":"compares","op":">=","value":{{{V("1")}}}}""",
                $$$"""{"kind":"matches","items":[{"kind":"field","path":"N","value":{{{V("1")}}}},{"kind":"predicate","condition":{"kind":"shown","text":"M > 0","type":"Boolean"}}]}""",
                $$$"""{"kind":"compares","op":"==","value":{{{V("5")}}},"emits":["Evt.Ticked(5)"]}""",
            ],
            rows);
        // Each of the six operators and each case of the set occurs.
        Assert.Equal(6, rows.Select(row => JsonDocument.Parse(row).RootElement)
            .Where(row => row.TryGetProperty("op", out _)).Select(row => row.GetProperty("op").GetString()).Distinct().Count());
        Assert.Equal(3, rows.Select(row => JsonDocument.Parse(row).RootElement.GetProperty("kind").GetString()).Distinct().Count());
    }

    [Theory]
    [InlineData("none")]
    [InlineData("emits")]
    [InlineData("tagged")]
    public void AFormTheParserDoesNotProduce_StopsTheBuild(string form)
    {
        var module = TrulicParser.Parse(Source);
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Build");
        var block = function.VerifyBlocks.Single();
        var row = block.Assertions.Single();
        var at = row.Expected.Location;
        // No primary form, or a sidecar beside a pattern.
        var broken = form switch
        {
            "none" => new VerifyExpectation(null, null, null, null, null, at),
            "emits" => row.Expected with { EmitsValues = [new LiteralExpr(LiteralKind.Integer, "1", at)] },
            _ => row.Expected with { TaggedWith = [new TagApplication("Owner", [], at)] },
        };
        var edited = module with
        {
            Declarations = [.. module.Declarations.Select(d => ReferenceEquals(d, function)
                ? function with { VerifyBlocks = [block with { Assertions = [row with { Expected = broken }] }] }
                : d)],
        };

        Assert.Throws<InvalidOperationException>(() => DocSystemBuilder.Build([edited]));
    }
}
