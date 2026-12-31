using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using System.Text.Json;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Xunit;
using static Trulic.Compiler.Docs.DocReviewStatus;

namespace Trulic.Verification.Tests;

public sealed class DecisionReviewTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private const string Refund = """
        module Orders
        pure Refund(days: Integer): Boolean {
            return days <= 14 [#Window]
            verify "boundary" {
                (14) == true [#Window]
                (15) == false
            }
        }
        [#Window]: "How long?" {
            decision "Fourteen days."
            date "2026-10-12"
            because "Contract"
        }
        """;

    private VerifyRun Run(string source)
    {
        File.WriteAllText(Path.Combine(_root, "Orders.trulic"), source);
        var run = VerifyRunner.RunFiles(Directory.GetFiles(_root, "*.trulic"), cacheRoot: _root, configDirectory: _root);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        return run;
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void OnlyTheNamedExampleInTheSpecificationAffectsTheReview(bool copy, bool dotted)
    {
        const string account = """
            module Orders
            shape Account {
                Balance: Integer
                example Seeded { Balance: 10 }
            }

            """;
        var source = account + (copy ? """
            shape Order {
                Holder: Account
                example Copied [#Window] { Holder: Account.Seeded }
            }
            """ : """
            pure Double(n: Integer): Integer {
                return n * 2
                verify "minimum" { (50) >= Account.Seeded.Balance [#Window] }
            }
            """) + Settlement;
        if (dotted) source = source.ReplaceLineEndings("\n").Replace("Holder: Account\n", "Holder: Integer\n")
            .Replace("Holder: Account.Seeded }", "Holder: Account.Seeded.Balance }")
            .Replace("Account.Seeded.Balance", "Account.Seeded.Balance.mod(100)");
        Reviewed(source);
        var sibling = source.Replace("example Seeded", "example Other { Balance: 5 }\n    example Seeded");
        Assert.Equal(Current, Assert.Single(Reviews(Run(sibling))).Status);
        var changed = Assert.Single(Reviews(Run(source.Replace("Balance: 10", "Balance: 90"))));
        Assert.Equal(NeedsReview, changed.Status);
        Assert.Equal(["A dependency changed."], changed.Reasons);
    }

    [Fact]
    public void AnExampleOfTheTransitionHostDoesNotDependOnItsArrows()
    {
        const string source = """
            module Orders
            error E { Bad }
            union Light { Off, On }
            shape Lamp {
                State: Light
                Level: Integer
                example Dark { State: Light.Off, Level: 10 }
                example Dim { State: Light.Off, Level: Lamp.Dark.Level }
                transitions on State {
                    Go(x: Integer): Off => On check x > 0 rejects E.Bad
                    verify "states" {
                        Go(Lamp.Dark, 1) is { State: Light.On } [#Window]
                        Go(Lamp.Dim, 2) is { State: Light.On } [#Window]
                        Go(Lamp.Dark, 0) rejects E.Bad
                        Go(Lamp { State: Light.On, Level: 10 }, 1) rejects NotAllowed
                    }
                }
            }
            """ + Settlement;
        Reviewed(source);
        Assert.Equal([Current, Current], Reviews(Run(source.Replace("x > 0", "0 < x"))).Select(r => r.Status));
        Assert.Equal([NeedsReview, NeedsReview], Reviews(Run(source.Replace("Level: 10", "Level: 20"))).Select(r => r.Status));
    }

    [Fact]
    public void AReviewedSubjectCanAlsoSupplyAnExpectationThroughAnExample()
    {
        const string source = """
            module Orders
            shape Account {
                Balance: Integer
                example Seeded { Balance: Double(5) }
            }
            pure Double(n: Integer): Integer {
                return n * 2
                verify "minimum" { (50) >= Account.Seeded.Balance [#Window] }
            }
            """ + Settlement;
        Reviewed(source);
        var changed = Assert.Single(Reviews(Run(source.Replace("n * 2", "n + 50"))));
        Assert.Equal(NeedsReview, changed.Status);
        Assert.Equal(["A dependency changed."], changed.Reasons);
    }

    [Fact]
    public void AnAmbiguousReviewLeavesOtherDecisionsAlone()
    {
        var source = Refund.Replace("14 [#Window]", "14").Replace("(15) == false", "(15) == false [#Window]\n        (16) == false [#Other]")
            + Settlement.Replace("Window", "Other");
        Reviewed(source);
        var changed = source.Replace("(14)", "(13)").Replace("(15)", "(17)");
        var run = Run(changed[..changed.LastIndexOf("[#Other]:", StringComparison.Ordinal)] + "[#Other]: \"How long?\"");
        Assert.Equal(["Ambiguous match", "Ambiguous match", "Reopening"], run.Ledger.Pending.Select(p => p.Change).Order());
    }

    [Fact]
    public void AnAmbiguousMatchExcludesARowOnAnotherLiveFunction()
    {
        var source = Refund.Replace("14 [#Window]", "14").Replace("(15) == false", "(15) == false [#Window]")
            .Replace("[#Window]:", """
                pure Exchange(days: Integer): Boolean {
                    return days <= 30
                    verify "exchange" { (30) == true [#Window] }
                }
                [#Window]:
                """);
        Reviewed(source);
        var changed = source.Replace("(14)", "(13)").Replace("(15)", "(17)").Replace("(30) == true [#Window]", "(30) == true");
        Assert.Equal(["Ambiguous match", "Ambiguous match", "Detachment"], Run(changed).Ledger.Pending.Select(p => p.Change).Order());
    }

    [Fact]
    public void ADecisionCheckRunsOnlyMarkedExamplesAndClaims()
    {
        var path = Path.Combine(_root, "Orders.trulic");
        var source = Refund.Replace("(15) == false", """
            (15) == true
                }
                verify "rule" forall (days) [#Window] {
                    (days) == (days <= 14)
                }
                verify "unrelated" forall (days) {
                    (days) == true
            """);
        VerifyRun Check(string text) => VerifyRunner.RunParsed([ParsedSource.Parse(path, text)], _root,
            null, _root, null, default, decisionsOnly: true);
        var run = Check(source);
        Assert.Equal([5, 8], run.Results.Select(r => r.Line).Order());
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        Assert.All(run.DecisionReviews, r => Assert.True(r.Eligible));
        Assert.Equal(1, Check(source).ReusedRows);
        var edited = Check(source.Replace("(14) == true", "(14) == false"));
        Assert.Equal(0, edited.ReusedRows);
        Assert.Equal(5, Assert.Single(edited.Results.Where(r => r.State == VerificationState.Failed)).Line);
        Assert.Equal(5, Assert.Single(edited.DecisionReviews.Where(r => !r.Eligible)).Target.Marker.Location.Line);
    }

    [Fact]
    public void ReassigningATargetBetweenExistingDecisionsRequiresReview()
    {
        var source = Refund.Replace("(15) == false", "(15) == false [#Other]") + Settlement.Replace("Window", "Other");
        Reviewed(source);
        var run = Run(source.Replace("14 [#Window]", "14 [#Other]"));
        var moved = Assert.Single(run.DecisionReviews, r => r.Target.Marker.Location.Line == 3);
        Assert.Equal(["No review for this target."], moved.Target.Review!.Reasons);
    }

    [Fact]
    public void AFailedRowDoesNotHideAnotherRowsChangedObservation()
    {
        var source = Refund.Replace("Boolean", "Integer").Replace("days <= 14 [#Window]", "days")
            .Replace("\"boundary\" {", "\"boundary\" [#Window] {").Replace("== true [#Window]", "> 0").Replace("== false", "== 15");
        Reviewed(source);
        var run = Run(source.Replace("return days", "return 3"));
        Assert.Equal([VerificationState.Verified, VerificationState.Failed], run.Results.Select(r => r.State));
        Assert.Equal(["The result changed.", "Verification failed."], Assert.Single(Reviews(run)).Reasons);
    }

    [Fact]
    public void AnUnavailableFileDoesNotHideAnotherFilesChange()
    {
        var source = Refund.Replace("because", "reference \"a.txt\"\n    reference \"b.txt\"\n    because");
        var a = Path.Combine(_root, "a.txt");
        var b = Path.Combine(_root, "b.txt");
        File.WriteAllText(a, "First");
        File.WriteAllText(b, "Second");
        Reviewed(source);
        File.WriteAllText(a, "Changed");
        File.Delete(b);
        var run = VerifyRunner.RunFiles(Directory.GetFiles(_root, "*.trulic"), configDirectory: _root);
        Assert.Equal(2, run.DecisionReviews.Count);
        Assert.Equal(["A reference changed.", "A reference is unavailable."], Reviews(run)[0].Reasons);
        Assert.Equal(["A reference changed.", "A reference is unavailable.", "Verification evidence is unavailable."], Reviews(run)[1].Reasons);
    }

    [Fact]
    public void RejectedAliasRowsIncludeTheEffectiveInput()
    {
        const string source = """
            module Orders
            const Invalid: Integer = 0
            error RadiusError { NotPositive }
            type RadiusKm: Integer
                check "positive" value > 0 rejects RadiusError.NotPositive
                verify "boundary" {
                    (Invalid) rejects RadiusError.NotPositive [#Window]
                    (1) == 1
                }
            """ + Settlement;
        Reviewed(source);
        Assert.Equal(Current, Assert.Single(Reviews(Run(source))).Status);
        Assert.Equal(["A dependency changed.", "The inputs changed."], Assert.Single(Reviews(Run(source.Replace("= 0", "= -1")))).Reasons);
    }

    [Fact]
    public void SamplesTrackTheInputsAndResultsOfAcceptedCases()
    {
        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), """
            module Probe.Lib
            pure Twice(n: Integer): Integer {
                return n + n
                verify "one case" { (2) == 4 }
            }
            """);
        const string source = """
            module Orders
            import Probe.Lib
            pure Double(n: Integer): Integer {
                return n * 2
                verify "one case" { (2) == 4 }
                verify "matches" forall (n) where n >= 0 && n <= 100 [#Window] {
                    (n) == Probe.Lib.Twice(n)
                }
            }
            """ + Settlement;
        var original = Run(source[..^Settlement.Length].Replace(" [#Window]", ""));
        var baseline = Assert.Single(original.Results, VerificationStatePolicy.IsForall);
        Reviewed(source);
        var cached = Run(source);
        var marked = Assert.Single(cached.Results, VerificationStatePolicy.IsForall);
        Assert.Equal((baseline.State, baseline.SampledCases, baseline.Message), (marked.State, marked.SampledCases, marked.Message));
        Assert.Equal(original.ClaimOutcomes.SelectMany(c => c.Value), cached.ClaimOutcomes.SelectMany(c => c.Value));
        Assert.Equal(Current, Assert.Single(Reviews(cached)).Status);
        var rewritten = Run(source.Replace("return n * 2", "return 2 * n"));
        Assert.Equal(Current, Assert.Single(Reviews(rewritten)).Status);
        var run = Run(source.Replace("(2) == 4", "(3) == 6"));
        Assert.True(Assert.Single(run.Results, VerificationStatePolicy.IsForall).SampledCases > 0);
        Assert.Equal(["The inputs changed.", "The result changed."], Assert.Single(Reviews(run)).Reasons);
        var unchanged = Run(source);
        var claim = Assert.Single(unchanged.Results, VerificationStatePolicy.IsForall);
        var missing = DecisionReviews.Compare(unchanged.Analysis!, unchanged.ModuleFiles, _root,
            [claim with { Sample = null }], _ => { });
        Assert.Equal(Unconfirmed, Assert.Single(missing).Target.Review!.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RulesTrackReachableHostImplementations(bool throughExample)
    {
        File.WriteAllText(Path.Combine(_root, "Ext.trulic"), """
            extern module Test.Ext impl "Ext.impl.cs"
            public extern Offset(input: Integer): Integer
            """);
        const string implementation = """
            namespace Test.Ext;
            public static partial class ExtFunctions
            {
                private static partial long Offset__Impl(long input) =>
                    input < 0 ? throw new System.ArgumentException() : input + 1;
            }
            """;
        var path = Path.Combine(_root, "Ext.impl.cs");
        File.WriteAllText(path, implementation);
        var source = throughExample ? """
            module Orders
            import Test.Ext
            pure Seed(n: Integer): Integer {
                return match Test.Ext.Offset(n) { Unexpected => 0, v => v }
                verify "seed" {
                    (1) > 0
                    (-1) == 0
                }
            }
            shape Account {
                Balance: Integer
                example Seeded { Balance: Seed(1) }
            }
            shape Order {
                Holder: Account
                example Copied [#Window] { Holder: Account.Seeded }
            }
            """ + Settlement : """
            module Orders
            import Test.Ext
            pure Helper(n: Integer): Integer rejects ExternFault {
                return Test.Ext.Offset(n)
                verify "one" { (1) > 0 }
            }
            pure Total(n: Integer): Integer rejects ExternFault {
                return Helper(n) [#Window]
                verify "positive" { (1) > 0 }
            }
            """ + Settlement;
        Reviewed(source);
        Assert.Equal(Current, Assert.Single(Reviews(Run(source))).Status);
        File.WriteAllText(path, implementation.ReplaceLineEndings(implementation.Contains('\r') ? "\n" : "\r\n"));
        Assert.Equal(Current, Assert.Single(Reviews(Run(source))).Status);
        File.WriteAllText(path, implementation.Replace("+ 1", "+ 2"));
        Assert.Equal(["A dependency changed."], Assert.Single(Reviews(Run(source))).Reasons);
    }

    [Fact]
    public void EarlierTableRowsContributeTheirPatternsAndExcludeResults()
    {
        const string source = """
            module Orders
            pure Fee(zip: Integer, subtotal: Integer): Integer {
                return match (zip, subtotal) {
                    (1, _) => 15
                    (_, _) => 10 [#Window]
                }
                verify "grid" {
                    (1, 20) == 15
                    (2, 20) == 10
                }
            }
            """ + Settlement;
        Reviewed(source);
        Assert.Equal(Current, Assert.Single(Reviews(Run(source.Replace("15", "16")))).Status);
        Assert.Equal(NeedsReview, Assert.Single(Reviews(Run(source.Replace("(1,", "(3,")))).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReviewWithIncompleteDataCannotSupplyApproval(bool missingReference)
    {
        var json = Reviewed(Refund);
        var data = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        var fingerprint = data["reviews"]![1]!["fingerprint"]!;
        if (missingReference) fingerprint["references"] = System.Text.Json.Nodes.JsonNode.Parse("[null]");
        else fingerprint["evidence"] = null;
        var invalid = data.ToJsonString(ReviewFile.Options);
        Assert.NotEqual(json, invalid);
        File.WriteAllText(PathOfReview, invalid);
        var run = VerifyRunner.RunFiles(Directory.GetFiles(_root, "*.trulic"), configDirectory: _root);
        Assert.Equal(["TRULIC4030"], run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
        Assert.Equal([NeedsReview, NeedsReview], Reviews(run).Select(r => r.Status));
    }

    [Fact]
    public void ReplacingARuleWithAnExampleDoesNotCreateAnAmbiguousMatch()
    {
        Reviewed(Refund.Replace("true [#Window]", "true"));
        var run = Run(Refund.Replace("14 [#Window]", "14"));
        Assert.Equal(["No review for this target."], Assert.Single(Reviews(run)).Reasons);
    }

    [Fact]
    public void ADecisionRenameCannotDisambiguateTwoIdenticalRules()
    {
        const string source = """
            module Orders
            pure Refund(days: Integer): Boolean {
                return days <= 14 [#Window]
                verify "boundary" { (14) == true }
            }
            pure Extend(days: Integer): Boolean {
                return days <= 14 [#Window]
                verify "boundary" { (14) == true }
            }
            """ + Settlement;
        Reviewed(source);
        var renamedDecision = source.Replace("Window", "Limit");
        Assert.Equal([Current, Current], Reviews(Run(renamedDecision)).Select(r => r.Status));
        var renamed = renamedDecision.Replace("Refund", "Accept").Replace("Extend", "Renew");
        var reviews = Reviews(Run(renamed));
        Assert.Equal([NeedsReview, NeedsReview], reviews.Select(r => r.Status));
        Assert.All(reviews, r => Assert.Equal(["The match with a review is ambiguous."], r.Reasons));
    }

    [Fact]
    public void ATwoRowReviewRequiresBothObservations()
    {
        var source = Refund.Replace("Boolean", "Integer").Replace("days <= 14 [#Window]", "days")
            .Replace("\"boundary\" {", "\"boundary\" [#Window] {").Replace("== true [#Window]", "> 0").Replace("== false", "> 0");
        var data = System.Text.Json.Nodes.JsonNode.Parse(Reviewed(source))!;
        data["reviews"]![0]!["fingerprint"]!["evidence"]!.AsArray().RemoveAt(1);
        File.WriteAllText(PathOfReview, data.ToJsonString(ReviewFile.Options));
        File.WriteAllText(Path.Combine(_root, "Orders.trulic"), source.Replace("return days", "return 14"));
        var run = VerifyRunner.RunFiles(Directory.GetFiles(_root, "*.trulic"), configDirectory: _root);
        Assert.Equal([VerificationState.Verified, VerificationState.Verified], run.Results.Select(r => r.State));
        Assert.Equal(["TRULIC4030"], run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
        Assert.Equal(NeedsReview, Assert.Single(Reviews(run)).Status);
    }

    [Fact]
    public void InferredBinderTypesBelongToTheClaimAndItsRows()
    {
        const string source = """
            module Orders
            pure Identity(n: Integer): Integer {
                return n
                verify "one" { (1) == 1 }
                verify "identity" forall (n) [#Window] {
                    (n) == n [#Window]
                }
            }
            """ + Settlement;
        Reviewed(source);
        var run = Run(source.Replace("Integer", "Boolean").Replace("(1) == 1", "(true) == true"));
        Assert.True(VerificationStatePolicy.IsProven(Assert.Single(run.Results, VerificationStatePolicy.IsForall)));
        Assert.Equal([NeedsReview, NeedsReview], Reviews(run).Select(r => r.Status));
        Assert.All(Reviews(run), r => Assert.Equal(["The specification changed."], r.Reasons));
    }

    [Fact]
    public void ABindingCanRejectBeforeTheReviewedReturn()
    {
        const string source = """
            module Orders
            error E { Bad }
            pure Risky(n: Integer): Integer rejects E {
                if (n < 0) { reject E.Bad }
                return n
                verify "valid" { (1) == 1 }
                verify "invalid" { (-1) rejects E.Bad }
            }
            pure Refund(n: Integer, active: Boolean, early: Boolean): Integer rejects E {
                if (active) {
                    let x = Risky(n)
                    if (early) { return x }
                }
                return 0 [#Window]
                verify "one" { (1, true, true) == 1 }
                verify "fallback" {
                    (0, true, false) == 0
                    (1, true, false) == 0
                    (0, false, true) == 0
                    (-1, true, true) rejects E.Bad
                }
            }
            """ + Settlement;
        Reviewed(source);
        var run = Run(source.Replace("n < 0", "n <= 0").Replace("(0, true, false) == 0", "(0, true, false) rejects E.Bad"));
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
        Assert.Equal(["A dependency changed."], Assert.Single(Reviews(run)).Reasons);
    }

    [Theory]
    [InlineData("let _valid = Risky(n)")]
    [InlineData("if (n >= 0) { let _valid = Risky(n) }")]
    [InlineData("emit Notice.Accepted(Risky(n))")]
    public void EarlierEffectsCanPreventTheReviewedReturn(string statement)
    {
        var source = $$"""
            module Orders
            union Notice { Accepted(Value: Integer) }
            error E { Bad }
            pure Risky(n: Integer): Integer rejects E {
                if (n < 0) { reject E.Bad }
                return n
                verify "valid" { (1) == 1 }
                verify "invalid" { (-1) rejects E.Bad }
            }
            pure Refund(n: Integer): Integer rejects E {
                {{statement}}
                return 0 [#Window]
                verify "positive" { (1) == 0 }
                verify "zero" { (0) == 0 }
                verify "negative" { (-1) rejects E.Bad }
            }
            """ + Settlement;
        if (statement.StartsWith("if", StringComparison.Ordinal))
            source = source.Replace("negative\" { (-1) rejects E.Bad", "negative\" { (-1) == 0");
        Reviewed(source);
        var run = Run(source.Replace("n < 0", "n <= 0").Replace("(0) == 0", "(0) rejects E.Bad"));
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
        Assert.Equal(["A dependency changed."], Assert.Single(Reviews(run)).Reasons);
    }

    [Fact]
    public void RejectedTransitionsKeepProtectedErrorValuesInTheObservation()
    {
        const string source = """
            module Orders
            tag Secret redacts
            error E { Bad(@Secret Code: Integer) }
            union Light { Off, On }
            shape Lamp {
                State: Light
                transitions on State {
                    Go(x: Integer): Off => On check x > 0 rejects E.Bad(1)
                    verify "checks" {
                        Go(Lamp { State: Light.Off }, 1) is { State: Light.On }
                        Go(Lamp { State: Light.Off }, 0) rejects E.Bad [#Window]
                        Go(Lamp { State: Light.On }, 1) rejects NotAllowed
                    }
                }
            }
            """ + Settlement;
        Reviewed(source);
        Assert.Equal(Current, Assert.Single(Reviews(Run(source))).Status);
        Assert.Equal(Current, Assert.Single(Reviews(Run(source.Replace("x > 0", "0 < x")))).Status);
        var run = Run(source.Replace("Bad(1)", "Bad(2)"));
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
        Assert.Equal(["The result changed."], Assert.Single(Reviews(run)).Reasons);
    }

    [Fact]
    public void AGuardInsideALetDependsOnTheEarlierBinding()
    {
        const string source = """
            module Orders
            error E { Bad }
            pure Refund(days: Integer): Boolean rejects E {
                let limit = 10
                let _guard = match days < limit {
                    true => reject E.Bad
                    false => 0
                }
                return true [#Window]
                verify "invalid" { (1) rejects E.Bad }
                verify "valid" { (30) == true }
            }
            """ + Settlement;
        Reviewed(source);
        Assert.Equal(["The rule changed."], Assert.Single(Reviews(Run(source.Replace("limit = 10", "limit = 20")))).Reasons);
    }

    [Theory]
    [InlineData("type Item: Integer check value > 0 rejects Fault.Bad", "Item(n)")]
    [InlineData("shape Item {\n N: Integer\n check N > 0 rejects Fault.Bad\n}", "Item { N: n }")]
    [InlineData("shape Item {\n N: Integer\n check N > 0 rejects Fault.Bad\n}", "Item { N: 1 } with { N: n }")]
    public void CheckedValuesCanStopTheReviewedReturn(string declaration, string expression)
    {
        var source = $$"""
            module Orders
            error Fault { Bad }
            {{declaration}}
            pure Caller(n: Integer): Integer rejects Fault {
                let _item = {{expression}}
                return n [#Window]
                verify "values" {
                    (1) == 1
                    (0) rejects Fault.Bad
                    (-1) rejects Fault.Bad
                }
            }
            """ + Settlement;
        Reviewed(source);
        var run = Run(source.Replace("> 0", ">= 0").Replace("(0) rejects Fault.Bad", "(0) == 0"));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        Assert.Equal(["A dependency changed."], Assert.Single(Reviews(run)).Reasons);
    }

    [Fact]
    public void ACalendarShiftCanStopTheReviewedReturn()
    {
        const string source = """
            module Orders
            pure Due(start: Date): Date rejects CalendarShiftFault {
                let _due = start.plus(CalendarDuration.Months(1))
                return start [#Window]
                verify "month" {
                    ("2026-01-31") rejects CalendarShiftFault.NoSuchDayInMonth
                    ("2026-02-01") == "2026-02-01"
                }
            }
            """ + Settlement;
        Reviewed(source);
        var run = Run(source.Replace("Months(1)", "Months(3)"));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        Assert.Equal(["The rule changed."], Assert.Single(Reviews(run)).Reasons);
    }

    [Fact]
    public void AHandledRejectionDoesNotStopTheReviewedReturn()
    {
        const string source = """
            module Orders
            error E { Bad }
            pure Risky(n: Integer): Integer rejects E {
                if (n < 0) { reject E.Bad }
                return n
                verify "valid" { (1) == 1 }
                verify "invalid" { (-1) rejects E.Bad }
            }
            pure Refund(n: Integer): Integer {
                let _ignored = match Risky(n) { Bad => 0, v => v }
                return 0 [#Window]
                verify "paths" {
                    (1) == 0
                    (-1) == 0
                }
            }
            """ + Settlement;
        Reviewed(source);
        var run = Run(source.Replace("Bad => 0", "Bad => 1"));
        Assert.Equal(Current, Assert.Single(Reviews(run)).Status);
    }

    [Fact]
    public void AReviewCounterexampleStaysVisibleWithoutChangingTheVerifierVerdict()
    {
        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), """
            module Probe.Lib
            pure Twice(n: Integer): Integer {
                if (n == -913) { return 1 }
                return n
                verify "one" { (2) == 2 }
                verify "exception" { (-913) == 1 }
            }
            """);
        const string source = """
            module Orders
            import Probe.Lib
            pure Double(n: Integer): Integer {
                return n
                verify "one" { (2) == 2 }
                verify "matches" forall (n) [#Window] {
                    (n) == Probe.Lib.Twice(n)
                }
            }
            """ + Settlement;
        foreach (var run in new[] { Run(source), Run(source) })
        {
            var claim = Assert.Single(run.Results, VerificationStatePolicy.IsForall);
            Assert.Equal(VerificationState.Verified, claim.State);
            Assert.True(claim.SampledCases > 0);
            Assert.Equal(["No review for this target.", "The review sample failed (counter-example at case 10: n = -913)."],
                Assert.Single(Reviews(run)).Reasons);
        }
        var hidden = Run(source.Replace("[#Window]:", "tag Secret redacts\n@Secret\n[#Window]:"));
        Assert.Equal(["No review for this target.", "The review sample found a counterexample."],
            Assert.Single(Reviews(hidden)).Reasons);
        Assert.Equal("Restricted decision. Unconfirmed.", Assert.Single(hidden.Diagnostics, d => d.Code == "TRULIC4029").Message);
    }

    [Fact]
    public void ATransitionProofTracksTheHostDomainAndIgnoresEquivalentArrowChanges()
    {
        const string source = """
            module Orders
            error E { Bad }
            union Light { Off, On }
            shape Lamp {
                State: Light
                Level: Integer
                check Level > 0 rejects E.Bad
                transitions on State {
                    init Off
                    Go(x: Integer): Off => On check x > 0 rejects E.Bad
                    verify "states" {
                        Go(Lamp { State: Light.Off, Level: 10 }, 1) is { State: Light.On }
                        Go(Lamp { State: Light.Off, Level: 10 }, 0) rejects E.Bad
                        Go(Lamp { State: Light.On, Level: 10 }, 1) rejects NotAllowed
                    }
                    verify "always" forall (l: Lamp, x: Integer) where l.State == Light.Off && x > 0 [#Window] {
                        Go(l, x) is { State: Light.On }
                    }
                }
            }
            pure LevelOf(n: Integer): Integer rejects E {
                let l = Lamp { State: Light.Off, Level: n }
                return l.Level
                verify "levels" {
                    (0) rejects E.Bad
                    (10) == 10
                }
            }
            """ + Settlement;
        Reviewed(source);
        var same = Run(source.Replace("check x > 0", "check 0 < x"));
        Assert.True(VerificationStatePolicy.IsProven(Assert.Single(same.Results, VerificationStatePolicy.IsForall)));
        Assert.Equal(Current, Assert.Single(Reviews(same)).Status);
        var narrowed = Run(source.Replace("Level > 0", "Level > 1"));
        Assert.True(VerificationStatePolicy.IsProven(Assert.Single(narrowed.Results, VerificationStatePolicy.IsForall)));
        Assert.Equal(["A dependency changed."], Assert.Single(Reviews(narrowed)).Reasons);
    }

    [Fact]
    public void SettlementDoesNotApproveTheImplementation()
    {
        var run = Run(Refund);
        Assert.Equal([VerificationState.Verified, VerificationState.Verified], run.Results.Select(r => r.State));
        Assert.Equal(["TRULIC4028", "TRULIC4028"], run.Diagnostics.Where(d => d.Code.StartsWith("TRULIC402", StringComparison.Ordinal)).Select(d => d.Code));
        Assert.Empty(Directory.GetFiles(_root, "*.decisions.json"));
    }

    [Fact]
    public void AProofCannotSilentlyBecomeASample()
    {
        var source = Refund.ReplaceLineEndings("\n").Replace("true [#Window]", "true").Replace("    }\n}", """
                }
                verify "all days" forall (days) [#Window] {
                    (days) == (days <= 14)
                }
            }
            """);
        Reviewed(source);
        var run = Run(source);
        var claim = Assert.Single(run.Results, VerificationStatePolicy.IsForall);
        Assert.True(VerificationStatePolicy.IsProven(claim));
        Assert.Equal([Current, Current], Reviews(run).Select(r => r.Status));
        foreach (var (state, cases, status, sampled) in new[]
        {
            (VerificationState.Verified, 10, NeedsReview, true),
            (VerificationState.Refused, 0, Unconfirmed, false),
            (VerificationState.Unverified, 10, Unconfirmed, false),
            (VerificationState.Failed, 10, Unconfirmed, false),
        })
        {
            var comparison = DecisionReviews.Compare(run.Analysis!, run.ModuleFiles, _root,
                [claim with { State = state, SampledCases = cases,
                    Sample = new(10, 0, 0, 10, 0, [10]) { Observations = [new("inputs", "outputs")] } }], _ => { })[1];
            Assert.Equal(status, comparison.Target.Review!.Status);
            Assert.Equal(sampled, comparison.Evidence!.Sampled);
            if (sampled) Assert.Equal(["The evidence strength changed."], comparison.Target.Review.Reasons);
        }
    }

    [Fact]
    public void AChangedObservationMattersEvenWhenTheVerdictPasses()
    {
        var source = Refund.Replace("Boolean", "Integer").Replace("days <= 14", "days")
            .Replace("== true", "> 0").Replace("== false", "> 0");
        Reviewed(source);
        var run = Run(source.Replace("return days", "return 2"));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        Assert.Equal(["The result changed."], Reviews(run)[1].Reasons);
    }

    [Fact]
    public void SeparateExamplesDoNotInvalidateADeclaration()
    {
        var source = Refund.Replace(": Boolean {", ": Boolean [#Window] {")
            .Replace("14 [#Window]", "14").Replace("true [#Window]", "true");
        Reviewed(source);
        var run = Run(source.Replace("Refund", "Accept").Replace("(15) == false", "(16) == false"));
        Assert.Equal(Current, Assert.Single(Reviews(run)).Status);
    }

    [Fact]
    public void MovingTheSameReturnToTheOppositeBranchChangesItsCondition()
    {
        var source = Refund.Replace("return days <= 14 [#Window]",
            "if (days <= 14) { return true [#Window] } else { return true }").Replace("(15) == false", "(15) == true");
        Reviewed(source);
        var moved = source.Replace("true [#Window] } else { return true", "true } else { return true [#Window]");
        Assert.Equal([NeedsReview, Current], Reviews(Run(moved)).Select(r => r.Status));
    }

    [Fact]
    public void ANewTargetDoesNotInheritAnExistingReview()
    {
        Reviewed(Refund);
        var run = Run(Refund.Replace("(15) == false", "(15) == false [#Window]"));
        Assert.Equal([Current, Current, NeedsReview], Reviews(run).Select(r => r.Status));
        Assert.Equal(["No review for this target."], Reviews(run)[2].Reasons);
    }

    [Fact]
    public void ACorruptReviewFileCannotSupplyApproval()
    {
        File.WriteAllText(PathOfReview, "{");
        File.WriteAllText(Path.Combine(_root, "Orders.trulic"), Refund);
        var run = VerifyRunner.RunFiles(Directory.GetFiles(_root, "*.trulic"), configDirectory: _root);
        Assert.Equal(["TRULIC4030"], run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
        Assert.Equal([NeedsReview, NeedsReview], Reviews(run).Select(r => r.Status));
        Assert.Equal("{", File.ReadAllText(PathOfReview));
    }

    private const string Settlement = """

        [#Window]: "How long?" {
            decision "Fourteen days."
            date "2026-10-12"
            because "Contract"
        }
        """;

    [Fact]
    public void AListOfProtectedRecordsHasStableButValueSensitiveInputs()
    {
        const string source = """
            module Orders
            tag Secret redacts
            shape Item {
                @Secret
                Pin: Integer
            }
            pure Count(items: List<Item>): Integer {
                return items.Length
                verify "one" {
                    ([Item { Pin: 71 }]) == 1 [#Window]
                }
            }
            """ + Settlement;
        Reviewed(source);
        Assert.Equal(Current, Assert.Single(Reviews(Run(source))).Status);
        var changed = Assert.Single(Reviews(Run(source.Replace("71", "72"))));
        Assert.Equal(["The specification changed.", "The inputs changed."], changed.Reasons);
    }

    [Fact]
    public void ProofTracksTheOracleAndTheDomain()
    {
        const string source = """
            module Orders
            const Limit: Integer = 14
            pure Refund(days: Integer): Boolean {
                return days <= Limit
                verify "zero" { (0) == true }
                verify "all" forall (days) where days <= 100 [#Window] {
                    (days) == (days <= Limit) [#Window]
                }
            }
            """ + Settlement;
        Reviewed(source);
        Assert.Equal([Current, Current], Reviews(Run(source)).Select(r => r.Status));
        var changed = Run(source.Replace("14", "30"));
        Assert.True(VerificationStatePolicy.IsProven(Assert.Single(changed.Results, VerificationStatePolicy.IsForall)));
        Assert.All(Reviews(changed), r => Assert.Equal(["A dependency changed."], r.Reasons));
        Assert.Equal([NeedsReview, NeedsReview], Reviews(Run(source.Replace("100", "99"))).Select(r => r.Status));
    }

    [Fact]
    public void ChangingTheNestingOfEarlierExitsChangesReachability()
    {
        const string source = """
            module Orders
            pure Refund(a: Boolean, b: Boolean): Boolean {
                if (a) { return false }
                if (b) { return false }
                return true [#Window]
                verify "paths" {
                    (a: true, b: true) == false
                    (a: false, b: true) == false
                    (a: false, b: false) == true
                }
            }
            """ + Settlement;
        Reviewed(source);
        var changed = source.ReplaceLineEndings("\n").Replace("if (a) { return false }\n    if (b) { return false }",
            "if (b) { if (a) { return false } }").Replace("(a: false, b: true) == false", "(a: false, b: true) == true");
        Assert.Equal(["The rule changed."], Assert.Single(Reviews(Run(changed))).Reasons);
    }

    [Fact]
    public void DetachingAnExampleOnAnotherLiveSubjectDoesNotMakeAnEditAmbiguous()
    {
        const string source = """
            module Orders
            pure Refund(days: Integer): Boolean {
                return days <= 14
                verify "refund" { (14) == true [#Window] }
            }
            pure Exchange(days: Integer): Boolean {
                return days <= 30
                verify "exchange" { (30) == true [#Window] }
            }
            """ + Settlement;
        Reviewed(source);
        var run = Run(source.Replace("(14) == true [#Window]", "(14) == true").Replace("(30)", "(29)"));
        Assert.Equal(["Detachment"], run.Ledger.Pending.Select(p => p.Change));
        Assert.Equal(["The specification changed.", "The inputs changed."], Assert.Single(Reviews(run)).Reasons);
    }

    [Fact]
    public void ADeletedFunctionCannotSupplyApprovalToAnExistingReviewedSubject()
    {
        const string refund = """
            pure Refund(days: Integer): Boolean {
                return days <= 14
                verify "refund" { (15) == false [#Window] }
            }

            """;
        const string exchange = """
            pure Exchange(days: Integer): Boolean {
                return days <= 14
                verify "exchange" {
                    (14) == true [#Window]
                    (15) == false
                }
            }
            """;
        Reviewed("module Orders\n" + refund + exchange + Settlement);
        var changed = exchange.Replace("true [#Window]", "true").Replace("== false", "== false [#Window]");
        var run = Run("module Orders\n" + changed + Settlement);
        Assert.Equal(NeedsReview, Assert.Single(Reviews(run)).Status);
        Assert.Equal(["Detachment"], run.Ledger.Pending.Select(p => p.Change));
    }

    [Fact]
    public void ASeparateRemovalDoesNotPreventAUniqueDecisionRename()
    {
        const string rules = """
            module Orders
            pure Refund(days: Integer): Boolean {
                return days <= 14
                verify "refund" { (14) == true [#Window] }
            }
            pure Exchange(days: Integer): Boolean {
                return days <= 30
                verify "exchange" { (14) == true [#Other] }
            }
            """;
        Reviewed(rules + Settlement + Settlement.Replace("Window", "Other"));
        var run = Run((rules.Replace(" [#Other]", "") + Settlement).Replace("Window", "New"));
        Assert.Equal(["Removal"], run.Ledger.Pending.Select(p => p.Change));
        Assert.Equal(Current, Assert.Single(Reviews(run)).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADecisionSplitOrMergeDoesNotTransferReviews(bool split)
    {
        var separate = Refund.Replace("true [#Window]", "true [#Other]") + Settlement.Replace("Window", "Other");
        var together = Refund.Replace("Window", "Combined");
        Reviewed(split ? together : separate);
        var run = Run(split ? separate : together);
        Assert.Equal(["Ambiguous match", "Ambiguous match"], run.Ledger.Pending.Select(p => p.Change));
        Assert.All(Reviews(run), review => Assert.Equal(NeedsReview, review.Status));
    }

    [Fact]
    public void ANewDecisionOnAnotherFunctionCannotHideARemoval()
    {
        const string rules = """
            module Orders
            pure Refund(days: Integer): Boolean {
                return days <= 14
                verify "boundary" {
                    (14) == true [#Window]
                    (15) == false [#Other]
                }
            }
            pure Exchange(days: Integer): Boolean {
                return days <= 14
                verify "exchange" { (14) == true }
            }
            """;
        Reviewed(rules + Settlement + Settlement.Replace("Window", "Other"));
        var changed = rules.Replace(" [#Window]", "").Replace(" [#Other]", "")
            .Replace("(14) == true }", "(14) == true [#New] }") + Settlement.Replace("Window", "New");
        var run = Run(changed);
        Assert.Equal(["Removal", "Removal"], run.Ledger.Pending.Select(p => p.Change));
        Assert.Equal(["No review for this target."], Assert.Single(Reviews(run)).Reasons);
    }

    [Fact]
    public void AnExampleThatSwitchesBetweenExistingSubjectsNeedsReview()
    {
        var source = Refund.Replace("14 [#Window]", "14").Replace("[#Window]:", """
            pure Loan(days: Integer): Boolean {
                return days <= 20
                verify "same" { (14) == true }
            }
            [#Window]:
            """);
        Reviewed(source);
        var moved = source.Replace("true [#Window]", "true").Replace("true }", "true [#Window] }");
        Assert.Equal(NeedsReview, Assert.Single(Reviews(Run(moved))).Status);
    }

    [Fact]
    public void EarlierArmsContributeOnlyTheirPatternsAndGuards()
    {
        const string source = """
            module Orders
            pure Fee(code: Integer, flag: Boolean): Integer {
                match code {
                    1 => if (flag) { return 1 } else { return 2 }
                    _ => { return 3 [#Window] }
                }
                verify "all paths" {
                    (1, true) == 1
                    (1, false) == 2
                    (0, false) == 3
                }
            }
            """ + Settlement;
        Reviewed(source);
        var other = source.Replace("return 1", "return 4").Replace("== 1", "== 4");
        Assert.Equal(Current, Assert.Single(Reviews(Run(other))).Status);
        var pattern = source.Replace("1 =>", "4 =>").Replace("(1,", "(4,");
        Assert.Equal(NeedsReview, Assert.Single(Reviews(Run(pattern))).Status);
    }

    [Fact]
    public void ABindingInsideAnEarlierGuardControlsTheFinalReturn()
    {
        const string source = """
            module Orders
            pure Refund(days: Integer): Boolean {
                if (days > 0) {
                    let threshold = 10
                    if (days < threshold) { return false }
                }
                return true [#Window]
                verify "paths" {
                    (0) == true
                    (1) == false
                    (15) == true
                }
            }
            """ + Settlement;
        Reviewed(source);
        var changed = Run(source.Replace("threshold = 10", "threshold = 12"));
        Assert.Equal(["The rule changed."], Assert.Single(Reviews(changed)).Reasons);
    }

    [Fact]
    public void TheSourceStateControlsATransitionCheck()
    {
        const string source = """
            module Orders
            error E { Bad }
            union Light { Off, Dim, On }
            shape Lamp {
                State: Light
                transitions on State {
                    Go(x: Integer): Off => On check x > 0 rejects E.Bad [#Window]
                    verify "checks" {
                        Go(Lamp { State: Light.Off }, 1) is { State: Light.On }
                        Go(Lamp { State: Light.Off }, 0) rejects E.Bad
                        Go(Lamp { State: Light.On }, 1) rejects NotAllowed
                    }
                }
            }
            """ + Settlement;
        Reviewed(source);
        var moved = source.Replace("Off =>", "Dim =>").Replace("Light.Off", "Light.Dim");
        Assert.Equal(NeedsReview, Assert.Single(Reviews(Run(moved))).Status);
    }

    private string PathOfReview => Path.Combine(_root, "Orders.decisions.json");

    private string Reviewed(string source)
    {
        var run = Run(source);
        var file = new ReviewFile(1, run.DecisionReviews.Select(r =>
            new ReviewedTarget(r.Current, "River", new DateOnly(2026, 10, 13))).ToArray());
        var json = JsonSerializer.Serialize(file, ReviewFile.Options);
        File.WriteAllText(PathOfReview, json);
        return json;
    }

    private static DocDecisionReview[] Reviews(VerifyRun run) =>
        run.DecisionReviews.Select(r => r.Target.Review!).ToArray();

    [Fact]
    public void TheRuleAndTheExampleHaveIndependentReviews()
    {
        var json = Reviewed(Refund);
        Assert.DoesNotContain("Fourteen", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Window", json, StringComparison.Ordinal);
        Assert.Equal([Current, Current], Reviews(Run(Refund)).Select(r => r.Status));
        var rewrite = Run(Refund.Replace("days <= 14", "days < 15"));
        Assert.Equal([NeedsReview, Current], Reviews(rewrite).Select(r => r.Status));
        Assert.Equal(["The rule changed."], Reviews(rewrite)[0].Reasons);
        var boundary = Run(Refund.Replace("days <= 14", "days < 14").Replace("(14) == true", "(13) == true")
            .Replace("(15) == false", "(14) == false"));
        Assert.All(boundary.Results, row => Assert.Equal(VerificationState.Verified, row.State));
        Assert.Equal([NeedsReview, NeedsReview], Reviews(boundary).Select(r => r.Status));
        Assert.Equal(["The specification changed.", "The inputs changed."], Reviews(boundary)[1].Reasons);
        var answer = Run(Refund.Replace("Contract", "New contract"));
        Assert.All(Reviews(answer), r => Assert.Equal(["The business answer changed."], r.Reasons));
        Assert.Equal(json, File.ReadAllText(PathOfReview));
    }

    [Fact]
    public void PublicAndProtectedReviewsInAllFormats()
    {
        foreach (var secret in new[] { false, true })
        {
            var run = Run(secret ? Refund.Replace("[#Window]:", "tag Secret redacts\n@Secret\n[#Window]:") : Refund);
            var system = DocSystemBuilder.Build(run.Modules, run.Analysis).System;
            var decision = Assert.Single(system.Decisions);
            Assert.Equal(NeedsReview, decision.Review!.Status);
            Assert.Equal(secret ? 0 : 2, decision.Targets.Count);
            var log = DocumentationMarkdownEmitter.EmitDecisions(system)!;
            var html = DocumentationHtmlEmitter.Emit(system, [new("decisions", "Decision log", log, null),
                .. DocumentationMarkdownEmitter.ModulePages(system, "mark")], "", "mark");
            foreach (var output in new[] { log, html, DocumentationJsonEmitter.Emit(system) })
            {
                Assert.Equal(!secret, output.Contains("No review for this target.", StringComparison.Ordinal));
                Assert.Equal(!secret, output.Contains("Fourteen days.", StringComparison.Ordinal));
            }
            Assert.Contains("Needs review", log, StringComparison.Ordinal);
            Assert.Contains("Needs review", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PreserveOnlyUnambiguousRenamesAndIgnoreEditorialChanges()
    {
        Reviewed(Refund);
        var run = Run(Refund.Replace("Window", "Limit").Replace("Refund", "Accept")
            .Replace("because", "context \"Discuss later\"\n    because").Replace("return", "// note\n    return"));
        Assert.Equal([Current, Current], Reviews(run).Select(r => r.Status));
    }

    [Fact]
    public void FileAndAnswerChangesGiveBothReasons()
    {
        var source = Refund.Replace("because", "reference \"memo.txt\"\n    because");
        var path = Path.Combine(_root, "memo.txt");
        File.WriteAllText(path, "First");
        Reviewed(source);
        File.WriteAllText(path, "Second");
        var changed = Run(source.Replace("Contract", "Policy"));
        Assert.All(Reviews(changed), r => Assert.Equal(["The business answer changed.", "A reference changed."], r.Reasons));
    }

    [Fact]
    public void GuardsAndDependenciesControlAReviewedReturn()
    {
        var path = Path.Combine(_root, "Rates.trulic");
        File.WriteAllText(path, "module Rates\nconst Limit: Integer = 0");
        var source = Refund.Replace("module Orders", "module Orders\nimport Rates")
            .Replace("(15) == false", "(15) == false\n        (0) == false")
            .Replace("return days", "let threshold = Rates.Limit + 1\n    if (days < threshold) { return false }\n    return days");
        Reviewed(source);
        var other = Run(source.Replace("return false", "return true").Replace("(0) == false", "(0) == true"));
        Assert.Equal([Current, Current], Reviews(other).Select(r => r.Status));
        var guard = Run(source.Replace("< threshold", "<= threshold"));
        Assert.Equal(["The rule changed."], Reviews(guard)[0].Reasons);
        File.WriteAllText(path, "module Rates\nconst Limit: Integer = 1");
        Assert.Equal(["A dependency changed."], Reviews(Run(source))[0].Reasons);
    }

    [Fact]
    public void MissingEvidenceAndChangesAreIndependentAndRecover()
    {
        var block = Refund.Replace("\"boundary\" {", "\"boundary\" [#Window] {").Replace("true [#Window]", "true");
        Reviewed(block);
        var run = Run(block.Replace("days <= 14", "days < 15"));
        var diagnostics = new System.Collections.Generic.List<Trulic.Compiler.Analysis.ModuleDiagnostic>();
        var compared = DecisionReviews.Compare(run.Analysis!, run.ModuleFiles, _root, [run.Results[0]], diagnostics.Add);
        Assert.Equal([NeedsReview, Unconfirmed], compared.Select(c => c.Target.Review!.Status));
        var aggregate = compared[0].Decision.Review!;
        Assert.Equal(NeedsReview, aggregate.Status);
        Assert.Equal(["The rule changed.", "Verification evidence is unavailable."], aggregate.Reasons);
        Assert.Equal(["TRULIC4028", "TRULIC4029"], diagnostics.Select(d => d.Diagnostic.Code));
        Assert.Equal([Current, Current], Reviews(Run(block)).Select(r => r.Status));
    }
}
