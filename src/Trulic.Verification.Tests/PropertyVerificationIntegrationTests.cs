using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification.Smt;
using Xunit;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Tests;

/// <summary>
/// End-to-end integration: a <c>.trulic</c> source carrying <c>verify</c>
/// blocks, with and without <c>forall</c>, must flow through
/// <see cref="VerifyRunner"/> and surface one
/// <see cref="VerificationResult"/> per attached claim, with the four-state
/// outcome from ADR-0002 reflected on each.
/// </summary>
public class PropertyVerificationIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public PropertyVerificationIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-prop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    private void WriteSource(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_tempDir, fileName), content);

    [Fact]
    public void ASetLiteralInAClaimCanRunOnASampledInteger()
    {
        WriteSource("Items.trulic", """
            module Test.Items
            pure Includes(items: Set<Integer>, n: Integer): Boolean {
              return items.contains(n)
              verify "hit" { (Set<Integer> { 1 }, 1) == true }
              verify "membership" forall (n) { (Set<Integer> { n }, n) == true }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        Assert.Empty(run.Analysis!.Diagnostics);
        var claim = Assert.Single(run.Results, VerificationStatePolicy.IsForall);
        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.True(claim.SampledCases > 0, claim.Message);
    }

    [Fact]
    public void SetLengthRetainsTheHostSizeBounds()
    {
        WriteSource("Items.trulic", """
            module Test.Items
            pure Count(items: Set<Integer>): Integer {
              return items.Length
              verify "pair" { (Set<Integer> { 1, 2 }) == 2 }
              verify "nonnegative" forall (items) { (items) >= 0 }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        Assert.Empty(run.Analysis!.Diagnostics);
        var claim = Assert.Single(run.Results, VerificationStatePolicy.IsForall);
        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.Null(claim.SampledCases);
    }

    [Theory]
    [InlineData("items.union(items).Length", "2", "union")]
    [InlineData("items.Values.Length", "2", "Values")]
    [InlineData("items.remove(2).Length", "1", "remove")]
    public void SetsReportTheLimitsOfBothProofAndSampling(string body, string expected, string member)
    {
        WriteSource("Items.trulic", $$"""
            module Test.Items
            pure Count(items: Set<Integer>): Integer {
              return {{body}}
              verify "pair" { (Set<Integer> { 1, 2 }) == {{expected}} }
              verify "nonnegative" forall (items) { (items) >= 0 }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        Assert.Empty(run.Analysis!.Diagnostics);
        var claim = Assert.Single(run.Results, VerificationStatePolicy.IsForall);
        Assert.Equal(VerificationState.Refused, claim.State);
        Assert.Equal(0, claim.SampledCases);
        Assert.Equal($"`{member}` is refused: the proof model does not encode set operations (ADR-0028); "
            + "the sampler did not answer either: binding `items` is of type `Set` for which no generator exists yet",
            claim.Message);
    }

    [Theory]
    [InlineData("items.groupBy(x => x).Length", "2", "groupBy")]
    [InlineData("items.concat(items).Length", "4", "concat")]
    public void ListOperations_KeepTheProofBoundary(string body, string expected, string member)
    {
        WriteSource("Items.trulic", $$"""
            module Test.Items
            pure Count(items: List<Integer>): Integer {
              return {{body}}
              verify "pair" { ([1, 2]) == {{expected}} }
              verify "nonnegative" forall (items) { (items) >= 0 }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        Assert.Empty(run.Analysis!.Diagnostics);
        var claim = Assert.Single(run.Results, VerificationStatePolicy.IsForall);
        Assert.Equal(VerificationState.Refused, claim.State);
        Assert.Equal(0, claim.SampledCases);
        Assert.Equal($"`{member}` is refused: {SmtExprEncoder.RefusalReasonFor(member)}; "
            + "the sampler did not answer either: binding `items` is of type `List` for which no generator exists yet",
            claim.Message);
    }

    [Fact]
    public void Range_GivesSampleEvidenceForAnIntegerBinding()
    {
        WriteSource("Numbers.trulic", """
            module Test.Numbers
            pure Single(n: Integer): Option<List<Integer>> {
              return List.Range(n, 1)
              verify "one" { (1) == Some([1]) }
              verify "singleton" forall (n) { (n) == Some([n]) }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        Assert.Empty(run.Analysis!.Diagnostics);
        var claim = Assert.Single(run.Results, VerificationStatePolicy.IsForall);
        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.Equal(200, claim.SampledCases);
        Assert.Single(run.Diagnostics, d => d.Code == "TRULIC3006");
    }

    [Theory]
    [InlineData("Option<Integer>", "None", "Some(1)")]
    [InlineData("Mark", "Blank", "Score(1)")]
    [InlineData("Option<DayOfWeek>", "None", "Some(DayOfWeek.Monday)")]
    [InlineData("Locale", "Locale.Invariant", "Locale.Turkic")]
    public void SampledChoiceChecksCasesBeyondTheExample(string type, string empty, string populated)
    {
        WriteSource("choice.trulic", $$"""
            module Test.Choices
            union Mark { Blank, Score(Points: Integer) }
            shape Scope { Values: List<Integer> }
            pure Keep(x: {{type}}): {{type}} {
              return x
              verify "empty" { ({{empty}}) == {{empty}} }
              verify "same" forall (x, scope: Scope) where scope.Values == scope.Values { (x) == x }
              verify "always empty" forall (x, scope: Scope) where scope.Values == scope.Values { (x) == {{empty}} }
              verify "constant" forall (x, scope: Scope) where scope.Values == scope.Values { (x) == {{populated}} }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        var claims = run.Results.Where(VerificationStatePolicy.IsForall).OrderBy(r => r.EntryName).ToArray();
        Assert.Equal([VerificationState.Failed, VerificationState.Failed, VerificationState.Verified],
            claims.Select(c => c.State));
        Assert.All(claims, claim => Assert.True(claim.SampledCases > 0));
        Assert.Equal(200, claims[2].SampledCases);
        Assert.Single(run.Diagnostics, d => d.Code == "TRULIC3006");
    }

    [Theory]
    [InlineData("", VerificationState.Verified)]
    [InlineData(" + 1", VerificationState.Failed)]
    public void SampledClaimCallsAnImportedRule(string offset, VerificationState expected)
    {
        WriteSource("Lib.trulic", """
            module Probe.Lib
            pure Twice(n: Integer): Integer {
              return n + n
              verify "one case" { (2) == 4 }
            }
            """);
        WriteSource("App.trulic", $$"""
            module Probe.App
            import Probe.Lib
            pure Double(n: Integer): Integer {
              return n * 2
              verify "one case" { (2) == 4 }
              verify "matches the library" forall (n) where n >= 0 && n <= 100 {
                (n) == Probe.Lib.Twice(n){{offset}}
              }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        var claim = Assert.Single(run.Results, VerificationStatePolicy.IsForall);
        Assert.Equal("forall_Double_matches_the_library", claim.EntryName);
        Assert.Equal(expected, claim.State);
        Assert.True(claim.SampledCases > 0);
        if (expected == VerificationState.Failed)
            Assert.Equal("counter-example at case 0: n = 2", claim.Message);
        else
            Assert.Single(run.Diagnostics, d => d.Code == "TRULIC3006");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScalarPredicatesAndRejectionsHaveSeparateDomains(bool sampled)
    {
        var source = """
            module Test
            error E { Invalid }
            pure One(n: Integer): Integer
              rejects E
              check n > 0 rejects E.Invalid
            {
              return n
              verify "works" because "positive" {
                (0) rejects E.Invalid
                (1) is { value > 0 }
              }
              verify "positive" because "above zero" forall (n) where n > 0 {
                (n) never rejects
                (n) is { value == n }
              }
              verify "negative" forall (n) where n <= 0 {
                (n) rejects E.Invalid
              }
              verify "fails" forall (n) {
                (n) never rejects
              }
              verify "narrow" forall (n) { (n) == n }
            }
            """;
        if (sampled)
            source = source.Replace("module Test", "module Test\nshape Scope { Items: List<Integer> }", StringComparison.Ordinal)
                .Replace("forall (n) where", "forall (n, s: Scope) where s.Items == s.Items &&", StringComparison.Ordinal)
                .Replace("forall (n) {", "forall (n, s: Scope) where s.Items == s.Items {", StringComparison.Ordinal);
        WriteSource("Test.trulic", source);
        var run = VerifyRunner.Run(_tempDir);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claims = run.Results.Where(r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal)).ToList();
        Assert.Equal([
            ("forall_One_positive", VerificationState.Verified),
            ("forall_One_negative", VerificationState.Verified),
            ("forall_One_fails", VerificationState.Failed),
            ("forall_One_narrow", VerificationState.Verified),
        ], claims.Select(r => (r.EntryName, r.State)));
        Assert.All(claims, claim =>
        {
            if (sampled)
            {
                if (claim.State == VerificationState.Verified) Assert.True(claim.SampledCases > 0);
                return;
            }
            Assert.Null(claim.SampledCases);
            Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
        });
    }

    [Fact]
    public void PropagatedChecksDoNotHideARejection()
    {
        WriteSource("Test.trulic", """
            module Test
            error E { Invalid }
            pure Check(n: Integer): Integer
              rejects E
              check n > 0 rejects E.Invalid
            {
              return n
              verify "works" { (0) rejects E.Invalid
                (1) == 1 }
            }
            pure One(n: Integer): Integer
              rejects E
            {
              return Check(n)
              verify "works" { (0) rejects E.Invalid
                (1) == 1 }
              verify "positive" forall (n) where n > 0 { (n) never rejects }
              verify "negative" forall (n) where n <= 0 { (n) rejects E.Invalid }
              verify "fails" forall (n) { (n) never rejects }
              verify "narrow" forall (n) { (n) == Check(n) }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claims = run.Results.Where(r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal)).ToList();
        Assert.Equal([
            ("forall_One_positive", VerificationState.Verified),
            ("forall_One_negative", VerificationState.Verified),
            ("forall_One_fails", VerificationState.Failed),
            ("forall_One_narrow", VerificationState.Verified),
        ], claims.Select(r => (r.EntryName, r.State)));
        Assert.All(claims, claim =>
        {
            Assert.Null(claim.SampledCases);
            Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
        });
    }

    [Fact]
    public void TransitionClaimsDistinguishChecksAndRefusedStates()
    {
        WriteSource("Test.trulic", """
            module Test
            error E { Invalid }
            union State {
              Open
              Closed
              transitions {
                Close(n: Integer): Open => Closed
                  check n > 0 rejects E.Invalid
                verify "works" {
                  Close(State.Open, 1) == State.Closed
                  Close(State.Open, 0) rejects E.Invalid
                  Close(State.Closed, 1) rejects NotAllowed
                }
                verify "refused" forall (n: Integer) {
                  Close(State.Closed, n) rejects NotAllowed
                }
                verify "invalid" forall (n: Integer) where n <= 0 {
                  Close(State.Open, n) rejects E.Invalid
                }
                verify "valid" forall (n: Integer) where n > 0 {
                  Close(State.Open, n) never rejects
                }
                verify "fails" forall (n: Integer) {
                  Close(State.Open, n) never rejects
                }
              }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claims = run.Results.Where(r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal)).ToList();
        Assert.Equal([
            ("forall_State_refused", VerificationState.Verified),
            ("forall_State_invalid", VerificationState.Verified),
            ("forall_State_valid", VerificationState.Verified),
            ("forall_State_fails", VerificationState.Failed),
        ], claims.Select(r => (r.EntryName, r.State)));
        Assert.All(claims, claim =>
        {
            Assert.Null(claim.SampledCases);
            Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
        });
    }

    [Fact]
    public void ATransitionRejectionMustEvaluateItsPayloadBeforeItCounts()
    {
        WriteSource("Test.trulic", """
            module Test
            error E { Invalid(N: Integer) }
            union State {
              Open
              Closed
              transitions {
                Close(n: Integer): Open => Closed
                  check n > 0 rejects E.Invalid([31].set(n + 1, 0).Length)
                verify "works" {
                  Close(State.Open, 1) == State.Closed
                  Close(State.Open, -1) rejects E.Invalid
                  Close(State.Closed, 1) rejects NotAllowed
                }
                verify "refused" forall (n: Integer) {
                  Close(State.Closed, n) rejects NotAllowed
                }
                verify "invalid" forall (n: Integer) where n == 0 {
                  Close(State.Open, n) rejects E.Invalid
                }
              }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        Assert.Equal("TRULIC3026", Assert.Single(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error).Code);
        var refused = Assert.Single(run.Results, r => r.EntryName == "forall_State_refused");
        Assert.Equal(VerificationState.Verified, refused.State);
        var invalid = Assert.Single(run.Results, r => r.EntryName == "forall_State_invalid");
        Assert.Equal(VerificationState.Failed, invalid.State);
        Assert.NotNull(invalid.Defect);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACarriedAliasRejectionCountsForBothKindsOfAssertion(bool sampled)
    {
        var source = """
            module Test
            type Price: Integer
              check value < 1000 rejects TooBig
            pure Top(n: Integer): Price
              rejects Price.TooBig
            {
              return n * 2
              verify "rows" {
                (1) == Price(2)
                (500) rejects Price.TooBig
              }
              verify "wrong" forall (n) where n > 0 && n < 600 { (n) never rejects }
              verify "large" forall (n) where n >= 500 && n < 600 { (n) rejects Price.TooBig }
            }
            """;
        if (sampled)
            source = source.Replace("module Test", "module Test\nshape Scope { Items: List<Integer> }", StringComparison.Ordinal)
                .Replace("forall (n) where", "forall (n, s: Scope) where s.Items == s.Items &&", StringComparison.Ordinal);
        WriteSource("Test.trulic", source);
        var run = VerifyRunner.Run(_tempDir);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ToolchainDisagreement);
        var claims = run.Results.Where(r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal)).ToList();
        Assert.Equal([
            ("forall_Top_wrong", VerificationState.Failed),
            ("forall_Top_large", VerificationState.Verified),
        ], claims.Select(r => (r.EntryName, r.State)));
        Assert.All(claims, claim => Assert.Equal(sampled, claim.SampledCases is not null));
    }

    [Theory]
    [InlineData("check Count >= 0 rejects E.Negative", false)]
    [InlineData("check [Count].all(x => x >= 0) rejects E.Negative", true)]
    public void ATrueClaim_ThatRestsOnACheckTheSolverCannotRead_IsSampledAndNotDisputed(string check, bool sampled)
    {
        WriteSource("Test.trulic", $$"""
            module Test
            error E { Negative }
            shape Bag {
              Count: Integer
              {{check}}
            }
            pure Size(q: Bag): Integer
            {
              return q.Count
              verify "row" { (Bag { Count: 1 }) == 1 }
              verify "true of a constructed value" forall (n: Integer) where n < 9 { (Bag { Count: n }) >= 0 }
              verify "true of an input" forall (q) { (q) >= 0 }
              verify "false" forall (q) { (q) >= 1 }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ToolchainDisagreement);
        var claims = run.Results.Where(r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal)).ToList();
        Assert.Equal([
            (VerificationState.Verified, sampled),
            (VerificationState.Verified, sampled),
            (VerificationState.Failed, false),
        ], claims.Select(r => (r.State, r.SampledCases is > 0)));
    }

    [Fact]
    public void ACarriedRecordRejectionIsAnOutcomeOfTheSubject()
    {
        WriteSource("Test.trulic", """
            module Test
            shape Positive {
              First: Integer
              check First > 0 rejects NonPositive
            }
            pure Make(first: Integer): Positive
              rejects Positive.NonPositive
            {
              return Positive { First: first }
              verify "construction" {
                (1) == Positive { First: 1 }
                (0) rejects Positive.NonPositive
              }
              verify "invalid" forall (first) where first <= 0 { (first) rejects Positive.NonPositive }
              verify "fails" forall (first) { (first) never rejects }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ToolchainDisagreement);
        var claims = run.Results.Where(r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal)).ToList();
        Assert.Equal([
            ("forall_Make_invalid", VerificationState.Verified),
            ("forall_Make_fails", VerificationState.Failed),
        ], claims.Select(r => (r.EntryName, r.State)));
        Assert.All(claims, claim => Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind));
    }

    [Fact]
    public void ACallInThePayloadCanRejectBeforeTheOuterCheck()
    {
        WriteSource("Test.trulic", """
            module Test
            error E { Invalid(Value: Integer), Halt }
            pure Stop(n: Integer): Integer
              rejects E.Halt
              check n != -1234567 rejects E.Halt
            {
              return n
              verify "works" {
                (0) == 0
                (-1234567) rejects E.Halt
              }
            }
            pure One(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Invalid(Stop(n))
            {
              return n
              verify "works" {
                (0) == 0
                (-1) rejects E.Invalid
                (-1234567) rejects E.Halt
              }
              verify "wrong" forall (n) where n < 0 { (n) rejects E.Invalid }
              verify "outer" forall (n) where n < 0 && n != -1234567 { (n) rejects E.Invalid }
              verify "inner" forall (n) where n == -1234567 { (n) rejects E.Halt }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ToolchainDisagreement);
        var claims = run.Results.Where(r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal)).ToList();
        Assert.Equal([
            ("forall_One_wrong", VerificationState.Failed),
            ("forall_One_outer", VerificationState.Verified),
            ("forall_One_inner", VerificationState.Verified),
        ], claims.Select(r => (r.EntryName, r.State)));
        Assert.All(claims, claim => Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind));
    }

    [Fact]
    public void ForallDomain_OnlyTheMissedAssertionNeedsASolverWitness()
    {
        WriteSource("one.trulic", """
            module Audit.One
            error E { Invalid }
            pure One(n: Integer): Integer
              rejects E
              check n == 1 rejects E.Invalid
            {
              return n

              verify "works" {
                (0) rejects E.Invalid
                (1) == 1
              }
              verify "shift" forall (n) where n >= 0 {
                (n) == 1
                (n - 1234567) == 1
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.DoesNotContain(run.Analysis!.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_One_shift");
        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.Null(claim.SampledCases);
        var check = Assert.IsType<CrossCheck>(claim.CrossCheck);
        Assert.Equal(CrossCheckKind.Confirmed, check.Kind);
        Assert.Equal("samples per assertion (1: 3, 2: 0); the run confirmed Z3's input for assertion 2", check.Detail);
        Assert.Null(check.Cases);
        var repeat = VerifyRunner.Run(_tempDir);
        Assert.Equal(check, Assert.Single(repeat.Results, r => r.EntryName == claim.EntryName).CrossCheck);
    }

    [Fact]
    public void ForallDomain_AnIrrationalModelCannotWitnessARationalInput()
    {
        WriteSource("root.trulic", """
            module Test.Irrational
            pure Keep(x: Rational): Rational
            {
              return x

              verify "works" { (1.0) == 1.0 }
              verify "root" forall (x) where x * x == 2.0 { (x) == x }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Keep_root");
        Assert.Equal(VerificationState.Unverified, claim.State);
        Assert.Equal(VerificationFailureReason.SolverIncomplete, claim.Reason);
        Assert.Equal(CrossCheckKind.NotRun, claim.CrossCheck?.Kind);
        Assert.Null(claim.ProofEvidence);
        Assert.Null(claim.Witness);
        Assert.Single(run.Diagnostics, d => d.Code == "TRULIC3007");
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.EmptyClaimDomain);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ForallFilter_RejectionOnOneInputCannotHideAFailureOnAnother(bool sampled, bool defect)
    {
        WriteSource("credit.trulic", $$"""
            module Audit.Credit
            error E { Invalid }
            shape Scope { Values: List<Integer> }
            pure Dec(n: Integer): Integer
              rejects E
              check n > 0 rejects E.Invalid
            {
              return n - 1

              verify "works" {
                (0) rejects E.Invalid
                (1) == 0
              }
            }
            pure Credit(n: Integer): Integer
            {
              return n

              verify "zero" { (0) == 0 }
              verify "all" forall (n{{(sampled ? ", scope: Scope" : "")}})
                where n > -5 && n < 5 && Dec(n) >= 0{{(sampled ? " && scope.Values == scope.Values" : "")}} {
                {{(defect ? "(n + 9223372036854775807) == n + 9223372036854775807" : "(n) == 0")}}
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.DoesNotContain(run.Analysis!.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Credit_all");
        Assert.Equal(VerificationState.Failed, claim.State);
        Assert.Equal(sampled, claim.SampledCases is not null);
        Assert.Equal(defect, claim.Defect is not null);
        Assert.Null(claim.Defect?.FilterLine);
        if (!sampled) Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
    }

    /// <summary>An <c>assert</c> law is proven and cross-checked, disproven with a witness the run confirms, or
    /// sampled when Z3 refuses; an input on which <c>it(…)</c> rejects says nothing.</summary>
    [Fact]
    public void ALaw_IsProvenDisprovenOrSampled_AndARejectedCallSaysNothing()
    {
        WriteSource("laws.trulic", """
            module Test.Laws
            error E { Negative }
            shape Scope { Values: List<Integer> }

            pure Clamp(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
            {
              return n > 100 ? 100 : n

              verify "rows" {
                (-1) rejects E.Negative
                (5) == 5
                (200) == 100
              }
              verify "bounded" forall (n) {
                assert it(n) <= 100 && it(n) <= n
              }
              verify "wrong bound" forall (n) {
                assert it(n) < 100
              }
              verify "sampled" forall (n, scope: Scope) where scope.Values == scope.Values {
                assert it(n) <= 100 && it(n) <= n
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proven = Assert.Single(run.Results, r => r.EntryName == "forall_Clamp_bounded");
        Assert.Equal((VerificationState.Verified, CrossCheckKind.Confirmed, false), (proven.State, proven.CrossCheck?.Kind, proven.SampledCases is not null));
        var wrong = Assert.Single(run.Results, r => r.EntryName == "forall_Clamp_wrong_bound");
        Assert.Equal((VerificationState.Failed, VerificationFailureReason.ProofDisproven, CrossCheckKind.Confirmed), (wrong.State, wrong.Reason, wrong.CrossCheck?.Kind));
        Assert.NotNull(wrong.Witness);
        var sampled = Assert.Single(run.Results, r => r.EntryName == "forall_Clamp_sampled");
        Assert.Equal(VerificationState.Verified, sampled.State);
        Assert.NotNull(sampled.SampledCases);
    }

    [Theory]
    [InlineData("Id(n) == n", VerificationState.Unverified)]
    [InlineData("n >= 0 && Id(n) == n", VerificationState.Verified)]
    [InlineData("n * n >= 0", VerificationState.Failed)]
    public void ForallFilter_TheSamplerRequiresADefinedFilterAfterProofRefusal(string filter, VerificationState expected)
    {
        WriteSource("sample.trulic", $$"""
            module Audit.Sample
            shape Scope { Values: List<Integer> }
            error E { Negative }
            pure Id(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Negative
            {
              return n

              verify "works" {
                (-1) rejects E.Negative
                (0) == 0
              }
            }
            pure Keep(n: Integer): Integer
            {
              return n

              verify "zero" { (0) == 0 }
              verify "law" forall (n, scope: Scope) where {{filter}} && scope.Values == scope.Values {
                (n) == n
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Keep_law");
        Assert.Equal(expected, claim.State);
        Assert.NotNull(claim.SampledCases);
        Assert.Null(claim.CrossCheck);
        Assert.Equal(expected == VerificationState.Failed, claim.Defect?.FilterLine is not null);
        var diagnostic = Assert.Single(run.Diagnostics, d => d.Code is "TRULIC3006" or "TRULIC3007" or "TRULIC3026");
        Assert.Equal(expected switch
        {
            VerificationState.Failed => "TRULIC3026",
            VerificationState.Unverified => "TRULIC3007",
            _ => "TRULIC3006",
        }, diagnostic.Code);
    }

    [Fact]
    public void ForallFilter_TheBindingAdmitsOnlyValuesOfItsRefinedType()
    {
        WriteSource("refinement.trulic", """
            module Audit.Refinement
            type Small: Integer
              check value >= -10 && value <= 10 rejects Outside
              verify "limits" {
                (10) == 10
                (11) rejects Outside
              }
            pure Keep(n: Small): Integer
            {
              return n

              verify "works" { (Small(1)) == 1 }
              verify "all" forall (n) where n * n >= 0 {
                (n) == n + 0
              }
            }
            """);
        var run = VerifyRunner.Run(_tempDir);
        Assert.DoesNotContain(run.Analysis!.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Keep_all");
        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.Null(claim.SampledCases);
        Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
    }

    [Theory]
    [InlineData("", false, VerificationState.Unverified)]
    [InlineData("", true, VerificationState.Unverified)]
    [InlineData("n >= 0 && ", false, VerificationState.Verified)]
    [InlineData("n >= 0 && ", true, VerificationState.Verified)]
    public void ForallFilter_ARejectedCallDoesNotReturnFalse(string guard, bool inBody, VerificationState expected)
    {
        WriteSource("checked.trulic", $$"""
            module Audit.Checked
            error E { Negative }
            pure Id(n: Integer): Integer
              rejects E
              {{(inBody ? "" : "check n >= 0 rejects E.Negative")}}
            {
              {{(inBody ? "if (n < 0) { reject E.Negative }" : "")}}
              return n

              verify "works" {
                (-1) rejects E.Negative
                (0) == 0
              }
            }
            pure Keep(n: Integer): Integer
            {
              return n

              verify "zero" { (0) == 0 }
              verify "law" forall (n) where {{guard}}Id(n) == n {
                (n) >= 0
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Keep_law");
        Assert.Equal(expected, claim.State);
        Assert.Null(claim.SampledCases);
        Assert.Null(claim.Defect);
        if (expected == VerificationState.Unverified)
        {
            Assert.Contains("`where`", claim.Message, StringComparison.Ordinal);
            Assert.Contains("reject", claim.Message, StringComparison.Ordinal);
            Assert.Null(claim.Witness);
        }
    }

    /// <summary>Z3 names a text, a list and a case by a symbol, and leaves out a part that no assertion reads. The claim
    /// fails only on an input that a run can take, and two texts without characters are one text.</summary>
    [Theory]
    [InlineData("x: Line", "Line { Name: \"a\", Tags: [], Rush: false }", "x.Name.Length > 0 || x.Rush", VerificationState.Failed, "x = Line { Name: \"\", Tags: [], Rush: false }")]
    [InlineData("x: String", "\"\"", "x.Length <= 100", VerificationState.Failed, "x = String { Length: 101 }")]
    [InlineData("x: Mixed, y: Boolean", "x: Access { Grants: Set<Integer> { 1 } }, y: true", "y", VerificationState.Failed, "x = Access { Grants: Set<Integer> { } }, y = false")]
    [InlineData("x: RightsCase, y: Boolean", "x: Set<Integer> { 1 }, y: true", "y", VerificationState.Failed, "x = Set<Integer> { }, y = false")]
    [InlineData("x: Rights", "Has(Set<Integer> { 1 })", "match x { Has(grants) => grants.Length >= 1 }", VerificationState.Failed, "x = Has(Set<Integer> { })")]
    [InlineData("x: Held", "Held.Nope", "x == Held.Nope", VerificationState.Failed, "x = Box { Grants: Set<Integer> { }, Access: Access { Grants: Set<Integer> { } } }")]
    [InlineData("x: Access", "Access { Grants: Set<Integer> { 1 } }", "x.Grants.Length >= 1", VerificationState.Failed, "x = Access { Grants: Set<Integer> { } }")]
    [InlineData("x: Set<Integer>", "Set<Integer> { 1 }", "x.Length >= 1", VerificationState.Failed, "x = Set<Integer> { }")]
    [InlineData("x: List<Integer>", "[]", "x.Length < 2", VerificationState.Failed, "x = [0, 0]")]
    [InlineData("x: List<Large>", "[]", "x.Length < 2", VerificationState.Failed, "x = [101, 101]")]
    [InlineData("x: String, y: String", "x: \"\", y: \"\"", "x == y", VerificationState.Failed, "x = \"B\", y = \"A\"")]
    [InlineData("x: Blank, y: Blank", "x: \"\", y: \"\"", "x == y", VerificationState.Verified, null)]
    [InlineData("x: List<Never>", "[]", "x.Length == 0", VerificationState.Unverified, null)]
    [InlineData("x: Pair, y: Pair", "x: Pair { X: A, Y: true }, y: Pair { X: A, Y: true }", "x == y", VerificationState.Failed, "x = Pair { X: A, Y: false }, y = Pair { X: A, Y: true }")]
    [InlineData("x: Pick", "Pick.Nil", "x != Pick.Has(Two.B)", VerificationState.Failed, "x = Has(B)")]
    [InlineData("x: Booking, y: Boolean", "x: Booking { D: \"2024-02-28\" }, y: true", "y", VerificationState.Failed, "x = Booking { D: \"2024-02-29\" }, y = false")]
    public void ACounterexample_IsAWholeInputThatRuns(
        string parameters, string row, string rule, VerificationState expected, string? input)
    {
        var names = parameters.Contains(',', StringComparison.Ordinal) ? "x, y" : "x";
        WriteSource("text.trulic", $$"""
            module Test.Texts
            error TextError { Refused }
            type Blank: String
              check value.Length == 0 rejects TextError.Refused
            type Never: Integer
              check value > 5 && value < 5 rejects TextError.Refused
            type Large: Integer
              check value > 100 rejects TextError.Refused
            type Day: Date
              check value >= "2024-02-28" && value <= "2024-03-01" rejects TextError.Refused
            shape Access { Grants: Set<Integer> }
            union Rights { Has(Grants: Set<Integer>) }
            union Mixed(Access, Integer)
            union RightsCase(Set<Integer>, Integer)
            union Held { Box(Grants: Set<Integer>, Access: Access), Nope }
            shape Line {
              Name: String
              Tags: List<String>
              Rush: Boolean
            }
            enum Two { A, B }
            union Pick { Nil, Has(T: Two) }
            shape Pair { X: Two, Y: Boolean }
            shape Booking { D: Day }
            pure Holds({{parameters}}): Boolean
            {
              return {{rule}}
              verify "one" { ({{row}}) == true }
              verify "law" forall ({{names}}) { ({{names}}) == true }
            }
            """);

        var claim = Assert.Single(VerifyRunner.Run(_tempDir).Results, r => r.EntryName == "forall_Holds_law");
        Assert.Equal(expected, claim.State);
        if (input is not null)
        {
            Assert.EndsWith("counter-example: " + input, claim.Message, StringComparison.Ordinal);
            Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
        }
    }

    [Theory]
    [InlineData("(n) == n", "(-n) == 42", 2)]
    [InlineData("(-n) == 42", "(n) == n", 1)]
    [InlineData("(n) == n", "(-n) == -n", 0)]
    public void ForallDomain_EachAssertionNeedsItsOwnInput(string first, string second, int empty)
    {
        WriteSource("accept.trulic", $$"""
            module Audit.Amount
            error E { Invalid }
            pure Accept(n: Integer): Integer
              rejects E
              check n > 0 rejects E.Invalid
            {
              return n

              verify "works" {
                (0) rejects E.Invalid
                (1) == 1
              }
              verify "discount" forall (n) where {{(empty == 0 ? "n >= -10 && n <= 10" : "n > 0")}} {
                {{first}}
                {{second}}
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Accept_discount");
        Assert.Equal(empty == 0 ? VerificationState.Verified : VerificationState.Unverified, claim.State);
        Assert.Equal(empty == 0 ? CrossCheckKind.Confirmed : CrossCheckKind.EmptyDomain, claim.CrossCheck?.Kind);
        var errors = run.Diagnostics.Where(d => d.Code == DiagnosticCodes.EmptyClaimDomain);
        if (empty == 0)
            Assert.Empty(errors);
        else
        {
            var diagnostic = Assert.Single(errors);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Contains($"assertion {empty}", diagnostic.Message, StringComparison.Ordinal);
            Assert.Equal((13, 3), (diagnostic.Location.Line, diagnostic.Location.Column));
        }
    }

    [Theory]
    [InlineData("n * n >= 0", VerificationState.Failed)]
    [InlineData("n >= -10 && n <= 10 && n * n >= 0", VerificationState.Verified)]
    [InlineData("n == 0 || 1 / n > 0", VerificationState.Verified)]
    [InlineData("n + 1 > 0 && n < 100", VerificationState.Failed)]
    public void ForallFilter_ChecksOnlyReachedOperations(string filter, VerificationState expected)
    {
        WriteSource("credit.trulic", $$"""
            module Audit.Amount
            pure Credit(n: Integer): Integer
            {
              return n

              verify "below" { (-12) == -12 }
              verify "all" forall (n) where {{filter}} {
                (n) == n
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);
        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Credit_all");
        Assert.Equal(expected, claim.State);
        Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
        if (expected == VerificationState.Failed)
        {
            Assert.NotNull(claim.Witness);
            Assert.Contains("`where`", claim.Message, StringComparison.Ordinal);
            Assert.Contains("defect", claim.CrossCheck!.Detail, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("First + Second == total", VerificationState.Verified, CrossCheckKind.Confirmed)]
    [InlineData("First + Second != total", VerificationState.Failed, CrossCheckKind.Confirmed)]
    [InlineData("First + Second == total, First < total", VerificationState.Verified, CrossCheckKind.Confirmed)]
    [InlineData("First + Second == total, First >= total", VerificationState.Failed, CrossCheckKind.Confirmed)]
    [InlineData("First: total - 1, First + Second == total", VerificationState.Verified, CrossCheckKind.Confirmed)]
    public void ForallPredicate_CrossChecksTheResult(string pattern, VerificationState expected, CrossCheckKind expectedCheck)
    {
        WriteSource("split.trulic", $$"""
            module Test.Split

            shape Pair {
              First: Integer
              Second: Integer
            }

            pure Split(total: Integer): Pair
            {
              return Pair { First: total - 1, Second: 1 }

              verify "one case" { (10) == Pair { First: 9, Second: 1 } }
              verify "the parts add up" forall (total) where total >= 0 && total <= 1000 {
                (total) is { {{pattern}} }
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(2, run.Results.Count);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Split_the_parts_add_up");
        var concrete = Assert.Single(run.Results, r => r.EntryName != claim.EntryName);
        Assert.Equal(VerificationState.Verified, concrete.State);
        Assert.Equal(expected, claim.State);
        Assert.Null(claim.SampledCases);
        var crossCheck = Assert.IsType<CrossCheck>(claim.CrossCheck);
        Assert.Equal(expectedCheck, crossCheck.Kind);
        if (expectedCheck == CrossCheckKind.NotRun)
        {
            Assert.Null(crossCheck.Cases);
            Assert.Null(claim.Witness);
        }
        else if (expected == VerificationState.Verified)
        {
            Assert.True(crossCheck.Cases > 0);
            Assert.Null(claim.Witness);
        }
        else
        {
            Assert.Equal(VerificationFailureReason.ProofDisproven, claim.Reason);
            Assert.NotNull(claim.Witness);
            Assert.Equal(1, crossCheck.Cases);
        }
    }

    [Fact]
    public void ForallPredicate_ReadsAnAliasValueThroughAResultMember()
    {
        WriteSource("member-scope.trulic", """
            module Test.MemberScope

            type Count: Integer
            shape Pair {
              First: Count
              Second: Integer
            }

            pure Parts(first: Integer): Pair
            {
              return Pair { First: first - 1, Second: 1 }

              verify "one case" { (5) == Pair { First: 4, Second: 1 } }
              verify "result member" forall (first) where first == 5 {
                (first) is { First.Value == 4 }
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Parts_result_member");
        Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
        Assert.True(claim.CrossCheck?.Cases > 0);
    }

    [Theory]
    [InlineData(0, 1, "", 31, VerificationState.Verified)]
    [InlineData(0, 1, " ", 32, VerificationState.Verified)]
    [InlineData(1, 0, "", 31, VerificationState.Unverified)]
    [InlineData(1, 0, " ", 32, VerificationState.Unverified)]
    public void ForallPredicate_AnImportedRecordCheckReadsItsOwnFields(
        int returned, int constructed, string offset, int column, VerificationState state)
    {
        // The aligned cases put both reads of First at line 10, column 9.
        WriteSource("record.trulic", """
            module Test.ForeignRecord

            shape Positive {
              First: Integer





              check First > 0 rejects NonPositive
            }

            pure Make(first: Integer): Positive
              rejects Positive.NonPositive
            {
              return Positive { First: first }

              verify "construction" {
                (1) == Positive { First: 1 }
                (0) rejects Positive.NonPositive
              }
            }
            """);
        WriteSource("predicate.trulic", $$"""
            module Test.ForeignPredicate
            import Test.ForeignRecord

            shape Output { First: Integer }

            pure Run(n: Integer): Output
            {
              return Output { First: {{returned}} }

              verify "concrete" { (0) == Output { First: {{returned}} } }
              verify "construction" forall (n) where n == 0 {
                (n) is {
                    {{offset}}First == {{returned}} && Consume(Positive { First: {{constructed}} + n }) == {{constructed}}
                }
              }
            }

            pure Consume(p: Positive): Integer
            {
              return p.First

              verify "concrete" { (Positive { First: 1 }) == 1 }
            }

            pure Wrap(n: Integer): Positive
              rejects Positive.NonPositive
            {
              return Positive { First: n }

              verify "concrete" {
                (1) == Positive { First: 1 }
                (0) rejects Positive.NonPositive
              }
              verify "body" forall (n) { (n) is { First == n } }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var refused = ProofTier(run.Analysis.Modules, "Run");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, refused.Outcome);
        Assert.Equal(VerificationFailureReason.RefusedOperator, refused.Reason);
        Assert.Equal(Refusal("Test.ForeignRecord.Positive", 13, column), refused.Detail);
        // A record the body builds is read as before.
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, ProofTier(run.Analysis.Modules, "Wrap").Outcome);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Run_construction");
        Assert.Equal(state, claim.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, claim.Reason);
        Assert.Equal(VerificationState.Verified, Assert.Single(run.Results, r => r.EntryName == "forall_Wrap_body").State);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ToolchainDisagreement);
    }

    /// <summary>
    /// A record with checks that a row's <c>is { … }</c> builds anywhere it
    /// evaluates refuses the claim before its checks are read (#1592): a
    /// literal, a <c>with</c>, a field expectation, and a callee's argument,
    /// check or body. The refusal names the record's declaration, whatever
    /// the claim's module imports or declares. The sampler then answers.
    /// A record without checks is read as before.
    /// </summary>
    [Theory]
    [InlineData("First > 0", "",
        "(n) is { (n > 0 && Consume(Positive { First: n }) == n) || (n <= 0 && First == 2) }",
        54, 28, VerificationState.Failed)]
    [InlineData("First > 0", " where n == 0",
        "(n) is { First + Consume(Positive { First: n }) == 5 }\n(n) is { First == 2 }",
        54, 26, VerificationState.Failed)]
    [InlineData("First > 0", "",
        "(n) is { First: Consume(Positive { First: 1 }) }",
        54, 25, VerificationState.Verified)]
    [InlineData("First > 0", " where n == 0",
        "(n) is { First == 1 && FirstOf(n) == 7 }",
        13, 11, VerificationState.Unverified)]
    [InlineData("First > 0", " where n == 1",
        "(n) is { First == 1 && Guarded(n) == 1 }",
        24, 17, VerificationState.Verified)]
    [InlineData("IsPositive(First)", " where n == 1",
        "(n) is { First == 1 && FirstOf(n) == 1 }",
        13, 11, VerificationState.Verified)]
    [InlineData("Helper { V: First }.V > 0", "",
        "(n) is { First == 1 && Consume(Positive { First: 1 }) == 1 }",
        54, 32, VerificationState.Verified)]
    [InlineData("First > 0", "",
        "(n) is { First == 1 && Echo(Output { First: n }) == n }",
        0, 0, VerificationState.Verified)]
    public void ForallPredicate_RefusesARecordWithChecksThePredicateBuilds(
        string check, string where, string rows, int line, int column, VerificationState state)
    {
        WriteSource("record.trulic", $$"""
            module Test.ForeignRecord

            shape Helper { V: Integer }

            shape Positive {
              First: Integer
              check {{check}} rejects NonPositive
            }

            pure IsPositive(n: Integer): Boolean
            {
              return n > 0

              verify "sides" {
                (1) == true
                (0) == false
              }
            }
            """);
        WriteSource("predicate.trulic", $$"""
            module Test.ForeignPredicate
            import Test.ForeignRecord { Positive }

            error GuardError { Low }

            shape Helper { W: Integer }

            shape Output { First: Integer }

            pure FirstOf(n: Integer): Integer
              rejects Positive.NonPositive
            {
              let p = Positive { First: n }
              return p.First

              verify "concrete" {
                (1) == 1
                (0) rejects Positive.NonPositive
              }
            }

            pure Guarded(n: Integer): Integer
              rejects GuardError
              check Consume(Positive { First: 1 }) == n rejects GuardError.Low
            {
              return n

              verify "concrete" {
                (1) == 1
                (2) rejects GuardError.Low
              }
            }

            pure Consume(p: Positive): Integer
            {
              return p.First

              verify "concrete" { (Positive { First: 1 }) == 1 }
            }

            pure Echo(o: Output): Integer
            {
              return o.First

              verify "concrete" { (Output { First: 3 }) == 3 }
            }

            pure Run(n: Integer): Output
            {
              return Output { First: 1 }

              verify "concrete" { (0) == Output { First: 1 } }
              verify "construction" forall (n){{where}} {
            {{rows}}
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = ProofTier(run.Analysis.Modules, "Run");
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Run_construction");
        if (line == 0)
        {
            Assert.Equal(ProofDischargeEngine.Outcome.Verified, proof.Outcome);
            Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
        }
        else
        {
            Assert.Equal(ProofDischargeEngine.Outcome.Refused, proof.Outcome);
            Assert.Equal(VerificationFailureReason.RefusedOperator, proof.Reason);
            Assert.Equal(Refusal("Test.ForeignRecord.Positive", line, column), proof.Detail);
        }
        Assert.Equal(state, claim.State);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ToolchainDisagreement);
    }

    [Fact]
    public void ForallPredicate_RefusesACheckedRecordUpdate()
    {
        WriteSource("update.trulic", """
            module Test.ForeignPredicate

            shape Positive {
              First: Integer
              check First > 0 rejects NonPositive
            }
            shape Output { First: Integer }

            pure Run(p: Positive, n: Integer): Output
            {
              return Output { First: 1 }

              verify "concrete" { (Positive { First: 1 }, 0) == Output { First: 1 } }
              verify "update" forall (p, n) where n == 0 {
                (p, n) is { First == 1 && Consume(p with { First: n }) == 0 }
              }
            }

            pure Consume(p: Positive): Integer
            {
              return p.First

              verify "concrete" { (Positive { First: 1 }) == 1 }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var proof = ProofTier(run.Analysis.Modules, "Run");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, proof.Outcome);
        Assert.Equal(VerificationFailureReason.RefusedOperator, proof.Reason);
        Assert.Equal(Refusal("Test.ForeignPredicate.Positive", 15, 39), proof.Detail);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Run_update");
        Assert.Equal(VerificationState.Unverified, claim.State);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ToolchainDisagreement);
    }

    /// <summary>
    /// A refused claim credits only the outcomes its samples ran (#1592): the
    /// branch a row's checked record leaves out stays untaken until a row
    /// takes it.
    /// </summary>
    [Fact]
    public void ForallPredicate_ARefusedConstructionCreditsNoBranchItLeavesOut()
    {
        WriteSource("record.trulic", """
            module Test.ForeignRecord

            shape Positive {
              First: Integer
              check First > 0 rejects NonPositive
            }

            pure Make(first: Integer): Positive
              rejects Positive.NonPositive
            {
              return Positive { First: first }

              verify "construction" {
                (1) == Positive { First: 1 }
                (0) rejects Positive.NonPositive
              }
            }
            """);
        const string predicate = """
            module Test.ForeignPredicate
            import Test.ForeignRecord

            shape Output { First: Integer }

            pure Run(n: Integer): Output
            {
              if (n >= 1) {
                return Output { First: 1 };
              }
              return Output { First: 2 };

              verify "concrete" { (1) == Output { First: 1 }{0} }
              verify "only positive tested" forall (n) {
                (n) is { Consume(Positive { First: n }) == n && First == 1 }
              }
            }

            pure Consume(p: Positive): Integer
            {
              return p.First;

              verify "concrete" { (Positive { First: 1 }) == 1 }
            }
            """;
        WriteSource("predicate.trulic", predicate.Replace("{0}", "", StringComparison.Ordinal));

        var untaken = VerifyRunner.Run(_tempDir);

        Assert.NotNull(untaken.Analysis);
        var gap = Assert.Single(untaken.Diagnostics, d => d.Code == DiagnosticCodes.UntakenOutcome);
        Assert.Equal((8, 3), (gap.Location.Line, gap.Location.Column));
        Assert.Equal(
            "Run: the false side of `if (n >= 1)` (line 8) is reached by no verify row. "
            + "The inputs (n = 0) reach it: `trulic compile fix` adds the row `(0) == ___`, and the expected value is yours to state",
            gap.Message);
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, ProofTier(untaken.Analysis.Modules, "Run").Outcome);

        WriteSource("predicate.trulic", predicate.Replace("{0}", "\n    (0) == Output { First: 2 }", StringComparison.Ordinal));

        var taken = VerifyRunner.Run(_tempDir);

        Assert.NotNull(taken.Analysis);
        Assert.DoesNotContain(taken.Diagnostics, d => d.Code == DiagnosticCodes.UntakenOutcome);
        Assert.DoesNotContain(taken.Diagnostics, d => d.Code == DiagnosticCodes.ToolchainDisagreement);
    }

    private static string Refusal(string record, int line, int column) =>
        $"the `is {{ … }}` row builds `{record}`, a record with checks, at line {line}, column {column}: "
        + "the SMT tier does not model a check that rejects the row there";

    /// <summary>Z3's discharge of the claim on <paramref name="function"/> in
    /// <c>Test.ForeignPredicate</c>, read without the run.</summary>
    private static ProofDischargeEngine.Result ProofTier(
        System.Collections.Generic.IReadOnlyList<ParsedModule> modules, string function)
    {
        var module = Assert.Single(modules, m => m.Name == "Test.ForeignPredicate");
        var hir = HirBinder.Bind(module, modules);
        var fn = Assert.Single(hir.DeclarationsOf<BoundFunctionDecl>(), f => f.Name == function);
        return ProofDischargeEngine.Discharge(Assert.Single(fn.Forall), fn, hir);
    }

    [Fact]
    public void ForallPredicate_WithoutAUnionGenerator_RunsOnTheSolversInput()
    {
        WriteSource("union-binding.trulic", """
            module Test.UnionBinding

            union State { Open, Closed }

            pure Echo(n: Integer): Integer
            {
              return n

              verify "one case" { (1) == 1 }
              verify "under open state" forall (n, state: State) where state == State.Open {
                (n) is { it(n) == n }
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Echo_under_open_state");
        Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
    }

    private static IReadOnlyList<VerificationResult> Claims(string source)
    {
        var (module, errors) = TrulicParser.TryParse(source);
        Assert.Empty(errors);
        var analysis = SemanticAnalyzer.Analyze([module!]);
        Assert.DoesNotContain(analysis.Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification);
        return ProofConjectureDispatcher.Run(analysis.Modules, ["claims.trulic"]).Results;
    }

    [Theory]
    [InlineData("Date")]
    [InlineData("Time")]
    [InlineData("Instant")]
    [InlineData("LocalDateTime")]
    [InlineData("Duration")]
    [InlineData("CalendarDuration")]
    [InlineData("Zone")]
    [InlineData("DayOfWeek")]
    [InlineData("Uuid")]
    [InlineData("Bytes")]
    [InlineData("String")]
    [InlineData("Option<Date>")]
    [InlineData("List<Date>")]
    [InlineData("Map<String, Integer>")]
    [InlineData("Mark")]
    [InlineData("Stay")]
    public void AClaimOverAnyType_IsRunOnAnInput(string type)
    {
        var results = Claims($$"""
            module Test.EveryType

            union Mark { At(Day: Date), Between(From: Date, To: Date) }

            shape Stay { Arrival: Date, Left: Option<Date>, Note: String }

            pure Same(x: {{type}}, n: Integer): Integer
            {
              return n

              verify "true" forall (x: {{type}}, n: Integer) { (x: x, n: n) == n }
              verify "false" forall (x: {{type}}, n: Integer) { (x: x, n: n) > 0 }
            }
            """);

        var proven = Assert.Single(results, r => r.EntryName == "forall_Same_true");
        Assert.Equal((VerificationState.Verified, CrossCheckKind.Confirmed), (proven.State, proven.CrossCheck?.Kind));
        var disproven = Assert.Single(results, r => r.EntryName == "forall_Same_false");
        Assert.Equal((VerificationState.Failed, CrossCheckKind.Confirmed), (disproven.State, disproven.CrossCheck?.Kind));
    }

    [Theory]
    [InlineData("Date", "2024-01-01", "2025-01-01")]
    [InlineData("Time", "18:00:00", "19:00:00")]
    [InlineData("Instant", "2024-01-01T00:00:00Z", "2025-01-01T00:00:00Z")]
    [InlineData("Duration", "01:00:00", "02:00:00")]
    public void ACounterexampleOverATimeType_ReadsAsTheAuthorWritesIt(string type, string value, string later)
    {
        WriteSource("time-type.trulic", $$"""
            module Test.TimeType

            shape Span { Start: {{type}} }

            type Late: {{type}}
              check value > "{{value}}" rejects "late"

            pure Before(x: {{type}}): Boolean
            {
              return x < {{type}}("{{value}}")

              verify "later" { ({{type}}("{{later}}")) == false }
              verify "whole" forall (x: {{type}}) { (x) == (x <= "{{value}}") }
            }

            pure Starts(s: Span): Boolean
            {
              return s.Start < {{type}}("{{value}}")

              verify "later" { (Span { Start: "{{later}}" }) == false }
              verify "field" forall (s: Span) { (s) == (s.Start <= "{{value}}") }
            }

            pure Lands(x: {{type}}): Late
            {
              return Late(x)

              verify "later" { ({{type}}("{{later}}")) == Late("{{later}}") }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        string Message(string entry) => Assert.Single(run.Results, r => r.EntryName.StartsWith(entry, StringComparison.Ordinal)).Message!;
        Assert.EndsWith($"counter-example: x = \"{value}\"", Message("forall_Before_whole"), StringComparison.Ordinal);
        Assert.EndsWith($"counter-example: s = Span {{ Start: \"{value}\" }}", Message("forall_Starts_field"), StringComparison.Ordinal);
        Assert.Matches("Z3 found it can be \"[^\"]+\", which fails", Message("vc.landing.Lands"));
    }

    [Theory]
    [InlineData("(a, b) is { it(a, b) * b == a }")]
    [InlineData("assert it(a, b) * b == a")]
    public void ForallPredicate_ReappliesItsCheckedSubject(string claim)
    {
        WriteSource("checked-subject.trulic", $$"""
            module Test.CheckedSubject

            error DivError { Zero }

            pure Div(a: Rational, b: Rational): Rational
              rejects DivError
              check b > 0.0 rejects DivError.Zero
            {
              return a / b

              verify "rows" {
                (a: 6.0, b: 2.0) == 3.0
                (a: 1.0, b: 0.0) rejects DivError.Zero
              }
              verify "subject" forall (a, b) {
                {{claim}}
              }
              verify "restated" forall (a, b) where b > 0.0 {
                {{claim}}
              }
            }

            pure DivInverts(a: Rational, b: Rational): Boolean
              rejects DivError
            {
              return Div(a, b) * b == a

              verify "rows" {
                (a: 6.0, b: 2.0) == true
                (a: 1.0, b: 0.0) rejects DivError.Zero
              }
              verify "helper" forall (a, b) { (a, b) == true }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var subject = Assert.Single(run.Results, r => r.EntryName == "forall_Div_subject");
        Assert.Equal(VerificationState.Verified, subject.State);
        Assert.Equal(CrossCheckKind.Confirmed, subject.CrossCheck?.Kind);
        Assert.True(subject.CrossCheck?.Cases > 0);
        Assert.Equal(9, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ForallSamplingRefused);
    }

    [Fact]
    public void ForallPredicate_ShiftedCallUsesItsOwnChecks()
    {
        WriteSource("shifted-call.trulic", """
            module Test.ShiftedCall

            error RangeError { Outside }

            pure NearMax(n: Integer): Integer
              rejects RangeError
              check n > 0 rejects RangeError.Outside
              check n <= 10 rejects RangeError.Outside
            {
              return n + 9223372036854775797

              verify "rows" {
                (1) == 9223372036854775798
                (10) == 9223372036854775807
                (11) rejects RangeError.Outside
              }
              verify "shifted law" forall (n) {
                (n) is { it(n + 5) == n + 9223372036854775802 }
              }
              verify "false shifted law" forall (n) {
                (n) is { it(n + 5) < 9223372036854775803 }
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var positive = Assert.Single(run.Results, r => r.EntryName == "forall_NearMax_shifted_law");
        Assert.Equal(VerificationState.Verified, positive.State);
        Assert.Equal(CrossCheckKind.Confirmed, positive.CrossCheck?.Kind);
        var negative = Assert.Single(run.Results, r => r.EntryName == "forall_NearMax_false_shifted_law");
        Assert.Equal(VerificationState.Failed, negative.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, negative.Reason);
        Assert.Equal(CrossCheckKind.Confirmed, negative.CrossCheck?.Kind);
        Assert.Equal(6, run.Results.Count);
        Assert.Equal(5, run.Results.Count(r => r.State == VerificationState.Verified));
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ForallSamplingRefused);
    }

    [Theory]
    [InlineData("(n) is { it(n + 9223372036854775807) == 1 }")]
    [InlineData("assert it(n + 9223372036854775807) == 1")]
    public void ForallPredicate_CheckDoesNotExcuseAnOverflowInItsCallArgument(string claimRow)
    {
        WriteSource("unsafe-argument.trulic", $$"""
            module Test.UnsafeArgument

            error OnlyOne { Other }

            pure Guarded(n: Integer): Integer
              rejects OnlyOne
              check n == 1 rejects OnlyOne.Other
            {
              return n

              verify "rows" {
                (1) == 1
                (0) rejects OnlyOne.Other
              }
              verify "argument can overflow" forall (n) {
                {{claimRow}}
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Guarded_argument_can_overflow");
        Assert.Equal(VerificationState.Failed, claim.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, claim.Reason);
        Assert.Null(claim.SampledCases);
        Assert.NotNull(claim.Witness);
        Assert.Equal(
            new CrossCheck(CrossCheckKind.Confirmed,
                "Z3's counterexample fails when run: defect (arithmetic overflow): the result exceeds the Integer range; n = 1", 1),
            claim.CrossCheck);
        Assert.Contains("arithmetic overflow is reachable", claim.Message, StringComparison.Ordinal);
        Assert.Equal(3, run.Results.Count(r => r.State == VerificationState.Verified));
        Assert.Equal(4, run.Results.Count);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ForallSamplingRefused);
    }

    [Fact]
    public void ForallPredicate_ReportsAnEmptyDomainWhenEveryCallRejects()
    {
        WriteSource("empty-predicate-domain.trulic", """
            module Test.EmptyPredicateDomain

            error RangeError { Outside }

            pure Bounded(n: Integer): Integer
              rejects RangeError
              check n > 0 rejects RangeError.Outside
              check n <= 10 rejects RangeError.Outside
            {
              return n

              verify "rows" {
                (1) == 1
                (0) rejects RangeError.Outside
                (11) rejects RangeError.Outside
              }
              verify "no call succeeds" forall (n) {
                (n) is { it(n + 10) == 12345 }
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.NotNull(run.Analysis);
        Assert.DoesNotContain(run.Analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Bounded_no_call_succeeds");
        Assert.Equal(VerificationState.Unverified, claim.State);
        Assert.Equal(CrossCheckKind.EmptyDomain, claim.CrossCheck?.Kind);
        var diagnostic = Assert.Single(run.Diagnostics, d => d.Code == DiagnosticCodes.EmptyClaimDomain);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("no call succeeds", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal((17, 3), (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    [Fact]
    public void RejectionCompleteness_WitnessedByPassingVerifyRow_EndToEnd()
    {
        // ADR-0010: the driver executes the verify row first, then discharges
        // the module VC witness-first. The passing `(0) rejects E.Bad` row is a
        // concrete witness, so the rejection-completeness VC for E.Bad is
        // Verified with reason `witness` — no solver, and no false dead.
        WriteSource("test.trulic", """
            module Test.Reject

            error E { Bad }

            pure SafeDiv(b: Integer): Integer
              rejects E
              check b != 0 rejects E.Bad
            {
              return b

              verify "passes through" {
                (5) == 5
              }
              verify "rejects zero" {
                (0) rejects E.Bad
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var dump = string.Join("\n",
            run.Diagnostics.Select(d => $"  DIAG {d.Code}: {d.Message}")
                .Concat(run.Results.Select(r => $"  RES {r.EntryName} claim={r.Claim} = {r.State} ({r.Message})")));
        var rejectVc = run.Results.FirstOrDefault(r =>
            r.Claim == ModuleVcClaim.RejectionCompleteness
            && r.EntryName.Contains("Bad", StringComparison.Ordinal));
        Assert.True(rejectVc is not null, "no rejection VC found:\n" + dump);
        Assert.Equal(VerificationState.Verified, rejectVc.State);
        Assert.Contains("witness", rejectVc.Message);
    }

    [Fact]
    public void RejectionCompleteness_WitnessedByABracedRow_EndToEnd()
    {
        // A braced payload is one of the four spellings a row admits, and the
        // witness index credits the member every one of them names — so this
        // row discharges the VC witness-first, without the solver.
        WriteSource("test.trulic", """
            module Test.RejectBraced

            error E { Bad(Limit: Integer) }

            pure SafeDiv(b: Integer): Integer
              rejects E
              check b != 0 rejects E.Bad { Limit: 0 }
            {
              return b

              verify "passes through" {
                (5) == 5
              }
              verify "rejects zero" {
                (0) rejects E.Bad { Limit: 0 }
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var dump = string.Join("\n",
            run.Diagnostics.Select(d => $"  DIAG {d.Code}: {d.Message}")
                .Concat(run.Results.Select(r => $"  RES {r.EntryName} claim={r.Claim} = {r.State} ({r.Message})")));
        var matches = run.Results.Where(r =>
            r.Claim == ModuleVcClaim.RejectionCompleteness
            && r.EntryName.Contains("Bad", StringComparison.Ordinal)).ToList();
        Assert.True(matches.Count > 0, "no rejection VC found:\n" + dump);
        var rejectVc = Assert.Single(matches);
        Assert.Equal(VerificationState.Verified, rejectVc.State);
        Assert.Contains("witness", rejectVc.Message);
    }

    [Fact]
    public void AForallAndAVerify_Coexist_And_Both_Verified()
    {
        WriteSource("test.trulic", """
            module Test.PV

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "concrete" {
                (3) == 6
              }
              verify "double is plus self" forall (n) where n >= -1000000000 && n <= 1000000000 {
                (n) == n + n
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures,
            string.Join("; ", run.Diagnostics.Select(d => $"{d.Code}:{d.Message}")
                .Concat(run.Results.Select(r => $"{r.EntryName}={r.State} {r.Message}"))));
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void AFalseForallClaim_SurfacesAsFailed()
    {
        WriteSource("test.trulic", """
            module Test.PF

            pure Square(n: Integer): Integer
            {
              return n * n

              verify "concrete" {
                (3) == 9
              }
              verify "square equals double" forall (n) {
                (n) == n + n
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.True(run.HasFailures);
        var claim = run.Results.Single(r => r.EntryName.Contains("square_equals_double", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Failed, claim.State);
    }

    [Theory]
    [InlineData("(x, 1.0) == x")]
    [InlineData("(x, 1.0) is { it(x, 1.0) == x }")]
    public void ARoundedDivisionUnderARefusedDomain_TheSamplerFindsTheCounterexample(string assertion)
    {
        WriteSource("test.trulic", $$"""
            module Test.PR

            error MathError { DivideByZero }

            pure Round2(x: Decimal, n: Decimal): Rational
              rejects MathError
              check n != 0 rejects MathError.DivideByZero
            {
              return x / n rounded HalfUp to 2

              verify "concrete" {
                (10.0, 3.0) == 3.33
                (10.0, 0.0) rejects MathError.DivideByZero
              }
              verify "rounded identity" forall (x, scope: SampleScope) where scope.Values == scope.Values {
                {{assertion}}
              }
            }
            shape SampleScope { Values: List<Integer> }
            """);

        var run = VerifyRunner.Run(_tempDir);

        // Z3 refuses the `List` equality in the `where` clause, so the sampler
        // answers. Rounding to two places is not the identity, and a sample
        // with more places shows it.
        var claim = run.Results.Single(r => r.EntryName.Contains("rounded_identity", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Failed, claim.State);
        Assert.NotNull(claim.SampledCases);
        Assert.Contains("counter-example", claim.Message);
    }

    /// <summary>
    /// A true numeric claim with opaque collection equality is sampled. It is
    /// Verified, carries its case count, and still warns with TRULIC3006,
    /// because a sample is not a proof. The diagnostic is what trulic.json
    /// severity overrides (#194) and LSP consumers key off.
    /// </summary>
    [Theory]
    [InlineData("(n) == n / 2.0")]
    [InlineData("(n) is { it(n) == n / 2.0 }")]
    public void AClaimZ3Refuses_IsSampled_AndStillEmitsTRULIC3006(string assertion)
    {
        WriteSource("test.trulic", $$"""
            module Test.PR

            pure Halve(n: Decimal): Rational
            {
              return n / 2.0

              verify "concrete" { (4.0) == 2.0 }
              verify "halve identity" forall (n, scope: SampleScope) where scope.Values == scope.Values {
                {{assertion}}
              }
            }
            shape SampleScope { Values: List<Integer> }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        var sampled = run.Results.Single(r =>
            r.EntryName.Contains("halve_identity", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, sampled.State);
        Assert.True(sampled.SampledCases > 0, $"expected sampled cases, got {sampled.SampledCases}");
        Assert.Contains("sampled", sampled.Message);
        Assert.Contains("(Z3 refused to prove it: ", sampled.Message);

        var diag = Assert.Single(run.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ProofRefusedNonExactOperation);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("halve identity", diag.Message);
        // The warning names Z3's refusal and the case count; the sampler's
        // own detail stays on the result row, so a domain note prints once.
        Assert.Equal(200, sampled.SampledCases);
        Assert.Equal(
            "Forall claim 'halve identity' on `Test.PR.Halve` is sampled, not proven: "
                + "Z3 refused to prove it: equality at `List` is refused: type `List` has no declared equality the SMT encoder can expand (§3.7.5) — collections, envelopes, unions, traits and bare type parameters are opaque to the encoder, so the obligation is not discharged; "
                + "it held on 200 sampled case(s)",
            diag.Message);
    }

    // A lookup by name can read the parameter `T` as the declaration `T`. A union of one case then makes each two
    // values equal, and a shape gives inputs that no module holds.
    [Theory]
    [InlineData("union", "{ Solo }")]
    [InlineData("shape", "{ Name: Integer }")]
    public void ADeclarationNamedLikeATypeParameter_ChangesNoVerdict(string kind, string body)
    {
        (string Entry, VerificationState State, string? Message)[] Verdicts(string name)
        {
            WriteSource("test.trulic", $$"""
                module Test.TP

                {{kind}} {{name}} {{body}}

                error E { Equal }

                shape Pair<T> {
                  Left: T
                  Right: T
                }

                shape Apart<T> {
                  Left: T
                  Right: T
                  check Left != Right rejects E.Equal
                }

                union Switch<T> {
                  Start
                  Same
                  Other
                  transitions {
                    Compare(a: T, b: T) {
                      Start => Same when a == b
                      Start => Other when a != b
                      Start => Start
                    }
                  }
                }

                pure Same(p: Pair<Integer>): Boolean {
                  return p.Left == p.Right

                  verify "same" {
                    (Pair<Integer> { Left: 1, Right: 1 }) == true
                    (Pair<Integer> { Left: 1, Right: 2 }) == false
                  }

                  verify "always" forall (p) {
                    (p) == true
                  }
                }
                """);
            return [.. VerifyRunner.Run(_tempDir).Results.Select(r => (r.EntryName, r.State, r.Message))];
        }

        var verdicts = Verdicts("Unrelated");
        Assert.Equal(verdicts, Verdicts("T"));
        Assert.Equal(
            [
                ("Same_same_Case1", VerificationState.Verified),
                ("Same_same_Case2", VerificationState.Verified),
                ("forall_Same_always", VerificationState.Failed),
                ("vc.arrow.Switch.Compare.Start.0", VerificationState.Refused),
                ("vc.arrow.Switch.Compare.Start.1", VerificationState.Refused),
                ("vc.arrow.Switch.Compare.Start.2", VerificationState.Refused),
                ("vc.check.Apart", VerificationState.Refused),
            ],
            verdicts.Select(v => (v.Entry, v.State)).OrderBy(v => v.Entry, StringComparer.Ordinal));
        Assert.Equal("counter-example at case 1: p = Pair { Left: 1, Right: 2 }",
            verdicts.Single(v => v.State == VerificationState.Failed).Message);
    }

    // The value of a generic case has no sort in common with an Integer. An equation of the two is no formula: Z3
    // stopped the build on the guards, and gave a counterexample to a claim that always holds.
    [Fact]
    public void AComparisonOfAGenericCaseWithAnInteger_IsSampled_AndTheRowsRun()
    {
        WriteSource("test.trulic", """
            module Test.GC

            union Box<T> {
              Full(Item: T)
              Empty
            }

            pure Sort(p: Box<Integer>, n: Integer): Integer {
              return match p {
                Full(x) when x == n => 1
                Full(x) when x != n => 2
                Full(_) => 3
                Empty => 4
              }

              verify "sort" {
                (Box<Integer>.Full(1), 1) == 1
                (Box<Integer>.Full(1), 2) == 2
                (Box<Integer>.Empty, 0) == 4
              }
            }

            pure Either(p: Box<Integer>, n: Integer): Boolean {
              return match p {
                Full(x) => x == n || x != n
                Empty => true
              }

              verify "either" {
                (Box<Integer>.Full(1), 1) == true
                (Box<Integer>.Full(1), 2) == true
              }

              verify "always" forall (p, n) {
                (p, n) == true
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(6, run.Results.Count);
        Assert.All(run.Results, result => Assert.Equal(VerificationState.Verified, result.State));
        var claim = Assert.Single(run.Results, VerificationStatePolicy.IsForall);
        Assert.Equal("forall_Either_always", claim.EntryName);
        Assert.Equal(200, claim.SampledCases);
        Assert.StartsWith(
            "an equality compares `<T>` on one side and `Integer` on the other, and this tier encodes no common sort for the two",
            claim.SolverRefusal, StringComparison.Ordinal);
    }

    /// <summary>
    /// Only a claim Z3 proved enters the index of proven claims both drivers
    /// pass to the module VCs (ADR-0003). A sampled claim is Verified too, but
    /// it held on finitely many cases, so the index leaves it out.
    /// </summary>
    [Fact]
    public void ASampledClaim_IsNotAnAxiom_ForTheModuleVcs()
    {
        WriteSource("test.trulic", """
            module Test.AX

            pure Halve(n: Decimal): Rational
            {
              return n / 2.0

              verify "concrete" { (4.0) == 2.0 }
              verify "halve identity" forall (n, scope: SampleScope) where scope.Values == scope.Values {
                (n) == n / 2.0
              }
              verify "never more than itself plus one" forall (n, scope: SampleScope) where (n >= 0.0 && n <= 100.0) && scope.Values == scope.Values {
                (n) <= n + 1.0
              }
            }

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "concrete" { (3) == 6 }
              verify "double is plus self" forall (n) where n >= -1000 && n <= 1000 {
                (n) == n + n
              }
            }
            shape SampleScope { Values: List<Integer> }
            """);

        var run = VerifyRunner.Run(_tempDir);
        var foralls = run.Results
            .Where(r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(
            new[]
            {
                ("forall_Double_double_is_plus_self", VerificationState.Verified, false),
                ("forall_Halve_halve_identity", VerificationState.Verified, true),
                ("forall_Halve_never_more_than_itself_plus_one", VerificationState.Verified, true),
            },
            foralls
                .Select(r => (r.EntryName, r.State, r.SampledCases is not null))
                .OrderBy(t => t.EntryName, StringComparer.Ordinal)
                .ToArray());

        var axioms = VerifyRunner.BuildVerifiedProofIndex(foralls);

        Assert.Equal(
            new[] { "Test.AX.Double::forall_Double_double_is_plus_self" },
            axioms.Keys.ToArray());
    }

    /// <summary>
    /// A claim Z3 proves is never sampled: Verified with no case count.
    /// </summary>
    [Fact]
    public void AClaimZ3Proves_IsNotSampled()
    {
        WriteSource("test.trulic", """
            module Test.CT

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "concrete" {
                (3) == 6
              }
              verify "double is plus self" forall (n) where n >= -1000000000 && n <= 1000000000 {
                (n) == n + n
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        var proven = run.Results.Single(r => r.EntryName.Contains("double_is_plus_self", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, proven.State);
        Assert.Null(proven.SampledCases);
        Assert.DoesNotContain(run.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ProofRefusedNonExactOperation);
    }

    /// <summary>A binding that names no parameter and that no row pins
    /// (#1241, D12): <c>typo</c> is read only by a comparison.</summary>
    [Fact]
    public void Forall_Binding_With_Bogus_Name_Reports_TRULIC3009()
    {
        WriteSource("test.trulic", """
            module Test.B

            pure One(n: Integer): Integer
            {
              return n

              verify "concrete" { (1) == 1 }
              verify "bogus binding" forall (typo) where typo > 0 {
                (1) == 1
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Contains(run.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForallBindingUnresolved);
    }

    /// <summary>A binding that names no parameter takes its type from the
    /// row input it fills (#1241, D12), and the claim is proved over it.</summary>
    [Fact]
    public void Forall_Binding_Typed_By_Its_Row_Is_Verified()
    {
        WriteSource("test.trulic", """
            module Test.B

            pure Twice(n: Integer): Integer
            {
              return n + n

              verify "concrete" { (1) == 2 }
              verify "doubling adds" forall (k) where k >= -1000000000 && k <= 1000000000 {
                (k) == k + k
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures);
        var claim = run.Results.Single(r => r.EntryName.Contains("doubling_adds", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, claim.State);
    }

    /// <summary>
    /// Z3 refuses opaque collection equality and the sampler refuses the raw
    /// `String` it would have to draw. Neither tier answers, so the claim
    /// stays Refused with Z3's reason, and TRULIC3008 says both refused.
    /// </summary>
    private const string NeitherTierAnswers = """
        module Test.CD

        pure Halve(n: Decimal, s: String): Rational
        {
          return n / 2.0

          verify "concrete" { (4.0, "hi") == 2.0 }
          verify "tagged halve" forall (n, s, scope: SampleScope) where scope.Values == scope.Values {
            (n, s) == n / 2.0
          }
        }
        shape SampleScope { Values: List<Integer> }
        """;

    [Fact]
    public void AClaimNeitherTierAnswers_EmitsTRULIC3008()
    {
        WriteSource("test.trulic", NeitherTierAnswers);

        var run = VerifyRunner.Run(_tempDir);

        var diag = Assert.Single(run.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ForallSamplingRefused);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("tagged halve", diag.Message);
    }

    [Fact]
    public void AClaimNeitherTierAnswers_SurfacesAsRefused_WithZ3sReason()
    {
        WriteSource("test.trulic", NeitherTierAnswers);

        var run = VerifyRunner.Run(_tempDir);

        var refused = run.Results.Single(r =>
            r.EntryName.Contains("tagged_halve", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Refused, refused.State);
        Assert.Equal(0, refused.SampledCases);
        Assert.Equal(VerificationFailureReason.EqualityInexpressible, refused.Reason);
        Assert.Contains("the sampler did not answer either", refused.Message);
        Assert.Contains("raw String", refused.Message);
    }

    private static string ShadowedSubjectSource(string field, string arms = "_ => true") => $$"""
        module Test.FieldReject

        shape Payload { {{field}}: Integer }

        error Bad { NoValue }

        pure Pick(n: Integer): Payload
          rejects Bad
          check n >= 0 rejects Bad.NoValue
        {
          return Payload { {{field}}: n };

          verify "positive" { (0) == Payload { {{field}}: 0 } }
          verify "negative" { (-1) rejects Bad.NoValue }
          verify "member shadows function" forall (n) where n >= 0 {
            (n) is { match it(n) { {{arms}} } }
          }
        }
        """;

    /// <summary>
    /// A match over <c>it(…)</c> of a rejecting function, in a field predicate whose result has a member named like
    /// the function, is proven: the claim reads the subject as the member shadows the function's name there.
    /// </summary>
    [Fact]
    public void AMatchOverTheSubject_WhereAMemberShadowsTheFunction_IsProven()
    {
        WriteSource("test.trulic", ShadowedSubjectSource("Pick"));

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Analysis!.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(run.Diagnostics, d => d.Code == DiagnosticCodes.ProofUndischarged);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Pick_member_shadows_function");
        Assert.Equal(VerificationState.Verified, claim.State);
        Assert.Equal(CrossCheckKind.Confirmed, Assert.IsType<CrossCheck>(claim.CrossCheck).Kind);
    }

    /// <summary>
    /// The same claim over a member with another name matches over the rejecting call itself, which the proof tier
    /// does not encode.
    /// </summary>
    [Fact]
    public void AMatchOverTheSubject_OfARejectingFunction_IsUndischarged()
    {
        WriteSource("test.trulic", ShadowedSubjectSource("Size"));

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Analysis!.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Pick_member_shadows_function");
        Assert.Equal(VerificationState.Unverified, claim.State);
        var diag = Assert.Single(run.Diagnostics, d => d.Code == DiagnosticCodes.ProofUndischarged);
        Assert.Equal(
            "Forall claim 'member shadows function' on `Test.FieldReject.Pick` undischarged: encoder could not "
            + "translate construct: match over `Bad` kinds and a success value of type `Payload` (a match over a "
            + "rejecting call) is not encoded by the SMT expression encoder: the subject is the call's outcome, "
            + "which this tier has no sort for",
            diag.Message);
    }

    /// <summary>
    /// An error-kind arm over the shadowed subject is a pattern the proof tier does not encode, so the claim stays
    /// undischarged rather than disproven.
    /// </summary>
    [Fact]
    public void AnErrorKindArmOverTheSubject_WhereAMemberShadowsTheFunction_IsUndischarged()
    {
        WriteSource("test.trulic", ShadowedSubjectSource("Pick", "Bad.NoValue => false, _ => true"));

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Analysis!.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Pick_member_shadows_function");
        Assert.Equal(VerificationState.Unverified, claim.State);
        var diag = Assert.Single(run.Diagnostics, d => d.Code == DiagnosticCodes.ProofUndischarged);
        Assert.Equal(
            "Forall claim 'member shadows function' on `Test.FieldReject.Pick` undischarged: encoder could not "
            + "translate construct: match arm pattern `Bad.NoValue` is not encoded by the SMT expression "
            + "encoder",
            diag.Message);
    }

    /// <summary>
    /// The direct proof API types <c>it(…)</c> as the function even where a member shadows its name, so a match over a
    /// call that rejects in the domain (<c>it(n - 1)</c> at <c>n = 0</c>) stays unverified instead of proven. Only
    /// the property tiers' claim readers keep the shadowed reading.
    /// </summary>
    [Fact]
    public void TheDirectProofApi_TypesAShadowedSubjectAsTheFunction_AndDoesNotProveARejectingCall()
    {
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(ShadowedSubjectSource("Pick").Replace(
            "(n) is { match it(n) { _ => true } }", "(n) is { match it(n - 1) { _ => n > 0 } }", StringComparison.Ordinal));
        var hir = EngineModules.Bind(module);
        var fn = Assert.Single(hir.DeclarationsOf<BoundFunctionDecl>(), f => f.Name == "Pick");

        var result = ProofDischargeEngine.Discharge(Assert.Single(fn.Forall), fn, hir);

        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, result.Outcome);
    }

    [Fact]
    public void AnUnverifiedForallClaim_EmitsTRULIC3007_AlongsideItsResult()
    {
        WriteSource("test.trulic", """
            module Test.PU2

            pure Wrap(n: Integer): List<Integer>
            {
              return [n]

              verify "concrete" { (1) == [1] }
              verify "list identity" forall (n) {
                (n) == [n]
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var diag = Assert.Single(run.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ProofUndischarged);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("list identity", diag.Message);
    }

    /// <summary>
    /// The encoder cannot represent a List-returning function, so the
    /// discharge step throws EncoderUnknownException → Unverified. Only a
    /// refusal is sampled, so the claim stays Unverified.
    /// </summary>
    [Fact]
    public void AForallClaimOverAnUnsupportedBody_SurfacesAsUnverified()
    {
        WriteSource("test.trulic", """
            module Test.PU

            pure Wrap(n: Integer): List<Integer>
            {
              return [n]

              verify "concrete" { (1) == [1] }
              verify "list identity" forall (n) {
                (n) == [n]
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var claim = run.Results.Single(r =>
            r.EntryName.Contains("list_identity", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Unverified, claim.State);
        Assert.Null(claim.SampledCases);
    }

    /// <summary>
    /// The example file in <c>examples/PropertyVerification.trulic</c> is the
    /// developer-facing reference for `verify … forall`. It must go through
    /// the full pipeline cleanly: every verify row must pass, and every
    /// universal claim must end Verified, proven by Z3 or held by the
    /// sampler. If this test
    /// breaks, the example is no longer a working demonstration of the
    /// feature and the rendered docs underneath it are lying to readers.
    /// </summary>
    [Fact]
    public void PropertyVerification_Example_AllResultsVerified()
    {
        var examplePath = Path.Combine(
            AppContext.BaseDirectory, "examples", "PropertyVerification.trulic");
        Assert.True(File.Exists(examplePath),
            $"Example file missing at {examplePath}; ensure the .csproj copies it.");

        var run = VerifyRunner.RunFiles(new[] { examplePath });

        Assert.False(run.HasFailures,
            "Expected no failures. Diagnostics + results:\n" +
            string.Join("\n",
                run.Diagnostics.Select(d => $"  {d.Code}: {d.Message}")
                    .Concat(run.Results.Select(r => $"  {r.EntryName} = {r.State} ({r.Message})"))));

        // Every claim --- example rows and universal claims --- must end in
        // VerificationState.Verified. The example is curated so none of
        // them should land in Failed, Refused, or Unverified; if they do
        // the example needs a fix, not the test.
        Assert.NotEmpty(run.Results);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));

        // The four functions in the example each contribute at least one
        // entry to the result list. Spot-check the universal claims'
        // dispatch by name --- the manifest entry names are derived from
        // the module / function / block triple via the existing slug rule.
        Assert.Contains(run.Results,
            r => r.EntryName.Contains("doubling_equals_self_addition", StringComparison.Ordinal));
        Assert.Contains(run.Results,
            r => r.EntryName.Contains("addition_commutes", StringComparison.Ordinal));
        Assert.Contains(run.Results,
            r => r.EntryName.Contains("non_negative_input_passes_through_unchanged", StringComparison.Ordinal));
        Assert.Contains(run.Results,
            r => r.EntryName.Contains("non_negative_rate_never_inflates_a_non_negative_amount", StringComparison.Ordinal));
    }

    [Fact]
    public void AForallClaimWithNestedCalls_LowersAndDischarges()
    {
        WriteSource("test.trulic", """
            module Test.Nested

            pure Double(n: Integer): Integer
            {
              return n + n

              verify "double" {
                (2) == 4
              }
            }

            pure Quad(n: Integer): Integer
            {
              return n + n + n + n

              verify "quad" {
                (2) == 8
              }
              verify "quad is double-then-double" forall (n) where n >= -1000000000 && n <= 1000000000 {
                (n) == Double(Double(n))
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.False(run.HasFailures,
            "Expected no failures. Diagnostics + results:\n" +
            string.Join("\n",
                run.Diagnostics.Select(d => $"  {d.Code}: {d.Message}")
                    .Concat(run.Results.Select(r => $"  {r.EntryName} = {r.State} ({r.Message})"))));
        var claim = run.Results.Single(r =>
            r.EntryName.Contains("quad_is_double_then_double", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, claim.State);
    }

    /// <summary>
    /// Z3's refusal detail can itself end in a parenthesis, `(ADR-0009)`. The
    /// warning removes only the one parenthesis the sampled message wraps the
    /// refusal in, so the detail reaches the reader whole. Z3 cannot bound the
    /// conversion here, and no conversion fails, so the sampler holds.
    /// </summary>
    [Fact]
    public void ASampledWarning_KeepsAParenthesisTheRefusalEndsWith()
    {
        WriteSource("test.trulic", """
            module Repro.Defect

            pure Cents(x: Decimal): Decimal
            {
              return (x rounded HalfEven to 2).toDecimalExact()

              verify "row" { (0.035) == 0.04 }
              verify "within half a cent" forall (x) { (x) <= x + 0.005 }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        var sampled = run.Results.Single(r => r.EntryName == "forall_Cents_within_half_a_cent");
        var diag = Assert.Single(run.Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.ProofRefusedDefectReachable);
        Assert.Equal(
            "Forall claim 'within half a cent' on `Repro.Defect.Cents` is sampled, not proven: Z3 refused to prove it: "
            + "defect-freedom could not be established — the solver could not bound an intermediate to the Decimal "
            + "range; bound the input with a `where` clause on the claim or a `check` precondition so "
            + $"`Verified` can promise defect-freedom (ADR-0009); it held on {sampled.SampledCases} sampled case(s)",
            diag.Message);
    }

    [Fact]
    public void AVerifyAndAForallWithTheSameLabel_AreRefusedAtAnalysis()
    {
        // A function's verify labels, with or without `forall`, are one
        // namespace (TRULIC2156, #922): the run stops at analysis rather than
        // reporting two claims under one label.
        WriteSource("test.trulic", """
            module Test.NameCollision

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "shared" {
                (3) == 6
              }
              verify "shared" forall (n) where n >= -1000000000 && n <= 1000000000 {
                (n) == n + n
              }
            }
            """);

        var run = VerifyRunner.Run(_tempDir);

        Assert.Equal(
            [(7, 3), (10, 3)],
            run.Diagnostics
                .Where(d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.DuplicateVerifyLabel)
                .Select(d => (d.Location.Line, d.Location.Column)));
        Assert.DoesNotContain(run.Results, r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal));
    }

    private const string RetryModule = """
        module R.Del

        error DeletionError {
          GaveUp
        }

        union DeletionStatus {
          DeletionCandidate
          Failed

          transitions {
            init Failed

            Retry(attempts: Integer{note}) {
              Failed => DeletionCandidate when {guard}
              otherwise rejects DeletionError.GaveUp
            }

            verify "retries" {
              Retry(Failed, 2{arg}) == DeletionCandidate
              Retry(Failed, 3{arg}) rejects DeletionError.GaveUp
              Retry(DeletionCandidate, 1{arg}) rejects NotAllowed
            }
            verify "a retry returns to review" forall (attempts){where} {
              Retry(Failed, attempts{arg}) == {expected}
            }
          }
        }
        """;

    /// <summary>
    /// A warm build reruns a transition claim when the block's rows change, so a new row at 2 exposes the claim that
    /// contradicts it (#1933). An edit to a row leaves the random draws alone: the seed is the same for both rows that
    /// the claim survives.
    /// </summary>
    [Fact]
    public void AWarmTransitionClaimRunsTheEditedRowAndKeepsItsSeed()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var cache = ProofCache.ForRoot(root.FullName);
            VerificationResult Claim(int attempts)
            {
                var module = TrulicParser.Parse(RetryModule
                    .Replace("{note}", ", note: String", StringComparison.Ordinal)
                    .Replace("{arg}", ", \"x\"", StringComparison.Ordinal)
                    .Replace("{guard}", "attempts < 3", StringComparison.Ordinal)
                    .Replace("{where}", "", StringComparison.Ordinal)
                    .Replace("{expected}", "match attempts { 2 => Failed, _ => DeletionCandidate }", StringComparison.Ordinal)
                    .Replace("Retry(Failed, 2, \"x\") == DeletionCandidate",
                        $"Retry(Failed, {attempts}, \"x\") == DeletionCandidate", StringComparison.Ordinal));
                return Assert.Single(ProofConjectureDispatcher.Run([module], ["r.trulic"], cache).Results);
            }
            string Seed(VerificationResult result) =>
                System.Text.RegularExpressions.Regex.Match(result.Message ?? "", "seed 0x[0-9A-F]+").Value;

            var one = Claim(1);
            Assert.Equal(VerificationState.Verified, one.State);
            var zero = Claim(0);
            Assert.Equal(VerificationState.Verified, zero.State);
            Assert.NotEmpty(Seed(one));
            Assert.Equal(Seed(one), Seed(zero));
            var two = Claim(2);
            Assert.Equal(VerificationState.Failed, two.State);
            Assert.Equal("counter-example at case 0: attempts = 2", two.Message);
        }
        finally { root.Delete(recursive: true); }
    }

    /// <summary>
    /// A claim about a transition covers only the inputs the transition accepts (§6.9.6). A `String` parameter makes
    /// Z3 refuse the claim, so the sampler answers it and must skip each input the transition rejects (#1925). The
    /// same claim without the parameter is Z3's, the control. The sampler tries the block's own rows first (#1933):
    /// the row at 2 exposes a claim that contradicts it, with or without a filter, and supplies the one input a narrow
    /// guard accepts. A filter that excludes that input leaves the sampler no evidence: the claim stays unverified. A guard that overflows is a defect, not a refusal.
    /// </summary>
    [Theory]
    [InlineData(true, "attempts < 3", "", "DeletionCandidate", VerificationState.Verified, "sampled")]
    [InlineData(true, "attempts < 3", "", "(attempts >= 3 ? DeletionCandidate : Failed)", VerificationState.Failed, "counter-example at case 0: attempts = 2")]
    [InlineData(true, "attempts < 3", "", "match attempts { 2 => Failed, _ => DeletionCandidate }", VerificationState.Failed, "counter-example at case 0: attempts = 2")]
    [InlineData(true, "attempts < 3", " where attempts == 2", "match attempts { 2 => Failed, _ => DeletionCandidate }", VerificationState.Failed, "counter-example at case 0: attempts = 2")]
    [InlineData(true, "attempts == 2", "", "DeletionCandidate", VerificationState.Verified, "sampled(1)")]
    [InlineData(true, "attempts == 2", " where attempts > 2", "DeletionCandidate", VerificationState.Unverified, "no assertions were evaluated")]
    [InlineData(true, "attempts * 1000 < 3000", "", "DeletionCandidate", VerificationState.Failed, "defect (arithmetic overflow) at case 6: the result exceeds the Integer range; attempts = 9223372036854775807")]
    [InlineData(false, "attempts < 3", "", "DeletionCandidate", VerificationState.Verified, "proven")]
    [InlineData(false, "attempts < 3", "", "(attempts >= 3 ? DeletionCandidate : Failed)", VerificationState.Failed, "assertion row 1 (line 25) is falsifiable — counter-example: attempts = 0")]
    public void ATransitionClaim_HoldsOnlyOverTheInputsTheTransitionAccepts(
        bool withNote, string guard, string where, string expected, VerificationState state, string evidence)
    {
        WriteSource("r.trulic", RetryModule
            .Replace("{note}", withNote ? ", note: String" : "", StringComparison.Ordinal)
            .Replace("{arg}", withNote ? ", \"x\"" : "", StringComparison.Ordinal)
            .Replace("{guard}", guard, StringComparison.Ordinal)
            .Replace("{where}", where, StringComparison.Ordinal)
            .Replace("{expected}", expected, StringComparison.Ordinal));

        var run = VerifyRunner.Run(_tempDir);

        Assert.DoesNotContain(run.Analysis!.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_DeletionStatus_a_retry_returns_to_review");
        Assert.Equal(state, claim.State);
        switch (evidence)
        {
            case "sampled" or "sampled(1)":
                if (evidence == "sampled(1)") Assert.Equal(1, claim.SampledCases);
                else Assert.True(claim.SampledCases > 1);
                Assert.Equal(
                    "Forall claim 'a retry returns to review' on `R.Del.DeletionStatus` is sampled, not proven: Z3 refused "
                    + "to prove it: a `String` literal is refused: `\"x\"` has no term this encoder can state "
                    + $"(ADR-0028); it held on {claim.SampledCases} sampled case(s)",
                    Assert.Single(run.Diagnostics, d => d.Location.Line == 24).Message);
                break;
            case "proven":
                Assert.Null(claim.SampledCases);
                Assert.Equal(
                    new CrossCheck(CrossCheckKind.Confirmed, "sampled 97 cases, seed 0xDA83CC1376CAD680, no counter-example", 97),
                    claim.CrossCheck);
                Assert.DoesNotContain(run.Diagnostics, d => d.Location.Line == 24);
                break;
            case "no assertions were evaluated":
                Assert.Equal(0, claim.SampledCases);
                Assert.Equal(
                    "a `String` literal is refused: `\"x\"` has no term this encoder can state "
                    + "(ADR-0028); the sampler did not answer either: no assertions were evaluated in 200 attempted samples, "
                    + "seed 0x9FE0E84C3BCED904; samples per assertion (1: 0)",
                    claim.Message);
                Assert.Equal(DiagnosticCodes.ProofUndischarged,
                    Assert.Single(run.Diagnostics, d => d.Location.Line == 24).Code);
                break;
            default:
                Assert.Equal(evidence, claim.Message);
                break;
        }
    }
}
