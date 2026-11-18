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

namespace Trulic.Verification.Tests;

/// <summary>
/// The two tiers that judge a guarded match agree on who answers it (#605).
/// TRULIC2097 leaves a guarded match to the guard-cover proof only where the
/// proof answers, so a match that passes analysis without
/// TRULIC2097 must get a <c>Verified</c> or <c>Failed</c> row from
/// <c>trulic compile</c>, never a <c>Refused</c> row or no row at all. The
/// guarded matches are counted from the parse alone, independent of both tiers.
/// </summary>
public class GuardCoverAgreementTests : IDisposable
{
    private readonly string _tempDir;

    public GuardCoverAgreementTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-guard-cover-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    /// <summary>Each fixture, and whether TRULIC2097 leaves it to the proof.
    /// Both sides are listed, so the population cannot shrink to the shapes
    /// that keep TRULIC2097: every pattern and guard form on the allow-list of
    /// <c>MatchArmSubsumption.GuardCoverFormDecline</c> is left to the proof
    /// somewhere below, and a form just past each list keeps TRULIC2097.</summary>
    public static TheoryData<string, bool, string> Fixtures() => new()
    {
        { "uncovered-integer", true, """
            pure F(n: Integer): Integer
              verify "positive" { (3) == 1 }
            {
              return match n {
                _ when n > 0 => 1
                _ when n < 0 => 0
              };
            }
            """ },
        { "total-integer", true, """
            pure F(n: Integer): Integer
              verify "positive" { (3) == 1 }
            {
              return match n {
                _ when n >= 0 => 1
                _ when n < 0 => 0
              };
            }
            """ },
        { "literal-and-guard", true, """
            pure F(n: Integer): Integer
              verify "one" { (1) == 1 }
            {
              return match n {
                1 => 1
                _ when n > 5 => 9
              };
            }
            """ },
        { "negative-decimal-literal-and-guard", true, """
            pure F(d: Decimal): Integer
              verify "negative" { (-1.5) == 1 }
            {
              return match d {
                -1.5 => 1
                _ when d != -1.5 => 0
              };
            }
            """ },
        { "negative-integer-literal-and-guard", true, """
            pure F(n: Integer): Integer
              verify "negative" { (-1) == 1 }
            {
              return match n {
                -1 => 1
                _ when n != -1 => 0
              };
            }
            """ },
        { "lambda", true, """
            pure F(ns: List<Integer>, n: Integer): List<Integer>
              verify "keeps" { ([1, 2], 3) == [1, 2] }
            {
              return ns.filter(x => match n {
                _ when n > 0 => true
                _ when n < 0 => false
              });
            }
            """ },
        { "union-payload-guards", true, """
            union Reading {
              Sensor(Value: Integer)
              Missing
            }
            pure F(rs: List<Reading>): Integer
              verify "counts" {
                ([Reading.Sensor { Value: 1 }, Reading.Missing]) == 1
                ([Reading.Sensor { Value: 0 }]) == 0
              }
            {
              return rs.filter(r => match r {
                Sensor(v) when v > 0 => true
                Sensor(v) when v <= 0 => false
                Missing when true => false
              }).Length;
            }
            """ },
        { "alias-check", true, """
            error AE { Bad }
            type Even: Integer
              check match value {
                0 => true
                _ when value > 0 => true
              } rejects AE.Bad
            """ },
        { "decimal-comparison", true, """
            pure F(d: Decimal): Integer
              verify "big" { (2.0) == 1 }
            {
              return match d {
                _ when d > 0.5 => 1
                _ when d <= 0.5 => 0
              };
            }
            """ },
        { "decimal-literal-past-28-digits", true, """
            pure F(d: Decimal): Integer
              verify "big" { (2.0) == 1 }
            {
              return match d {
                _ when d > 0.00000000000000000000000000001 => 1
                _ when d <= 0.0 => 0
              };
            }
            """ },
        { "integer-arithmetic", false, """
            pure F(k: Integer): Integer
              verify "five" { (5) == 1 }
            {
              return match k {
                _ when k + 1 > k => 1
                _ when k < 0 => 0
              };
            }
            """ },
        { "decimal-arithmetic", true, """
            pure F(d: Decimal): Integer
              verify "big" { (2.0) == 1 }
            {
              return match d {
                _ when d * 0.1 * 10.0 == d => 1
                _ when d < 0.0 => 0
              };
            }
            """ },
        { "integer-connectives", true, """
            pure F(k: Integer): Integer
              verify "signs" {
                (5) == 1
                (-5) == 0
              }
            {
              return match k {
                _ when k > -1 && !(k == 3) => 1
                _ when k <= 0 || k == 3 => 0
              };
            }
            """ },
        { "named-payload-binding", true, """
            union Reading {
              Sensor(Value: Integer)
              Missing
            }
            pure F(r: Reading): Integer
              verify "positive" {
                (Reading.Sensor { Value: 2 }) == 1
                (Reading.Missing) == 0
              }
            {
              return match r {
                Sensor { Value: v } when v > 0 => 1
                Sensor { Value: v } when v <= 0 => 0
                Reading.Missing => 0
              };
            }
            """ },
        { "boolean-payload-binding", true, """
            union Switch {
              Lit(On: Boolean)
              Off
            }
            pure F(s: Switch): Integer
              verify "lit" {
                (Switch.Lit { On: true }) == 1
                (Switch.Off) == 0
              }
            {
              return match s {
                Lit(b) when b => 1
                Lit(b) when !b => 0
                Off => 0
              };
            }
            """ },
        { "decimal-division", false, """
            pure F(d: Decimal): Integer
              verify "big" { (2.0) == 1 }
            {
              return match d {
                _ when d / 2.0 > 0.5 => 1
                _ when d / 2.0 <= 0.5 => 0
              };
            }
            """ },
        { "enum-member-pattern", false, """
            enum Color { Red, Green }
            pure F(c: Color): Integer
              verify "red" { (Color.Red) == 1 }
            {
              return match c {
                Red when true => 1
                Green => 2
              };
            }
            """ },
        { "payload-literal-subpattern", false, """
            union Reading {
              Sensor(Value: Integer)
              Missing
            }
            pure F(r: Reading): Integer
              verify "one" {
                (Reading.Sensor { Value: 1 }) == 1
                (Reading.Missing) == 0
              }
            {
              return match r {
                Sensor(1) when true => 1
                Sensor(v) when v != 1 => 0
                Missing => 0
              };
            }
            """ },
        { "comparison-pattern", false, """
            pure F(n: Integer): Integer
              verify "big" { (9) == 1 }
            {
              return match n {
                > 5 when n < 100 => 1
                _ when n <= 5 => 0
              };
            }
            """ },
        { "union-equality-guard", false, """
            union DocStatus {
              Draft
              Active
            }
            pure F(d: DocStatus): Integer
              verify "draft" { (DocStatus.Draft) == 0 }
            {
              return match d {
                Draft => 0
                Active when d == d => 1
              };
            }
            """ },
        { "refined-payload-binding", false, """
            error CE { Bad }
            type Code: String
              check value == "x" rejects CE.Bad
            union Tagged {
              A(Label: Code)
              B
            }
            pure F(t: Tagged): Integer
              verify "b" {
                (Tagged.B) == 0
                (Tagged.A { Label: Code("x") }) == 1
              }
            {
              return match t {
                A(x) when true => 1
                B => 0
              };
            }
            """ },
        { "string-payload-binding", false, """
            union Label {
              Named(Text: String)
              Blank
            }
            pure F(l: Label): Integer
              verify "a" {
                (Label.Named { Text: "a" }) == 1
                (Label.Blank) == 0
              }
            {
              return match l {
                Named(t) when t == "a" => 1
                Named(t) when t != "a" => 0
                Blank => 0
              };
            }
            """ },
        { "guard-calls-a-function", false, """
            pure G(n: Integer): Boolean
              verify "pos" { (1) == true }
            {
              return n > 0;
            }
            pure F(n: Integer): Integer
              verify "pos" { (1) == 1 }
            {
              return match n {
                _ when G(n) => 1
                _ when n <= 0 => 0
              };
            }
            """ },
        { "guard-reads-another-name", true, """
            pure F(n: Integer, p: Boolean): Integer
              verify "one" { (1, false) == 1 }
            {
              return match n {
                1 => 1
                _ when p => 9
              };
            }
            """ },
        { "guard-reads-a-string-name", false, """
            pure F(n: Integer, p: String): Integer
              verify "one" { (1, "n") == 1 }
            {
              return match n {
                1 => 1
                _ when p == "y" => 9
              };
            }
            """ },
        { "integer-width", true, """
            pure F(k: Integer): Integer
              verify "one" { (1) == 1 }
            {
              return match k {
                _ when k <= 9223372036854775807 => 1
              };
            }
            """ },
        { "union-alias-number-guard", true, """
            union DocStatus {
              Draft
              Active
            }
            type Doc: DocStatus
            pure F(d: Doc, n: Integer): Integer
              verify "draft" {
                (DocStatus.Draft, 1) == 0
                (DocStatus.Active, 1) == 1
              }
            {
              return match d {
                Draft => 0
                Active when n > 0 => 1
                Active when n <= 0 => 2
              };
            }
            """ },
        { "guard-name-read-elsewhere", false, """
            pure F(n: Integer, p: Boolean): Integer
              verify "one" { (1, false) == 2 }
            {
              let q = if (p) { 1 } else { 2 };
              return q + match n {
                1 => 0
                _ when p => 9
              };
            }
            """ },
        { "guard-name-alias", true, """
            error RE { Bad }
            type Small: Integer
              check value >= 1 && value <= 3 rejects RE.Bad
            pure F(n: Integer, m: Small): Integer
              verify "rows" {
                (1, Small(1)) == 1
                (5, Small(2)) == 9
              }
            {
              return match n {
                1 => 1
                _ when m > 1 => 9
                _ when m <= 1 => 0
              };
            }
            """ },
        { "alias-check-the-proof-cannot-state", false, """
            error RE { Bad }
            type Half: Integer
              check value / 2 >= 0 rejects RE.Bad
            pure F(n: Half, p: Boolean): Integer
              verify "one" { (Half(1), true) == 1 }
            {
              return match n {
                1 => 1
                _ when p => 9
              };
            }
            """ },
        { "hexadecimal-literal-guard", false, """
            pure F(n: Integer): Integer
              verify "rows" {
                (255) == 1
                (3) == 0
              }
            {
              return match n {
                _ when n == 0xFF => 1
                _ when n != 0xFF => 0
              };
            }
            """ },
        { "path-guard", false, """
            pure F(n: Integer): Integer
              verify "big" { (9) == 1 }
            {
              if (n > 5) {
                return match n {
                  _ when n > 7 => 1
                };
              }
              return 0;
            }
            """ },
        { "entry-check", false, """
            error KE { Bad }
            pure F(n: Integer): Integer
              check n > 0 rejects KE.Bad
              verify "big" { (9) == 1 }
            {
              return match n {
                _ when n > 7 => 1
              };
            }
            """ },
        { "alias-subject", true, """
            error RE { Bad }
            type Small: Integer
              check value >= 1 && value <= 3 rejects RE.Bad
            pure F(n: Small): Integer
              verify "one" { (1) == 1 }
            {
              return match n {
                1 => 1
                _ when n > 2 => 9
              };
            }
            """ },
        { "union-alias-subject", false, """
            union DocStatus {
              Draft
              Active
            }
            type Doc: DocStatus
            pure F(d: Doc): Integer
              verify "draft" { (DocStatus.Draft) == 0 }
            {
              return match d {
                Draft => 0
                Active when d == d => 1
              };
            }
            """ },
        { "payload-binding-subject", false, """
            union Box {
              Empty
              Full(Count: Integer)
            }
            pure F(b: Box): Integer
              verify "empty" { (Box.Empty) == 0 }
            {
              return match b {
                Empty => 0
                Full(k) => match k {
                  1 => 1
                  _ when k > 5 => 9
                }
              };
            }
            """ },
        { "dead-duplicate-control", true, DeadDuplicateSource(duplicate: false) },
        { "dead-duplicate", true, DeadDuplicateSource(duplicate: true) },
        { "subject-read-elsewhere", false, """
            pure F(n: Integer): Integer
              verify "positive" { (3) == 4 }
            {
              let m = n + 1;
              return m + match n {
                _ when n > 0 => 0
                _ when n < 0 => 1
              };
            }
            """ },
    };

    [Fact]
    public void TheAgreementPopulation_CoversBothOwners()
    {
        Assert.Equal(39, Fixtures().Count);
        Assert.Equal(21, Fixtures().Count(row => row[1] is true));
        Assert.Equal(18, Fixtures().Count(row => row[1] is false));
    }

    /// <summary>
    /// A total guarded match over <c>Slot</c>, and the same match with a dead
    /// duplicate case (<c>Hold(Sink(3))</c> after <c>Hold(k)</c>, TRULIC2086)
    /// that the emitter drops. Guard-cover eligibility reads the arms the
    /// emitter keeps, as the proof's coverage does, so the duplicate's
    /// pattern does not take the match away from the proof.
    /// </summary>
    private static string DeadDuplicateSource(bool duplicate) => $$"""
        union Slot {
          Hold(N: Integer)
          Free
        }
        pure Sink(n: Integer): Integer
          verify "identity" { (3) == 3 }
        {
          return n;
        }
        pure Pick(s: Slot): Integer
          verify "free" { (Slot.Free) == 2 }
        {
          return match s {
            Hold(k) => 1{{(duplicate ? Environment.NewLine + "    Hold(Sink(3)) => 99" : "")}}
            Free when true => 2
          };
        }
        """;

    /// <summary>The whole analysis answer for the pair: the control is clean,
    /// and the duplicate is only TRULIC2086, with no TRULIC2097 or locked
    /// TRULIC2077 beside it; the proof answers both Verified.</summary>
    [Theory]
    [InlineData(false, new string[0])]
    [InlineData(true, new[] { DiagnosticCodes.RedundantVariantMatchArm })]
    public void ADeadDuplicateArm_LeavesTheGuardCoverToTheProof(bool duplicate, string[] codes)
    {
        var source = "module Agree.GuardDead" + Environment.NewLine + Environment.NewLine + DeadDuplicateSource(duplicate);
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.Equal(codes, analysis.Diagnostics
            .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .Select(d => d.Code));
        Assert.Equal(VerificationState.Verified, TheProofsAnswer("guard-dead", source));
    }

    [Theory]
    [InlineData("true", VerificationState.Verified)]
    [InlineData("false", VerificationState.Failed)]
    public void AGuardedUnionMatch_UsesTheProofsCoverageAnswer(string guard, VerificationState expected)
    {
        var source = $$"""
            module Agree.UnionCoverage
            union State { A, B }
            pure Pick(s: State): Integer
              verify "a" { (State.A) == 1 }
            {{(expected == VerificationState.Verified ? """  verify "b" { (State.B) == 2 }""" : "")}}
            {
              return match s {
                A => 1
                B when {{guard}} => 2
              };
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        File.WriteAllText(Path.Combine(_tempDir, "union.trulic"), source);
        var run = VerifyRunner.Run(_tempDir);
        if (expected == VerificationState.Verified)
            Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(expected, Assert.Single(run.Results,
            r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards).State);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void AGuardedMatchTRULIC2097LeavesToTheProof_GetsTheProofsAnswer(
        string name, bool leftToTheProof, string declarations)
    {
        var source = $"module Agree.{string.Concat(name.Split('-').Select(w => char.ToUpperInvariant(w[0]) + w[1..]))}\n\n{declarations}";
        File.WriteAllText(Path.Combine(_tempDir, name + ".trulic"), source);
        var guardedMatches = CountGuardedMatches(TrulicParser.Parse(source));
        Assert.True(guardedMatches > 0);

        var run = VerifyRunner.Run(_tempDir);
        var variantErrors = run.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch).ToList();
        var expectedVariantErrors = name is "union-alias-subject" or "enum-member-pattern"
            or "refined-payload-binding" or "payload-literal-subpattern"
            or "string-payload-binding" or "union-equality-guard" ? 1 : 0;
        Assert.Equal(expectedVariantErrors, variantErrors.Count);
        Assert.All(variantErrors, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Empty(run.Diagnostics
            .Where(d => IsErrorBesidesUntakenOutcomes(d)
                && d.Code is not (DiagnosticCodes.GuardedArmCannotCloseMatch
                    or DiagnosticCodes.NonExhaustiveVariantMatch))
            .Select(d => $"{d.Code}: {d.Message}"));
        var refusals = run.Diagnostics.Count(d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.Equal(leftToTheProof, refusals == 0);
        if (!leftToTheProof)
            return;

        Assert.DoesNotContain(run.Diagnostics, d => d.Code is
            DiagnosticCodes.NonExhaustiveValueMatch or DiagnosticCodes.NonExhaustiveVariantMatch);

        var answers = run.Results
            .Where(r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards)
            .Select(r => r.State)
            .ToList();
        Assert.Equal(guardedMatches, answers.Count);
        Assert.All(answers, state => Assert.Contains(state, new[] { VerificationState.Verified, VerificationState.Failed }));
    }

    /// <summary>
    /// The proof reads what bounds the guarded names, so its answer is the run's
    /// answer. The #605 repro is total because the alias check holds the subject
    /// to 1 or 2; widen the check to 3 and the same arms miss 3 when <c>p</c> is
    /// false. An <c>Integer</c> is always at or below 9223372036854775807, and
    /// not always below 3000000000.
    /// </summary>
    [Theory]
    [InlineData("issue-605", "type Small: Integer\n  check value >= 1 && value <= 2 rejects RE.Bad", "Small", true)]
    [InlineData("issue-605-wider", "type Small: Integer\n  check value >= 1 && value <= 3 rejects RE.Bad", "Small", false)]
    public void TheProofReadsTheAliasCheck(string name, string alias, string subjectType, bool total)
    {
        var source = $$"""
            module Agree.Bounds
            error RE { Bad }
            {{alias}}
            pure F(s: {{subjectType}}, p: Boolean): String
              verify "one" { (1, true) == "one" }
              verify "two" { (2, true) == "two" }
            {
              return match s {
                1 => "one"
                2 => "two"
                _ when p => "other"
              };
            }
            """;
        Assert.Equal(total ? VerificationState.Verified : VerificationState.Failed, TheProofsAnswer(name, source));
    }

    [Theory]
    [InlineData("literal-cover", "1 => 10\n    2 => 20", VerificationState.Verified)]
    [InlineData("literal-near-miss", "1 => 10", VerificationState.Failed)]
    public void AnUnguardedLiteralMatchOverARefinedSubject_IsAnsweredByTheProof(
        string name, string arms, VerificationState expected)
    {
        var source = $$"""
            module Agree.RefinedLiteral
            error RE { Bad }
            type Small: Integer
              check value >= 1 && value <= 2 rejects RE.Bad
            pure F(s: Small): Integer
              verify "one" { (1) == 10 }
            {
              return match s {
                {{arms}}
              };
            }
            """;
        File.WriteAllText(Path.Combine(_tempDir, name + ".trulic"), source.ReplaceLineEndings("\n"));
        var run = VerifyRunner.Run(_tempDir);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveValueMatch);
        Assert.Equal(expected,
            Assert.Single(run.Results, r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards).State);
    }

    [Theory]
    [InlineData("integer-below-three-billion", "k < 3000000000", false)]
    [InlineData("integer-at-or-below-the-maximum", "k <= 9223372036854775807", true)]
    public void TheProofReadsTheIntegerWidth(string name, string guard, bool total)
    {
        var source = $$"""
            module Agree.Width
            pure F(k: Integer): Integer
              verify "one" { (1) == 1 }
            {
              return match k {
                _ when {{guard}} => 1
              };
            }
            """;
        Assert.Equal(total ? VerificationState.Verified : VerificationState.Failed, TheProofsAnswer(name, source));
    }

    [Theory]
    [InlineData("negative-integer", "Integer", "n", "-1", "1")]
    [InlineData("negative-decimal", "Decimal", "d", "-1.5", "1.5")]
    public void ASignedLiteralGuardCover_DistinguishesTheNamedValueFromItsPositiveTwin(
        string name, string type, string parameter, string negative, string positive)
    {
        string Source(string guard) => $$"""
            module Agree.SignedLiteral
            pure F({{parameter}}: {{type}}): Integer
              verify "negative" { ({{negative}}) == 1 }
            {
              return match {{parameter}} {
                {{negative}} => 1
                _ when {{parameter}} != {{guard}} => 0
              };
            }
            """;

        Assert.Equal(VerificationState.Verified, TheProofsAnswer(name, Source(negative)));
        Assert.Equal(VerificationState.Failed, TheProofsAnswer(name, Source(positive)));
    }

    /// <summary>
    /// A variant arm qualified by the module, by the import's alias or by an
    /// alias of the union names the subject's union declaration, so the proof
    /// answers it as it answers the bare arm.
    /// </summary>
    [Theory]
    [InlineData("import Alpha.Lib as L { Ev }", "Ev", "L.Ev.Payload", "L.Ev.Empty")]
    [InlineData("import Alpha.Lib", "Ev", "Alpha.Lib.Ev.Payload", "Alpha.Lib.Ev.Empty")]
    [InlineData("import Alpha.Lib", "EvAlias", "EvAlias.Payload", "EvAlias.Empty")]
    public void AQualifiedVariantArm_GetsTheProofsAnswer(
        string importLine, string subjectType, string payload, string empty)
    {
        File.WriteAllText(Path.Combine(_tempDir, "lib.trulic"), """
            module Alpha.Lib

            union Ev {
              Payload(Value: Integer)
              Empty
            }

            type EvAlias: Ev
            """);
        var source = $$"""
            module Beta.App

            {{importLine}}

            pure F(e: {{subjectType}}): Integer
              verify "rows" {
                (Ev.Payload(2)) == 1
                (Ev.Empty) == 0
              }
            {
              return match e {
                {{payload}}(v) when v > 0 => 1
                {{payload}}(v) when v <= 0 => 2
                {{empty}} => 0
              };
            }
            """;
        Assert.Equal(VerificationState.Verified, TheProofsAnswer("app", source));
    }

    /// <summary>
    /// An error other than an untaken outcome (TRULIC3005). These fixtures pin
    /// the exhaustiveness proof's answer, and several hold a genuine gap no row
    /// can take without failing, so the rows' reach is not what they measure;
    /// the outcome obligation is <c>OutcomeObligationTests</c>'.
    /// </summary>
    private static bool IsErrorBesidesUntakenOutcomes(Diagnostic d) =>
        d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.UntakenOutcome;

    private VerificationState TheProofsAnswer(string name, string source)
    {
        File.WriteAllText(Path.Combine(_tempDir, name + ".trulic"), source);
        var run = VerifyRunner.Run(_tempDir);
        Assert.Empty(run.Diagnostics
            .Where(IsErrorBesidesUntakenOutcomes)
            .Select(d => $"{d.Code}: {d.Message}"));
        return Assert.Single(run.Results, r => r.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards).State;
    }

    /// <summary>The fixtures hold code only in function bodies and alias
    /// <c>check</c> clauses, so those are the roots counted from.</summary>
    private static int CountGuardedMatches(ModuleDecl module) =>
        module.Declarations.OfType<FunctionDecl>().Select(f => (AstNode?)f.Body)
            .Concat(module.Declarations.OfType<TypeAliasDecl>().SelectMany(a => a.Checks).Select(c => (AstNode?)c.Condition))
            .Sum(CountGuardedMatches);

    private static int CountGuardedMatches(AstNode? node) =>
        node is null ? 0
        : (node is MatchExpr match && match.Arms.Any(arm => arm.Guard is not null) ? 1 : 0)
          + AstWalk.Children(node).Sum(CountGuardedMatches);
}
