using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Minimal-edit behaviour of <see cref="IfRejectRewriter"/> (#335): the apply
/// path replaces only the guard span (and the consumed <c>let</c>s) and inserts
/// the <c>check</c> at the header, leaving untouched code byte-for-byte intact
/// instead of reprinting the whole file. Falls back to the canonical whole-file
/// reprint only when the layout is too irregular for a surgical edit.
/// </summary>
public class IfRejectRewriterMinimalEditTests
{
    private static readonly FormattingOptions Spaces2 = new(IndentStyle: IndentStyle.Spaces2);

    private const string MoneyDeclarations = "shape MoneyValue { Currency: String, Amount: Rational }\n"
        + "error MoneyError { CurrencyMismatch(Left: String, Right: String), NegativeAmount(Amount: Rational) }\n";

    [Fact]
    public void NonCanonicalBody_IsLeftUntouchedOutsideTheGuard()
    {
        // The body uses a deliberately non-canonical layout (extra blank line,
        // odd spacing in the return). A minimal edit must preserve all of that;
        // a whole-file reprint would canonicalise it.
        var source =
            "module Test.Refactor\n" +
            "\n" +
            "pure Add(a: MoneyValue, b: MoneyValue): MoneyValue\n" +
            "  rejects MoneyError\n" +
            "{\n" +
            "  if (a.Currency != b.Currency) {\n" +
            "    reject MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency };\n" +
            "  }\n" +
            "\n" +
            "  return    a;\n" +
            "}\n" + MoneyDeclarations;

        var result = IfRejectRewriter.Rewrite(source, Spaces2);

        Assert.Equal(1, result.Applied);
        Assert.True(result.Changed);
        var expected =
            "module Test.Refactor\n" +
            "\n" +
            "pure Add(a: MoneyValue, b: MoneyValue): MoneyValue\n" +
            "  rejects MoneyError\n" +
            "  check a.Currency == b.Currency rejects MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency }\n" +
            "{\n" +
            "\n" +
            "  return    a;\n" +   // untouched: odd spacing and blank line survive
            "}\n" + MoneyDeclarations;
        Assert.Equal(expected, result.Output);
    }

    [Fact]
    public void PlanEdits_ProducesScopedEdits_NotWholeDocument()
    {
        var source =
            "module Test.Refactor\n" +
            "\n" +
            "pure Add(a: MoneyValue, b: MoneyValue): MoneyValue\n" +
            "  rejects MoneyError\n" +
            "{\n" +
            "  if (a.Currency != b.Currency) {\n" +
            "    reject MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency };\n" +
            "  }\n" +
            "  return a;\n" +
            "}\n" + MoneyDeclarations;

        var plan = IfRejectRewriter.PlanEdits(source, Spaces2);

        Assert.False(plan.WholeDocument);
        Assert.NotNull(plan.Edits);
        Assert.Equal(1, plan.Applied);
        // One insertion (the check) and one deletion (the guard lines): scoped,
        // not a single whole-file replacement.
        Assert.Equal(2, plan.Edits!.Count);
        Assert.Contains(plan.Edits, e => e.NewText.Length == 0);                       // a deletion
        Assert.Contains(plan.Edits, e => e.NewText.Contains("check ", System.StringComparison.Ordinal)); // an insertion
    }

    [Fact]
    public void CommentInsideGuard_FallsBackToWholeFileReprint_PreservingComment()
    {
        // A comment inside the removed region can't be carried by a surgical
        // line delete, so the rewriter falls back to the comment-preserving
        // whole-file path (which either keeps the comment or refuses).
        var source =
            "module Test.Refactor\n" +
            "\n" +
            "pure Add(a: MoneyValue, b: MoneyValue): MoneyValue\n" +
            "  rejects MoneyError\n" +
            "{\n" +
            "  if (a.Currency != b.Currency) {\n" +
            "    // currencies must match\n" +
            "    reject MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency };\n" +
            "  }\n" +
            "  return a;\n" +
            "}\n" + MoneyDeclarations;

        var plan = IfRejectRewriter.PlanEdits(source, Spaces2);

        // Either it preserves the comment via the whole-document reprint, or it
        // refuses (null edits) — never a silent drop.
        if (plan.Edits is null)
        {
            Assert.Contains(plan.Diagnostics, d => d.Code == DiagnosticCodes.FormatterWouldDropComment);
        }
        else
        {
            Assert.True(plan.WholeDocument);
            var output = IfRejectRewriter.Rewrite(source, Spaces2).Output;
            Assert.Contains("currencies must match", output);
        }
    }

    [Fact]
    public void MultiLineBlockCommentInGuard_FallsBack_NeverDropsTheComment()
    {
        // A `/* … */` spanning several lines records every line it covers, not
        // just its start, so the minimal path can't delete its tail. The rewrite
        // falls back to the comment-preserving reprint (or refuses) — never a
        // silent drop.
        var source =
            "module Test.Refactor\n" +
            "\n" +
            "pure Add(a: MoneyValue, b: MoneyValue): MoneyValue\n" +
            "  rejects MoneyError\n" +
            "{\n" +
            "  if (a.Currency != b.Currency) {\n" +
            "    /* currencies\n" +
            "       must match */\n" +
            "    reject MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency };\n" +
            "  }\n" +
            "  return a;\n" +
            "}\n" + MoneyDeclarations;

        var plan = IfRejectRewriter.PlanEdits(source, Spaces2);

        if (plan.Edits is null)
        {
            Assert.Contains(plan.Diagnostics, d => d.Code == DiagnosticCodes.FormatterWouldDropComment);
        }
        else
        {
            Assert.True(plan.WholeDocument);
            var output = IfRejectRewriter.Rewrite(source, Spaces2).Output;
            Assert.Contains("must match", output);
        }
    }

    [Fact]
    public void OnlyGuardLine_ScopesToASingleGuard()
    {
        var source =
            "module Test.Refactor\n" +
            "\n" +
            "pure Clamp(value: Integer, min: Integer, max: Integer): Integer\n" +
            "  rejects RangeError\n" +
            "{\n" +
            "  if (value < min) {\n" +
            "    reject RangeError.TooLow(value);\n" +
            "  }\n" +
            "  if (value > max) {\n" +
            "    reject RangeError.TooHigh(value);\n" +
            "  }\n" +
            "  return value;\n" +
            "}\n" + "error RangeError { TooLow(Value: Integer), TooHigh(Value: Integer) }\n";

        // Target only the second guard (its `if` starts on line 9).
        var result = IfRejectRewriter.Rewrite(source, Spaces2, onlyGuardLine: 9);

        Assert.Equal(1, result.Applied);
        var output = result.Output!;
        Assert.Contains("check value <= max rejects RangeError.TooHigh(value)", output);
        // The first guard is untouched.
        Assert.Contains("if (value < min) {", output);
        Assert.DoesNotContain("if (value > max) {", output);
    }

    [Fact]
    public void BodyBraceOnLastCheckLine_FallsBack_DoesNotInsertInsideBody()
    {
        // The body `{` shares the last check's line, so the header anchor would
        // land inside the body. The minimal path must decline and the canonical
        // reprint take over — the result must still be a valid rewrite (the check
        // ends up in the header, the guard is gone), never a check as the first
        // statement inside the block.
        var source =
            "module Test.Refactor\n" +
            "\n" +
            "pure Add(a: MoneyValue, b: MoneyValue): MoneyValue\n" +
            "  rejects MoneyError\n" +
            "  check a.Amount >= 0.0 rejects MoneyError.NegativeAmount(a.Amount) {\n" +
            "  if (a.Currency != b.Currency) {\n" +
            "    reject MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency };\n" +
            "  }\n" +
            "  return a;\n" +
            "}\n" + MoneyDeclarations;

        var plan = IfRejectRewriter.PlanEdits(source, Spaces2);

        Assert.NotNull(plan.Edits);
        Assert.True(plan.WholeDocument, "an inline body after a check must use the whole-file fallback");

        var output = IfRejectRewriter.Rewrite(source, Spaces2).Output!;
        // Reparsing the result must succeed and carry both checks on the header.
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(output);
        var fn = Assert.IsType<Trulic.Compiler.Ast.FunctionDecl>(module.Declarations[0]);
        Assert.Equal(2, fn.Checks.Count);
        Assert.Empty(fn.Body!.Statements.OfType<Trulic.Compiler.Ast.IfStatement>());
    }
}
