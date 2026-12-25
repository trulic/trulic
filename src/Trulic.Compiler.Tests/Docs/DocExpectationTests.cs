using System.Text.Encodings.Web;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Docs;

/// <summary>
/// Each expectation a verify row can write maps to one case of the closed
/// <see cref="DocExpected"/> set (#1392), with its operator and the events it
/// checks, and a form the parser does not produce stops the build.
/// </summary>
public class DocExpectationTests
{
    private static readonly JsonSerializerOptions Written = new(DocJson.Options) { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private const string Source = """
        module Test.Forms
        error E { Bad }
        union Evt { Ticked(N: Integer) }
        shape S {
          N: Integer
          M: Integer
        }
        contextual Tick(n: Integer): Integer
        {
          emit Evt.Ticked(n)
          return n

          verify "emits" {
            (5) == 5 emits [Evt.Ticked(5)]
            (5) > 4 emits [Evt.Ticked(5)]
          }
        }
        pure Id(n: Integer): Integer
          rejects E
        {
          if (n < 0) { reject E.Bad }
          return n

          verify "rows" {
            (1) == 1
            (4) != 5
            (-1) rejects E.Bad
          }
          verify "bounds" forall (n) where n > 0 {
            (n) < n + 1
            (n) <= n
            (n) > 0
            (n) >= 1
          }
        }
        pure Build(n: Integer): S
        {
          emit Evt.Ticked(n)
          return S { N: n, M: n }

          verify "pattern" {
            (1) is { N: 1, M: > 0 } emits [Evt.Ticked(1)]
          }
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
                $$$"""{"kind":"compares","op":"!=","value":{{{V("5")}}}}""",
                """{"kind":"rejects","value":{"kind":"shown","text":"E.Bad","type":"E"}}""",
                $$$"""{"kind":"compares","op":"<","value":{{{V("n + 1")}}}}""",
                $$$"""{"kind":"compares","op":"<=","value":{{{V("n")}}}}""",
                $$$"""{"kind":"compares","op":">","value":{{{V("0")}}}}""",
                $$$"""{"kind":"compares","op":">=","value":{{{V("1")}}}}""",
                $$$"""{"kind":"matches","items":[{"kind":"field","path":"N","value":{{{V("1")}}}},{"kind":"predicate","condition":{"kind":"shown","text":"M > 0","type":"Boolean"}}],"emits":["Evt.Ticked(1)"]}""",
                $$$"""{"kind":"compares","op":"==","value":{{{V("5")}}},"emits":["Evt.Ticked(5)"]}""",
                $$$"""{"kind":"compares","op":">","value":{{{V("4")}}},"emits":["Evt.Ticked(5)"]}""",
            ],
            rows);
        // Each of the six operators and each case of the set occurs.
        Assert.Equal(6, rows.Select(row => JsonDocument.Parse(row).RootElement)
            .Where(row => row.TryGetProperty("op", out _)).Select(row => row.GetProperty("op").GetString()).Distinct().Count());
        Assert.Equal(3, rows.Select(row => JsonDocument.Parse(row).RootElement.GetProperty("kind").GetString()).Distinct().Count());
    }
    /// <summary>The guide spells a pattern item in an expected payload as the author writes it, with its colon and
    /// braces, so that the text copied back into a row compiles to the same item (#1861).</summary>
    [Theory]
    [InlineData("Bill: { Paid: false }")]
    [InlineData("Bill.Id: >= 41")]
    [InlineData("Bill.Id: > 40 && < 42")]
    [InlineData("Bill: { Id: 41, Paid: false }")]
    [InlineData("Bill.Paid: false")]
    [InlineData("Bill.Paid || Bill.Id == 41")]
    public void APayloadItem_IsSpelledAsWritten(string item)
    {
        var source = $$"""
            module Test.Payload
            entity Invoice {
              Id: Integer
              Paid: Boolean
              example Open { Id: 41, Paid: false }
            }
            union Ledger { Posted(Bill: Invoice, Region: String) }
            error Billing { Late(Bill: Invoice, Region: String) }
            pure Submit(i: Invoice, accepted: Boolean): Integer
              rejects Billing
              check accepted rejects Billing.Late { Bill: i, Region: "NW" }
            {
              emit Ledger.Posted { Bill: i, Region: "NW" }
              return 1

              verify "payload" {
                (Invoice.Open, accepted: true) == 1 emits [Ledger.Posted { Region: "NW", {{item}} }]
                (Invoice.Open, accepted: false) rejects Billing.Late { Region: "NW", {{item}} }
              }
            }
            """;
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var rows = DocSystemBuilder.Build([module], analysis).System.Modules.Single()
            .Functions.Single().Verifications.Single().Assertions;

        Assert.Equal(
            [$"Ledger.Posted {{ Region: \"NW\", {item} }}"],
            Assert.IsType<DocExpected.Compares>(rows[0].Expected).Emits);
        Assert.Equal(
            $"Billing.Late {{ Region: \"NW\", {item} }}",
            Assert.IsType<DocValue.Shown>(Assert.IsType<DocExpected.Rejects>(rows[1].Expected).Value).Text);
    }
    /// <summary>An item that compares a protected field of an entity, or a part of it, hides what it compares: in an
    /// event, in a rejection and in a result pattern, through a path, a comparison or a nested block.</summary>
    [Fact]
    public void AnItemOverAProtectedField_HidesItsValue_InEveryFormat()
    {
        const string source = """
            module Test.Hidden
            tag Secret redacts
            entity Invoice {
              Id: Integer
              @Secret Token: String
              example Open { Id: 1, Token: "KEY0001" }
            }
            union Ledger { Posted(Bill: Invoice, Region: String) }
            error Billing { Late(Bill: Invoice, Region: String) }
            pure Submit(i: Invoice, accepted: Boolean): Invoice
              rejects Billing
              check accepted rejects Billing.Late { Bill: i, Region: "NW" }
            {
              emit Ledger.Posted { Bill: i, Region: "NW" }
              return i

              verify "rows" {
                (Invoice.Open, true) is { Id: 1 } emits [Ledger.Posted { Region: "NW", Bill: { Token: "KEY0001", Id: > 0 } }]
                (Invoice.Open, true) is { Id: 1 } emits [Ledger.Posted { Bill.Token: != "KEY0003" }]
                (Invoice.Open, false) rejects Late { Region: "NW", Bill.Token: != "KEY0005" }
                (Invoice.Open, true) is { Token: != "KEY0007", Id: 1 } emits [Ledger.Posted { Region: "NW" }]
                (Invoice.Open, false) rejects Late { Bill.Token.Length: 7 }
                (Invoice.Open, true) is { Token.Length: 7, Id: 1 } emits [Ledger.Posted { Region: "NW" }]
              }
            }
            """;
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var system = DocSystemBuilder.Build([module], analysis).System;
        var rows = system.Modules.Single().Functions.Single().Verifications.Single().Assertions;

        Assert.Equal(
            [
                "Ledger.Posted { Region: \"NW\", Bill.Token: [redacted], Bill.Id: > 0 }",
                "Ledger.Posted { Bill.Token: [redacted] }",
                "Late { Region: \"NW\", Bill.Token: [redacted] }",
                "[redacted] | Id: 1",
                "Late { Bill.Token.Length: [redacted] }",
                "Token.Length: [redacted] | Id: 1",
            ],
            rows.Select(row => row.Expected switch
            {
                DocExpected.Matches { Items: [DocPatternItem.Field { Path: "Id" }], Emits: [var emitted] } => emitted,
                DocExpected.Rejects { Value: DocValue.Shown shown } => shown.Text,
                DocExpected.Matches matches => string.Join(" | ", matches.Items.Select(item => item switch
                {
                    DocPatternItem.Field { Value: DocValue.Shown value } field => $"{field.Path}: {value.Text}",
                    DocPatternItem.Field field => $"{field.Path}: [redacted]",
                    DocPatternItem.Predicate { Condition: DocValue.Shown value } => value.Text,
                    _ => "[redacted]",
                })),
                var other => other.ToString(),
            }));
        var md = DocumentationMarkdownEmitter.Emit(system, system.Modules[0]);
        foreach (var output in new[] { DocumentationJsonEmitter.Emit(system), md })
            foreach (var sentinel in new[] { "KEY0001", "KEY0003", "KEY0005", "KEY0007" })
                Assert.DoesNotContain(sentinel, output, StringComparison.Ordinal);
    }
}
