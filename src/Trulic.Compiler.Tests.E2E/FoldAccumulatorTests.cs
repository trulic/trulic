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
    [InlineData("xs: List<Integer>", "Integer", "([0, 2]) == 2",
        "return xs.fold(0, acc => x => if (x > 1) { x } else { acc });")]
    [InlineData("xs: List<Decimal>", "Decimal", "([0.5, 2.0]) == 2.0",
        "return xs.fold(0.0, acc => x => if (x > 1.0) { x } else { acc });")]
    [InlineData("xs: List<Decimal>", "Decimal", "([0.5, 3.0]) == 2.0",
        "return xs.fold(0.0, acc => x => if (x > 1.0) { 2.0 } else { acc });")]
    // An Integer list at a Decimal slot, and with no slot.
    [InlineData("xs: List<Integer>", "Decimal", "([1, 2]) == 3", "return xs.fold(0, acc => x => acc + x);")]
    [InlineData("xs: List<Integer>", "Integer", "([1, 2]) == 3", "let n = xs.fold(0, acc => x => acc + x);\n  return n;")]
    [InlineData("xs: List<List<Integer>>", "List<Integer>", "([[1, 2]]) == [3]", "return xs.map(r => r.fold(0, acc => x => acc + x));")]
    // A seed outside the 32-bit range, over Integer elements (Copilot r4177796782).
    [InlineData("xs: List<List<Integer>>", "List<Integer>", "([[1]]) == [3000000000]", "return xs.map(r => r.fold(3000000000, acc => x => acc));")]
    // A Decimal list with an Integer accumulator (Copilot r4177796782).
    [InlineData("xs: List<Decimal>", "Integer", "([1.5, 2.5]) == 2", "let n = xs.fold(0, acc => x => acc + 1);\n  return n;")]
    // A Decimal callback widens the untargeted accumulator, and a Decimal slot targets it.
    [InlineData("xs: List<Decimal>", "Rational", "([1.5, 2.5]) == 4.0", "let n = xs.fold(0, acc => x => acc + x);\n  return n;")]
    [InlineData("xs: List<Decimal>", "Rational", "([1.5, 2.5]) == 4.0", "return xs.fold(0, acc => x => acc + x);")]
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
            "a `Rational` cannot fill the `Integer` slot required here: a `Rational` holds values an "
            + "`Integer` cannot. Narrowing is never implicit here. Write `.toIntegerExact()` to check exact representability, or widen the slot.",
            diagnostic.Message);
    }

    [Theory]
    [InlineData("[b]", false, 3)]
    [InlineData("List.Repeat(b, 1)", false, 3)]
    [InlineData("[b, b]", true, 4)]
    [InlineData("List.Repeat(b, 2)", true, 4)]
    public void AListFold_LandsAtACheckedAlias(string seed, bool payload, int length)
    {
        var fold = $"xs.fold({seed}, acc => x => acc.add(x))";
        var body = payload
            ? $"let h = Box<Prices>.Full({fold}); return match h {{ Box.Full(v) => v.Length }};"
            : $"let p: Prices = {fold}; return p.Length;";
        var run = RunSource($$"""
            module Test.Fold
            error E { Bad }
            shape B { N: Integer }
            type BA: B
            type Prices: List<BA>
              check value.Length > {{length - 2}} rejects E.Bad
            union Box<T> { Full(V: T) }
            pure F(xs: List<B>, b: B): Integer
              rejects E.Bad
              verify "ok" { ([B { N: 3 }, B { N: 3 }], B { N: 3 }) == {{length}} }
              verify "bad" { ([], B { N: 3 }) rejects E.Bad }
            { {{body}} }
            """);

        Assert.False(run.StoppedBeforeRunning, string.Join("\n", run.Diagnostics));
        Assert.Equal(
            [
                ("F_bad", VerificationState.Verified),
                ("F_ok", VerificationState.Verified),
                (payload ? "vc.landing.F.Prices.12.28" : "vc.landing.F.Prices.12.19", VerificationState.Verified),
            ],
            run.Results.Where(r => r.TargetFunction == "Test.Fold.F")
                .Select(r => (r.EntryName, r.State)).OrderBy(r => r.EntryName, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("String", "[b]", "[\"a\", \"b\"]", 52)]
    [InlineData("B", "[\"bad\"]", "[B { N: 3 }, B { N: 3 }]", 28)]
    public void AnIncompatibleListFold_IsRefusedAtItsSeedOrStep(
        string element, string seed, string input, int column)
    {
        var run = RunSource($$"""
            module Test.Fold
            error E { Bad }
            shape B { N: Integer }
            type BA: B
            type Prices: List<BA>
              check value.Length > 1 rejects E.Bad
            pure F(xs: List<{{element}}>, b: B): Integer
              verify "ok" { ({{input}}, B { N: 3 }) == 3 }
            { let p: Prices = xs.fold({{seed}}, acc => x => acc.add(x)); return p.Length; }
            """);

        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, diagnostic.Code);
        Assert.Equal((9, column), (diagnostic.Location.Line, diagnostic.Location.Column));
        Assert.Empty(run.Results);
    }

    [Fact]
    public void AGuardedSomeFold_KeepsItsRowsAndLandingProofOutcome()
    {
        var run = RunSource("""
            module Fo.App
            error E { Bad }
            shape B { N: Integer }
            type BA: B
            type Gate: List<BA>
              check value.Length > 1 rejects E.Bad
            pure G(m: List<BA>, ms: List<B>): Option<Gate>
              verify "g" {
                ([B { N: 1 }, B { N: 2 }], [B { N: 3 }]) == Some([B { N: 3 }, B { N: 3 }])
                ([], []) == None
              }
            {
              if (m.Length > 1) {
                return ms.fold(Some(m), acc => x => Some([x, x]));
              }
              return None;
            }
            """);

        Assert.Equal([DiagnosticCodes.UntakenOutcome, DiagnosticCodes.UnprovenLanding],
            run.Diagnostics.Select(d => d.Code).Order());
        Assert.Equal(
            [
                ("G_g_Case1", VerificationState.Verified),
                ("G_g_Case2", VerificationState.Verified),
                ("vc.check.Gate", VerificationState.Verified),
                ("vc.landing.G.Gate.14.12.container", VerificationState.Refused),
            ],
            run.Results.Select(r => (r.EntryName, r.State)).OrderBy(r => r.EntryName, StringComparer.Ordinal));
    }

    private VerifyRun Run(string parameter, string returns, string row, string body) =>
        RunSource($$"""
            module Test.Fold

            pure F({{parameter}}): {{returns}}
              verify "v" {
                {{row}}
              }
            {
              {{body}}
            }
            """);

    private VerifyRun RunSource(string source)
    {
        File.WriteAllText(Path.Combine(_root, "M.trulic"), source.ReplaceLineEndings("\n"));
        return VerifyRunner.Run(_root);
    }
}
