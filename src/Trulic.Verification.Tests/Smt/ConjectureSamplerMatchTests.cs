using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The sampler's interpreter reads a <c>match</c> (#897). Each case drives one
/// arm form through the whole sampler, and each fixture is built so the form is
/// LOAD-BEARING: a guard the interpreter dropped, or an enclosing name it
/// failed to keep in scope, changes the outcome rather than passing quietly.
/// <para>
/// The forms this tier does not read are here too, with the outcome each one
/// produces — a union binding stops before the interpreter, and an unread
/// pattern stops inside it. Both are `Unverified`/`Refused`, never a
/// counter-example: a form the interpreter cannot evaluate says nothing about
/// the author's claim.
/// </para>
/// <para>
/// Every fixture is a program the toolchain BUILDS, and the last two cases
/// drive the gate that establishes it. That matters here more than usual: a
/// bare identifier arm reads as a catch-all to a careless interpreter and as a
/// specific value to Trulic, so a fixture holding one would pin arm-selection
/// semantics over a program the emitter refuses.
/// </para>
/// </summary>
public class ConjectureSamplerMatchTests : IDisposable
{
    private readonly List<string> _tempDirs = [];

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Sample one fixture, GATED — in two halves, because one half cannot see
    /// what the other catches.
    /// </summary>
    /// <remarks>
    /// <para><b>Analysis, at ANY severity.</b> An error is not the only refusal
    /// that matters. <c>TRULIC2102</c> — "the unguarded arms cover only
    /// specific VALUES" — is a WARNING, and a fixture carrying it is a program
    /// whose emitted C# throws on an uncovered input. A gate reading
    /// <c>Severity == Error</c> passes it, so this one admits no diagnostic at
    /// all.</para>
    /// <para><b>Emit, through the real pipeline.</b>
    /// <c>SemanticAnalyzer.Analyze</c> NEVER EMITS, so an arm the emitter
    /// cannot lower (<c>TRULIC0001</c>, "the name does not exist in the current
    /// context") is invisible to it at every severity. Each fixture therefore
    /// runs through <see cref="VerifyRunner"/>, which emits, compiles and
    /// executes, and its happy-path <c>verify</c> row must report
    /// <c>Verified</c>: a fixture that does not compile produces no such row,
    /// so the assertion cannot pass over a program that does not build.</para>
    /// <para>Only the <c>verify</c> rows are judged. A fixture's
    /// forall claim may be deliberately false, and judging it here would
    /// make the gate contradict the case it gates.
    /// <see cref="TheGate_RejectsAFixtureTheEmitterCannotLower"/> drives both
    /// halves red.</para>
    /// </remarks>
    private ConjectureSampler.Result Sample(string source, ulong seed = 0xC0FFEE)
    {
        var module = Gate(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ConjectureSampler.Sample(fn.ForallBlocks[0], fn, module, seed, caseCount: 50);
    }

    /// <summary>The two-half gate above, on its own, so a case can drive it.</summary>
    private ModuleDecl Gate(string source)
    {
        var module = TrulicParser.Parse(source);

        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Select(d => $"{d.Severity} {d.Code}: {d.Message}")
            .ToList();
        Assert.True(diagnostics.Count == 0,
            "A sampler fixture must be a program the compiler accepts with no diagnostic of ANY "
            + "severity; got: " + string.Join(" | ", diagnostics));

        var dir = Path.Combine(
            Path.GetTempPath(), "trulic-sampler-match-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        File.WriteAllText(Path.Combine(dir, "fixture.trulic"), source);

        var run = VerifyRunner.Run(dir);
        // A claim row is named for its kind; a `verify` row is named for the
        // function that owns it. Excluding the two claim kinds rather than
        // matching a verify prefix keeps a NEW claim kind from reading as a
        // verify row that was never judged.
        var verifyRows = run.Results
            .Where(r => !r.EntryName.StartsWith("forall_", StringComparison.Ordinal))
            .ToList();
        Assert.True(verifyRows.Count > 0,
            "A sampler fixture must EMIT and COMPILE, evidenced by its happy-path verify row "
            + "running. No verify row ran, so the pipeline stopped before execution; got: "
            + string.Join(" | ", run.Diagnostics.Select(d => $"{d.Severity} {d.Code}: {d.Message}")));
        Assert.All(verifyRows, row => Assert.Equal(VerificationState.Verified, row.State));

        return module;
    }

    /// <summary>
    /// A lowercase name at the top of an arm binds the whole subject (#1241,
    /// D16), and the interpreter reads the arm's body with it bound. The
    /// claim is load-bearing: the arm adds one to what it binds, so a binder
    /// read as anything but the subject fails it.
    /// </summary>
    [Fact]
    public void ATopBinderArm_BindsTheSubject_AndSamples()
    {
        var r = Sample("""
            module Test.TopBinderConjecture

            pure Bump(n: Integer): Integer
              verify "the zero bucket" { (0) == 10 }
              verify "the binder reads the subject" forall (n) where n > -100 && n < 100 {
                (n) == if (n == 0) { 10 } else { n + 1 }
              }
            {
              return match n {
                0 => 10
                m => m + 1
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        // The `where` filter admits 9 of the 50 drawn cases, as in the
        // guarded-arm cells below; each admitted case reads the binder.
        Assert.Equal(9, r.CasesRun);
    }

    /// <summary>The error path: a claim the binder's arm breaks is a
    /// counter-example, so the bound value is the subject and not a guess.</summary>
    [Fact]
    public void ATopBinderArm_FailsAClaimItBreaks()
    {
        var r = Sample("""
            module Test.TopBinderCounterExample

            pure Bump(n: Integer): Integer
              verify "the zero bucket" { (0) == 10 }
              verify "a false claim" forall (n) where n > 0 && n < 100 {
                (n) == n + 2
              }
            {
              return match n {
                0 => 10
                m => m + 1
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void LiteralAndWildcardArms_Sample()
    {
        // The claim restates the match as an `if`, a form the interpreter
        // already read. So the case measures the MATCH: before this change the
        // row was Unverified naming `MatchExpr`.
        var r = Sample("""
            module Test.ScalarMatchConjecture

            pure Bucket(n: Integer): Integer
              verify "the zero bucket" { (0) == 10 }
              verify "the match agrees with the conditional" forall (n) {
                (n) == if (n == 0) { 10 } else { 20 }
              }
            {
              return match n {
                0 => 10
                _ => 20
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.Equal(50, r.CasesRun);
        Assert.Null(r.Declined);
    }

    [Fact]
    public void AFalseClaimOverAMatch_ReportsTheCounterExample()
    {
        // The literal arm is the counter-example, and case 0 is the all-zero
        // smoke case, so the sampler reaches it deterministically.
        var r = Sample("""
            module Test.FalseMatchConjecture

            pure Bucket(n: Integer): Integer
              verify "the zero bucket" { (0) == 10 }
              verify "every input buckets to twenty" forall (n) where n > -10 && n < 10 {
                (n) == 20
              }
            {
              return match n {
                0 => 10
                _ => 20
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("n = 0", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void AGuardedArm_IsTakenOnlyWhereItsGuardHolds()
    {
        // The guard is load-bearing: an interpreter that took the first arm
        // whenever its PATTERN matched would answer 1 for every input, and the
        // claim is false at every n <= 0.
        //
        // The guard reads the subject by the name the DECLARATION gave it.
        // Trulic has no arm-local alias (#601), so `_ when n > 0` is the shape
        // the language has and the shape the emitter lowers.
        var r = Sample("""
            module Test.GuardedArmConjecture

            pure Sign(n: Integer): Integer
              verify "a positive input" { (1) == 1 }
              verify "the guard selects the arm" forall (n) where n > -100 && n < 100 {
                (n) == if (n > 0) { 1 } else { 0 }
              }
            {
              return match n {
                _ when n > 0 => 1
                _ => 0
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        // The `where` filter admits 9 of the 50 drawn cases; the rest are the
        // boundary extremes it excludes. Pinned from the run.
        Assert.Equal(9, r.CasesRun);
    }

    [Fact]
    public void AnArmBody_ReadsTheSubjectByItsDeclaredName()
    {
        // Trulic has no identifier BINDING pattern, so an arm reads the subject
        // by the name its declaration gave it. `n` is read in the wildcard
        // arm's body: an interpreter that shadowed or dropped the enclosing
        // environment would raise `unbound` and report Unverified.
        var r = Sample("""
            module Test.ArmBodyScopeConjecture

            pure Step(n: Integer): Integer
              verify "the wildcard arm" { (3) == 4 }
              verify "the arm body reads the subject" forall (n) where n > -100 && n < 100 {
                (n) == if (n == 0) { 100 } else { n + 1 }
              }
            {
              return match n {
                0 => 100
                _ => n + 1
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        // The `where` filter admits 9 of the 50 drawn cases; the rest are the
        // boundary extremes it excludes. Pinned from the run.
        Assert.Equal(9, r.CasesRun);
    }

    [Fact]
    public void ABlockBodiedArm_EvaluatesThroughTheBlock()
    {
        // A block-bodied arm exists only in a STATEMENT-shaped match: the
        // analyzer rejects one in an expression-position match
        // (ExpressionPositionMatchAnalyzerTests.BlockBodiedArm_InExpressionPosition_IsRejected).
        // So this case also drives the statement-position match itself.
        var r = Sample("""
            module Test.BlockArmConjecture

            pure Route(n: Integer): Integer
              verify "the literal arm" { (1) == 10 }
              verify "the block arms agree with the conditional" forall (n) where n > -100 && n < 100 {
                (n) == if (n == 1) { 10 } else { 20 }
              }
            {
              match n {
                1 => { return 10; }
                _ => { return 20; }
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        // The `where` filter admits 9 of the 50 drawn cases; the rest are the
        // boundary extremes it excludes. Pinned from the run.
        Assert.Equal(9, r.CasesRun);
    }

    [Fact]
    public void AUnionBinding_IsRefusedBeforeTheInterpreterRuns()
    {
        // The sampler draws Integer, Decimal and Boolean. A union
        // is none of those, so the row is refused at the BINDING with the
        // generator named — the interpreter never runs and the match is never
        // reached. This is the disagreement with the symbolic tier that item 11
        // does not close, and it is closed by writing a generator.
        var r = Sample("""
            module Test.UnionMatchConjecture

            union Colour {
              Red
              Green
            }

            pure Rank(c: Colour): Integer
              verify "red" { (Colour.Red) == 1 }
              verify "a union subject" forall (c) {
                (c) == 1
              }
            {
              return match c {
                Red => 1
                Green => 2
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Equal(ConjectureSampler.Decline.BindingDomain, r.Declined);
        Assert.Contains("`Colour`", r.Detail, StringComparison.Ordinal);
        Assert.Equal(0, r.CasesRun);
    }

    [Fact]
    public void ATypeUnionBinding_IsRefusedAtTheBinding_AsAnInlineUnionIs()
    {
        // #1241, D8: a union that lists types as its cases is a union to this
        // tier as well. No generator draws a value of it, so the row is refused
        // at the binding with the union named, and nothing is guessed.
        var r = Sample("""
            module Test.TypeUnionConjecture

            shape Card {
              Number: Integer
            }

            shape Invoice {
              Total: Integer
            }

            union Pay(Card, Invoice)

            pure Amount(p: Pay): Integer
              verify "a card" { (Card { Number: 1 }) == 1 }
              verify "a union subject" forall (p) {
                (p) >= 0
              }
            {
              return match p {
                Card c => c.Number
                Invoice i => i.Total
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Equal(ConjectureSampler.Decline.BindingDomain, r.Declined);
        Assert.Contains("`Pay`", r.Detail, StringComparison.Ordinal);
        Assert.Equal(0, r.CasesRun);
    }

    [Theory]
    [InlineData("(n) == if (n == -1) { 5 } else { 7 }", ConjectureSampler.Outcome.Verified)]
    [InlineData("(n) == 7", ConjectureSampler.Outcome.Failed)]
    public void ANegativeLiteralPattern_Discharges(string claim, ConjectureSampler.Outcome expected)
    {
        var r = Sample($$"""
            module Test.UnreadPatternConjecture

            pure Pick(n: Integer): Integer
              verify "the negative arm" { (-1) == 5 }
              verify "a negative literal pattern" forall (n) {
                {{claim}}
              }
            {
              return match n {
                -1 => 5
                _ => 7
              };
            }
            """);

        Assert.Equal(expected, r.Outcome);
        Assert.InRange(r.CasesRun, expected == ConjectureSampler.Outcome.Verified ? 50 : 1, 50);
        Assert.Null(r.Declined);
    }

    [Fact]
    public void AComparisonPatternThisTierDoesNotRead_NamesTheForm()
    {
        var r = Sample("""
            module Test.UnreadPatternConjecture

            pure Pick(n: Integer): Integer
              verify "zero" { (0) == 1 }
              verify "comparison pattern" forall (n) {
                (n) == if (n >= 0) { 1 } else { 0 }
              }
            {
              return match n {
                >= 0 => 1
                _ => 0
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Unverified, r.Outcome);
        Assert.Contains("match arm pattern `BinaryExpr`", r.Detail, StringComparison.Ordinal);
        Assert.Null(r.Declined);
    }

    /// <summary>
    /// A match over a rejecting call (the handling form, language reference
    /// §4.2) is Unverified with the form named. This interpreter reads a
    /// rejection as a rejected sample, so a kind arm would never run and the
    /// claim would pass over the inputs that reach it.
    /// </summary>
    [Fact]
    public void AMatchOverARejectingCall_NamesTheForm()
    {
        var r = Sample("""
            module Test.HandlingFormConjecture

            error MathError {
              DivideByZero
            }

            pure Predecessor(n: Integer): Integer
              rejects MathError
              check n > 0 rejects MathError.DivideByZero
              verify "counts down" {
                (4) == 3
                (0) rejects MathError.DivideByZero
              }
            {
              return n - 1;
            }

            pure PredecessorOr(n: Integer): Integer
              verify "the literal arm" { (4) == 30 }
              verify "the kind arm" { (0) == -1 }
              verify "the binding arm" { (2) == 1 }
              verify "never below minus one" forall (n) where n > -10 && n < 10 {
                (n) >= -1
              }
            {
              return match Predecessor(n) {
                3 => 30
                DivideByZero => -1
                previous => previous
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Unverified, r.Outcome);
        Assert.Contains(
            "match over a rejecting call, whose arms name the kinds of `MathError`",
            r.Detail, StringComparison.Ordinal);
        Assert.Null(r.Declined);
    }

    /// <summary>
    /// A match over a rejecting civil conversion is the handling form too, and
    /// is named as one. The sampler reads the tree as written here, so it asks
    /// the rewriter which matches are the form rather than deciding itself.
    /// </summary>
    [Fact]
    public void AMatchOverARejectingConversion_NamesTheForm()
    {
        var r = Sample("""
            module Test.ConversionConjecture

            pure Shifted(n: Integer): Integer
              verify "the skipped hour" { (5) == -1 }
              verify "never below minus one" forall (n) where n > -10 && n < 10 {
                (n) >= -1
              }
            {
              return match LocalDateTime("2024-03-31T02:30:00").at(Zone.Of("Europe/Stockholm")) {
                SkippedByDaylightSaving => -1
                AmbiguousByDaylightSaving => -1
                _ => n
              };
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Unverified, r.Outcome);
        Assert.Contains(
            "match over a rejecting call, whose arms name the kinds of `DaylightSavingFault`",
            r.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// A match over a callee that both rejects and emits is not the handling
    /// form (language reference §4.2), so it is not named as one.
    /// </summary>
    [Fact]
    public void AMatchOverARejectingAndEmittingCall_DoesNotNameTheForm()
    {
        var r = Sample("""
            module Test.BothConjecture

            error MathError {
              Bad(Why: String)
            }

            union Ping {
              Pinged(N: Integer)
            }

            pure Both(n: Integer): Integer
              rejects MathError
              check n >= 0 rejects MathError.Bad("negative")
              verify "pings and doubles" {
                (2) == 4 emits [Ping.Pinged { N: 2 }]
                (-1) rejects MathError.Bad
              }
            {
              emit Ping.Pinged { N: n };
              return n * 2;
            }

            pure Host(n: Integer): Integer
              rejects MathError
              check n > -100 rejects MathError.Bad("too low")
              verify "answers" {
                (2) == 1 emits [Ping.Pinged { N: 2 }]
                (-1) rejects MathError.Bad
                (-200) rejects MathError.Bad
              }
              verify "zero or one" forall (n) where n >= 0 && n < 10 {
                (n) <= 1
              }
            {
              return match Both(n) {
                4 => 1
                _ => 0
              };
            }
            """);

        Assert.DoesNotContain("match over a rejecting call", r.Detail ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// The gate, driven. This fixture is the one an earlier revision of this
    /// suite sampled and pinned <c>Verified</c> over: a bare identifier arm,
    /// which Trulic reads as a SPECIFIC VALUE rather than as a catch-all. It
    /// emits a warning and then fails to compile, and a gate reading
    /// <c>Severity == Error</c> off <c>SemanticAnalyzer</c> sees neither.
    /// </summary>
    /// <remarks>
    /// Without a case like this the gate is an unfalsifiable surface: it would
    /// read the same whether it checked anything or not.
    /// </remarks>
    [Fact]
    public void TheGate_RejectsAFixtureTheEmitterCannotLower()
    {
        const string UnclosedLiteralArms = """
            module Test.UnclosedLiteralArms

            pure Step(n: Integer): Integer
              verify "the zero arm" { (0) == 100 }
              verify "the one arm" { (1) == 2 }
              verify "every input has an arm" forall (n) where n > -100 && n < 100 {
                (n) == if (n == 0) { 100 } else { 2 }
              }
            {
              return match n {
                0 => 100
                1 => 2
              };
            }
            """;

        // The analysis half fires first, and its ONLY diagnostic is the
        // WARNING a severity-filtered gate would have passed.
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(UnclosedLiteralArms)]).Diagnostics;
        var warning = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal(DiagnosticCodes.NonExhaustiveValueMatch, warning.Code);

        var rejected = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Gate(UnclosedLiteralArms));
        Assert.Contains("TRULIC2102", rejected.Message, StringComparison.Ordinal);
        Assert.Contains("Warning", rejected.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The gate's PIPELINE half, driven on its own. A total arm after a pair
    /// that already exhausts its variant passes analysis at every severity,
    /// and the host refuses the unreachable arm (CS8510, #990). So this
    /// fixture reaches the second half, and only the second half can reject
    /// it. A comparison arm over a parameter served here until TRULIC2158
    /// refused it (#880, #1241).
    /// </summary>
    [Fact]
    public void TheGate_RejectsAFixtureThatPassesAnalysisAndFailsToEmit()
    {
        const string TotalArmAfterAnExhaustivePair = """
            module Test.TotalArmAfterAnExhaustivePair

            union Flag {
              On(V: Boolean)
              Off
            }

            pure Read(f: Flag): Integer
              verify "each arm" {
                (Flag.On(true)) == 1
                (Flag.On(false)) == 2
                (Flag.Off) == 0
              }
            {
              return match f {
                On { V: true } => 1
                On { V: false } => 2
                On { V: v } => 3
                Off => 0
              };
            }
            """;

        // The analysis half is silent on this one, which is what makes it a
        // drive of the pipeline half rather than a repeat of the case above.
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(TotalArmAfterAnExhaustivePair)]).Diagnostics);

        var rejected = Assert.ThrowsAny<Xunit.Sdk.XunitException>(
            () => Gate(TotalArmAfterAnExhaustivePair));
        Assert.Contains("must EMIT and COMPILE", rejected.Message, StringComparison.Ordinal);
    }
}
