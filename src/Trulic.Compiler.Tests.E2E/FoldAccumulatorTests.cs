using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A <c>fold</c> accumulates at the type the binder gives it
/// (<c>ExpressionTypes.FoldAccumulator</c>, #1083), and the emitter and
/// TRULIC2115 read that one answer. An integer-literal seed takes the slot the
/// fold fills; with no slot it is an <c>Integer</c>, or a <c>Decimal</c> where
/// the callback gives one. The accumulator need not have the element's type.
/// Each cell runs the whole pipeline: analysis, emit, Roslyn and its
/// <c>verify</c> row, or it names the refusal.
/// </summary>
public sealed class FoldAccumulatorTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-fold-accumulator-" + Guid.NewGuid().ToString("N"));

    public FoldAccumulatorTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>Each cell: the parameter, the declared result, the row, and the
    /// body. Every one verifies.</summary>
    [Theory]
    // An Integer list at an Integer slot: the seed takes the slot (Copilot r4177796815).
    [InlineData("xs: List<Integer>", "Integer", "([1, 2]) == 3", "return xs.fold(0, acc => x => acc + x);")]
    // An Integer list at a Decimal slot, and with no slot.
    [InlineData("xs: List<Integer>", "Decimal", "([1, 2]) == 3", "return xs.fold(0, acc => x => acc + x);")]
    [InlineData("xs: List<Integer>", "Integer", "([1, 2]) == 3", "let n = xs.fold(0, acc => x => acc + x);\n  return n;")]
    [InlineData("xs: List<List<Integer>>", "List<Integer>", "([[1, 2]]) == [3]", "return xs.map(r => r.fold(0, acc => x => acc + x));")]
    // A seed outside the 32-bit range, over Integer elements (Copilot r4177796782).
    [InlineData("xs: List<List<Integer>>", "List<Integer>", "([[1]]) == [3000000000]", "return xs.map(r => r.fold(3000000000, acc => x => acc));")]
    // A Decimal list with an Integer accumulator (Copilot r4177796782).
    [InlineData("xs: List<Decimal>", "Integer", "([1.5, 2.5]) == 2", "let n = xs.fold(0, acc => x => acc + 1);\n  return n;")]
    // A Decimal callback widens the untargeted accumulator, and a Decimal slot targets it.
    [InlineData("xs: List<Decimal>", "Decimal", "([1.5, 2.5]) == 4.0", "let n = xs.fold(0, acc => x => acc + x);\n  return n;")]
    [InlineData("xs: List<Decimal>", "Decimal", "([1.5, 2.5]) == 4.0", "return xs.fold(0, acc => x => acc + x);")]
    // Element and accumulator types that differ.
    [InlineData("xs: List<String>", "Integer", "([\"ab\", \"c\"]) == 3", "return xs.fold(0, acc => s => acc + s.Length);")]
    public void AFold_AccumulatesAtTheBindersTypeAndRuns(
        string parameter, string returns, string row, string body)
    {
        var run = Run(parameter, returns, row, body);

        Assert.Empty(run.Diagnostics);
        var result = Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, result.State);
    }

    /// <summary>
    /// A fold whose callback gives more than its slot holds is refused in
    /// Trulic terms: a <c>Decimal</c> list folded into an <c>Integer</c> slot
    /// accumulates at <c>Integer</c>, and <c>acc + x</c> is a <c>Decimal</c>.
    /// </summary>
    [Fact]
    public void AFoldWhoseCallbackOverflowsItsSlot_IsRefused()
    {
        var run = Run("xs: List<Decimal>", "Integer", "([1.5]) == 1", "return xs.fold(0, acc => x => acc + x);");

        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, diagnostic.Code);
        Assert.Equal(
            "a `Decimal` cannot fill the `Integer` slot required here: a `Decimal` holds values an "
            + "`Integer` cannot. Narrowing is never implicit here — declare the value as an `Integer` "
            + "(a `let` takes an annotation), or widen the slot.",
            diagnostic.Message);
    }

    private VerifyRun Run(string parameter, string returns, string row, string body)
    {
        File.WriteAllText(Path.Combine(_root, "M.trulic"), $$"""
            module Test.Fold

            pure F({{parameter}}): {{returns}}
              verify "v" {
                {{row}}
              }
            {
              {{body}}
            }
            """.ReplaceLineEndings("\n"));
        return VerifyRunner.Run(_root);
    }
}
