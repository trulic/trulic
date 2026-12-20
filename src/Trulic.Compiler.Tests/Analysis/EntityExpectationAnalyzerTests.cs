using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>An entity compares by its identity (ADR-0021), so a field that an expected value writes beside the
/// identity is not checked. Each such field is TRULIC2222 wherever the compared value reaches it: the result, a pattern
/// field, an event or a rejection payload, an <c>Option</c>, a branch of <c>?:</c> or <c>match</c>, and a <c>with</c>
/// with its base. A condition or an example compares nothing written, so it stays silent.</summary>
public sealed class EntityExpectationAnalyzerTests
{
    private const string Pay = "(Invoice.Open) == Invoice.Open emits [Payment.PaidEvent(Invoice.Open)]";
    private const string Wrap = "(Invoice.Open) is { Qty: 1 }";
    private const string Find = "(Invoice.Open) == Some(Invoice.Open)";
    private const string Hold = "(Invoice.Open) == Payment.PaidEvent(Invoice.Open)";

    private static string Module(string pay = Pay, string wrap = Wrap, string find = Find, string hold = Hold) => $$"""
        module Test.Ids

        entity Invoice {
          Id: Integer
          Paid: Boolean

          example Open {
            Id: 1
            Paid: false
          }
        }

        shape Line {
          Invoice: Invoice
          Qty: Integer
        }

        union Payment {
          PaidEvent(Bill: Invoice)
        }

        error PayError {
          Late(Bill: Invoice)
        }

        pure Pay(i: Invoice): Invoice
          rejects PayError
        {
          if (i.Id < 0) {
            reject PayError.Late(i)
          }
          emit Payment.PaidEvent(i)
          return i

          verify "row" {
            {{pay}}
            (Invoice.Open with { Id: 5 }) == Invoice.Open with { Id: 5 }
            (Invoice.Open with { Id: -2 }) rejects PayError.Late(Invoice.Open with { Id: -2 })
          }
        }

        pure Wrap(i: Invoice): Line
        {
          return Line { Invoice: i, Qty: 1 }

          verify "row" {
            {{wrap}}
          }
        }

        pure Find(i: Invoice): Option<Invoice>
        {
          return Some(i)

          verify "row" {
            {{find}}
          }
        }

        pure Settle(i: Invoice): Payment
        {
          return Payment.PaidEvent(i)

          verify "row" {
            {{hold}}
          }
        }
        """;

    private static Diagnostic[] Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)];

    private const string Result = "check the field with a pattern";
    private const string Event = "check the field in the payload's braces, as in `Payment.PaidEvent { Bill.Paid: true }`";
    private const string Rejection = "check the field in the payload's braces, as in `PayError.Late { Bill.Paid: true }`";
    private const string Contained = "a pattern does not reach into a list, a map, an `Option` or a case";

    [Theory]
    [InlineData("pay", "(Invoice.Open) == Invoice { Id: 1, Paid: true } emits [Payment.PaidEvent(Invoice.Open)]", "Paid: true", Result)]
    // The row that passed with the wrong event before this check (#1673 review).
    [InlineData("pay", "(Invoice.Open) is { Paid: false } emits [Payment.PaidEvent(Invoice { Id: 1, Paid: true })]", "Paid: true", Event)]
    [InlineData("pay", "(Invoice.Open with { Id: -1 }) rejects PayError.Late(Invoice { Id: -1, Paid: true })", "Paid: true", Rejection)]
    [InlineData("pay", "(Invoice.Open) == (Invoice.Open.Paid ? Invoice.Open : Invoice.Open with { Paid: true })", "Paid: true", Result)]
    [InlineData("pay", "(Invoice.Open) is { Paid: false } emits [Payment.PaidEvent(Invoice.Open.Paid ? Invoice.Open : Invoice.Open with { Paid: true })]", "Paid: true", Event)]
    [InlineData("pay", "(Invoice.Open) == match Invoice.Open.Paid { true => Invoice.Open, false => Invoice { Id: 1, Paid: true } }", "Paid: true", Result)]
    [InlineData("pay", "(Invoice.Open) is { Paid: false } emits [Payment.PaidEvent(Invoice { Id: 2, Paid: true } with { Id: 1 })]", "Paid: true", Event)]
    [InlineData("pay", "(Invoice.Open) is { Paid: false } emits [Payment.PaidEvent { Bill: Invoice { Id: 1, Paid: true } }]", "Paid: true", Event)]
    // The outer `with` decides `Paid`, so only it is reported.
    [InlineData("pay", "(Invoice.Open) == (Invoice { Id: 1, Paid: true } with { Id: 1 }) with { Paid: false }", "Paid: false", Result)]
    [InlineData("wrap", "(Invoice.Open) == Line { Invoice: Invoice { Id: 1, Paid: true }, Qty: 1 }", "Paid: true", Result)]
    [InlineData("wrap", "(Invoice.Open) is { Invoice: Invoice { Id: 1, Paid: true } }", "Paid: true", Result)]
    [InlineData("find", "(Invoice.Open) == Some(Invoice { Id: 1, Paid: true })", "Paid: true", Contained)]
    // A pattern cannot name `Bill` of a case, so the help offers no `is { Bill.Paid: … }` (#1673 review).
    [InlineData("hold", "(Invoice.Open) == Payment.PaidEvent { Bill: Invoice { Id: 1, Paid: true } }", "Paid: true", Contained)]
    public void AFieldTheComparisonIgnores_IsOneError(string function, string row, string field, string help)
    {
        var source = function switch
        {
            "pay" => Module(pay: row),
            "wrap" => Module(wrap: row),
            "hold" => Module(hold: row),
            _ => Module(find: row),
        };
        var diagnostic = Assert.Single(Errors(source));
        var line = source.Split('\n').Select((text, index) => (text, index)).Single(l => l.text.Contains(row, StringComparison.Ordinal));
        Assert.Equal(
            (DiagnosticCodes.IgnoredEntityField, line.index + 1, line.text.IndexOf(field, StringComparison.Ordinal) + 1,
                "`Invoice` compares by its identity `Id`, so this expectation does not check `Paid`"),
            (diagnostic.Code, diagnostic.Location.Line, diagnostic.Location.Column, diagnostic.Message));
        Assert.StartsWith(help, diagnostic.Help, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pay", Pay)]
    [InlineData("pay", "(Invoice.Open) is { Id: 1, Paid: false } emits [Payment.PaidEvent(Invoice.Open)]")]
    [InlineData("pay", "(Invoice.Open) == Invoice.Open with { Id: 1 }")]
    [InlineData("pay", "(Invoice.Open) == (Invoice.Open.Paid ? Invoice.Open : Invoice.Open)")]
    [InlineData("pay", "(Invoice.Open with { Id: -1 }) rejects PayError.Late(Invoice.Open with { Id: -1 })")]
    [InlineData("wrap", "(Invoice.Open) is { Invoice.Paid: false }")]
    // #1861: an item checks the field the help names.
    [InlineData("pay", "(Invoice.Open) is { Paid: false } emits [Payment.PaidEvent { Bill.Paid: false }]")]
    [InlineData("pay", "(Invoice.Open with { Id: -1 }) rejects PayError.Late { Bill.Id: -1, Bill.Paid: false }")]
    [InlineData("find", Find)]
    public void AnIdentityCheckOnPurpose_IsNoError(string function, string row)
    {
        var source = function switch
        {
            "pay" => Module(pay: row),
            "wrap" => Module(wrap: row),
            "hold" => Module(hold: row),
            _ => Module(find: row),
        };
        Assert.Empty(Errors(source));
    }

    /// <summary>The opt-in fix turns <c>== Invoice { … }</c> into a pattern of the same fields, which checks them. It is
    /// offered only where the expected value constructs the function's own result and writes its identity.</summary>
    [Fact]
    public void TheOptInFix_ChecksTheWrittenFieldsWithAPattern()
    {
        var source = Module(pay: "(Invoice.Open) == Invoice { Id: 1, Paid: true } emits [Payment.PaidEvent(Invoice.Open)]");
        var fix = Assert.IsType<SourceFix>(Assert.Single(Errors(source)).Fix);
        Assert.Equal(("Check the written fields with `is { … }`", true), (fix.Title, fix.OptIn));

        var repaired = RetiredRowFormTests.Apply(source, fix);
        Assert.Equal(Module(pay: "(Invoice.Open) is { Id: 1, Paid: true } emits [Payment.PaidEvent(Invoice.Open)]"), repaired);
        Assert.Empty(Errors(repaired));

        Assert.Null(Assert.Single(Errors(Module(wrap: "(Invoice.Open) == Line { Invoice: Invoice { Id: 1, Paid: true }, Qty: 1 }"))).Fix);
    }
}
