using Microsoft.Z3;
using Trulic.Runtime.Verification;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class RationalOperationalEvidenceTests
{
    [Theory]
    [InlineData("shape")]
    [InlineData("entity")]
    public void RecordOutcomeLoss_KeepsCheckedNamespace(string kind)
    {
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse($$"""
            module RecordLoss
            {{kind}} Fine {
              Id: Integer
              N: Rational
              check N rounded Floor to 2000 == N rejects Coarse
            }
            pure Fine(): Integer verify "one" { () == 1 } { return 1; }
            """);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var run = VerifyRunner.RunParsed([new ParsedSource("record.trulic", module, [])], null, null, null, null, default);
        var loss = Assert.Single(run.Results, row => row.Claim == ModuleVcClaim.OutcomeReachability);
        Assert.Equal("check:RecordLoss.Fine", loss.TargetFunction);
        var concrete = Assert.Single(run.Results, row => VerificationStatePolicy.ClaimKindOf(row) == VerificationPolicy.ClaimKind.Verify);
        Assert.Equal("RecordLoss.Fine", concrete.TargetFunction);
        Assert.Equal(VerificationState.Verified, concrete.State);
        Assert.Equal(VerificationState.Unverified, loss.State);
        Assert.Equal(VerificationFailureReason.OperationalResourceFailure, loss.Reason);
        Assert.Null(loss.Witness);
    }

    [Fact]
    public void TransitionOutcomeLoss_IsNotAFailedConcreteRow()
    {
        const string source = """
            module ArrowLoss

            error Failure { Guard }

            union Phase { Open }

            shape Wallet {
              Status: Phase
              Balance: Rational
              transitions on Status {
                Set(x: Rational) {
                  Open => Open when x >= 0 with { Balance: x rounded Floor to 2000 }
                  otherwise rejects Failure.Guard
                }
                verify "zero" { Set(Wallet { Status: Phase.Open, Balance: 0 }, 0) is { Balance: 0 } }
                verify "negative" { Set(Wallet { Status: Phase.Open, Balance: 0 }, -1) rejects Failure.Guard }
              }
            }
            """;
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(source);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var run = VerifyRunner.RunParsed([new ParsedSource("transition.trulic", module, [])], null, null, null, null, default);
        var loss = Assert.Single(run.Results, row => row.Claim == ModuleVcClaim.OutcomeReachability);
        Assert.Equal("ArrowLoss.Wallet.Set", loss.TargetFunction);
        Assert.Equal(VerificationState.Unverified, loss.State);
        Assert.Equal(VerificationFailureReason.OperationalResourceFailure, loss.Reason);
        Assert.Equal(2, run.Results.Count(row => VerificationStatePolicy.ClaimKindOf(row) == VerificationPolicy.ClaimKind.Verify));
        Assert.Empty(MutationBaseline.SkippedTargetsOf(run));
        Assert.True(MutationBaseline.From(run, config: null).IsOk);
    }

    [Fact]
    public void Suggestions_RejectAnAlreadyCancelledRequest()
    {
        using var cancellation = new System.Threading.CancellationTokenSource();
        cancellation.Cancel();
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse("module CancelSuggestion\npure F(): Integer { return 0; }");
        var asked = new Dictionary<string, IReadOnlyList<Trulic.Verification.Coverage.OutcomeKey>> { ["CancelSuggestion.F"] = [] };
        Assert.Throws<OperationCanceledException>(() => RowSuggestion.Rows([module], asked, cancellation.Token));
    }

    [Fact]
    public void IncrementalOutcomeBudget_ReportsOperationalLossWithoutDeadCredit()
    {
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse("""
            module IncrementalBudget
            pure F(x: Rational, flag: Boolean): Rational
              verify "zero" { (1, false) == 0 }
            { if (flag) { return x rounded Floor to 2000; } return 0; }
            """);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        using var driver = IncrementalDriver.Create([("budget.trulic", module)], configuredSeverities: null);
        var entry = Assert.Single(driver.ListEntries(), e => e.Kind == EntryKind.DeadOutcomes);
        var run = driver.ExecuteEntries([entry]);
        var loss = Assert.Single(run.Results);
        Assert.Equal(ModuleVcClaim.OutcomeReachability, loss.Claim);
        Assert.Equal(VerificationState.Unverified, loss.State);
        Assert.Equal(VerificationFailureReason.OperationalResourceFailure, loss.Reason);
        var report = Assert.Single(run.DeadOutcomes);
        Assert.Empty(report.Dead);
        Assert.Same(loss, Assert.Single(report.OperationalLosses));
    }

    [Fact]
    public void CheckedOutcomeLoss_KeepsCanonicalOwnerAndIsNotAConcreteRow()
    {
        const string source = """
            module Probe
            error NotFine { Coarse }
            type Fine: Rational
              check value rounded Floor to 2000 == value rejects NotFine.Coarse
              verify "fine" {
                (1) == 1
                (1 / 3) rejects NotFine.Coarse
              }
            pure Fine(x: Integer): Integer
              verify "one" { (1) == 1 }
            { return x; }
            """;
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(source);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var run = VerifyRunner.RunParsed([new ParsedSource("budget.trulic", module, [])], null, null, null, null, default);
        var loss = Assert.Single(run.Results, row => row.EntryName == "vc.outcomes.Fine");
        Assert.Equal("check:Probe.Fine", loss.TargetFunction);
        Assert.Equal("OutcomeReachability", loss.Claim.ToString());
        Assert.Equal(VerificationPolicy.ClaimKind.ModuleVc, VerificationStatePolicy.ClaimKindOf(loss));
        Assert.Equal(VerificationState.Unverified, loss.State);
        Assert.Equal(VerificationFailureReason.OperationalResourceFailure, loss.Reason);
        Assert.Null(loss.Witness);
        Assert.Empty(MutationBaseline.SkippedTargetsOf(run));
        Assert.True(MutationBaseline.From(run, config: null).IsOk);
        Assert.Equal(3, run.Results.Count(row => VerificationStatePolicy.ClaimKindOf(row) == VerificationPolicy.ClaimKind.Verify));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(2000)]
    public void UntakenRoundingOutcome_PreservesObligationWithoutSuggestionCrash(int places)
    {
        var source = $$"""
            module SuggestionBudget
            pure F(x: Rational, flag: Boolean): Rational
              verify "zero" { (1, false) == 0 }
            { if (flag) { return x rounded Floor to {{places}}; } return 0; }
            """;
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(source);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var run = VerifyRunner.RunParsed([new ParsedSource("budget.trulic", module, [])], cacheRoot: null, config: null, configDirectory: null, verifiedProofQuerySink: null, cancellationToken: default);
        Assert.Contains(run.Diagnostics, d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.UntakenOutcome);
        if (places == 2000)
        {
            Assert.Empty(run.SuggestedRows);
            var rewritten = Assert.Single(RowSuggestion.Rewrite([source]));
            Assert.Equal(0, rewritten.Applied);
            Assert.Equal(source, rewritten.Output);
            var loss = Assert.Single(run.Results, row => row.EntryName == "vc.outcomes.F");
            Assert.Equal(VerificationState.Unverified, loss.State);
            Assert.Equal(VerificationFailureReason.OperationalResourceFailure, loss.Reason);
            Assert.Equal(ModuleVcClaim.OutcomeReachability, loss.Claim);
            Assert.Equal("SuggestionBudget.F", loss.TargetFunction);
            Assert.Null(loss.Witness);
        }
        else Assert.NotEmpty(run.SuggestedRows);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    [InlineData(false, 1025)]
    [InlineData(true, 1025)]
    [InlineData(false, int.MaxValue)]
    [InlineData(true, int.MaxValue)]
    public void RecordLanding_EncodingBudgetPreservesReasonAndMandatoryError(bool seed, int places)
    {
        var source = seed ? $$"""
            module SeedBudget
            shape Wallet<T> {
              Balance: Rational
              check Balance >= 0 rejects Negative
              transitions {
                init { Balance: (1.0 / 3) rounded Floor to {{places}} }
              }
            }
            """ : $$"""
            module ArrowBudget
            error Failure { Guard }
            union Phase { Open }
            shape Wallet {
              Status: Phase
              Balance: Rational
              check Balance >= 0 rejects Negative
              transitions on Status {
                Set(x: Rational) {
                  Open => Open when x >= 0 with { Balance: x rounded Floor to {{places}} }
                  otherwise rejects Failure.Guard
                }
                verify "zero" { Set(Wallet { Status: Phase.Open, Balance: 0 }, 0) is { Balance: 0 } }
              }
            }
            """;
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(source);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var run = ModuleVcGenerator.Run([module], ["budget.trulic"]);
        var claim = seed ? ModuleVcClaim.AliasLanding : ModuleVcClaim.InvariantPreservation;
        var landing = Assert.Single(run.Results, row => row.Claim == claim);
        Assert.Equal(places == 2 ? VerificationState.Verified : VerificationState.Unverified, landing.State);
        Assert.Equal(places == 2 ? null : VerificationFailureReason.OperationalResourceFailure, landing.Reason);
        var errors = run.Diagnostics.Where(d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.UnprovenLanding).ToArray();
        Assert.Equal(places == 2 ? 0 : 1, errors.Length);
        Assert.All(errors, error => Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error, error.Severity));
        Assert.Null(landing.Witness);
        Assert.Null(landing.SampledCases);
        if (places != 2)
        {
            const string message = "the mandatory landing proof could not complete: decimal grid exceeds the backend numeral encoding budget";
            const string help = "the landing still requires proof; samples cannot replace an aborted encoding";
            var error = Assert.Single(errors);
            Assert.Equal(seed
                ? "the `init { … }` seed could not be evaluated when the build ran: `Wallet` is generic, so no `Initial` builds its seed, and the build cannot read it, and " + message + "."
                : message, error.Message);
            Assert.Equal(help, error.Help);
            Assert.Equal(seed ? 6 : 10, error.Location.Line);
            Assert.Equal(seed ? message : message + "\n" + help, landing.Message);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeadOutcomeEncoding_RecordsLossOnlyWhenThereIsAQuestion(bool decision)
    {
        var body = decision
            ? "if (flag) { return x rounded Floor to 10000000; } return 0;"
            : "return x rounded Floor to 10000000;";
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(
            "module OutcomeBudget\npure F(x: Rational, flag: Boolean): Rational { " + body + " }");
        var output = DeadOutcomeRule.Run([module]);
        Assert.Empty(output.Dead);
        Assert.Empty(output.Findings);
        Assert.Equal(decision ? 1 : 0, output.OperationalLosses.Count);
        if (decision) Assert.Contains("encoding budget", output.OperationalLosses[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResourceLoss_IsNeverReplayedAsCachedDefectEvidence()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rational-resource-cache-" + Guid.NewGuid());
        try
        {
            var cache = MutationOutcomeCache.ForRoot(directory);
            var selected = new HashSet<(string TargetFunction, string EntryName)> { ("M.F", "row") };
            var row = new VerificationResult("row", "source", 1, 1, VerificationState.Unverified,
                Reason: VerificationFailureReason.OperationalResourceFailure, TargetFunction: "M.F");
            var fragment = new Trulic.Verification.Internal.ExecutionStage.RunFragment([], [row],
                new Dictionary<string, IReadOnlyList<Trulic.Compiler.CodeGen.EmittedBranchSite>>(), true);
            cache.Put("resource", selected, fragment);
            Assert.Null(cache.TryGet("resource", selected));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types",
        Justification = "Controlled allocation-failure injection verifies resource loss without exhausting the host.")]
    public void AbortedCheck_ExpiresThePreviousModel()
    {
        using var context = new Context();
        using var solver = SolverBounds.NewSolver(context);
        Assert.Equal(Status.SATISFIABLE, solver.Check());
        using (SolverBounds.ObserveWorkerStartsForTests(() => throw new OutOfMemoryException("allocation stopped")))
            Assert.Throws<OutOfMemoryException>(() => solver.Check());
        Assert.Throws<InvalidOperationException>(() => solver.Model);
        Assert.Empty(solver.UnsatCore);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types",
        Justification = "Controlled allocation-failure injection verifies resource loss without exhausting the host.")]
    public void AbortedOptimization_ExpiresThePreviousBound()
    {
        using var context = new Context();
        using var optimize = SolverBounds.NewOptimize(context);
        var x = context.MkRealConst("x");
        optimize.Assert(context.MkEq(x, context.MkReal(1)));
        var bound = optimize.MkMaximize(x);
        Assert.Equal(Status.SATISFIABLE, optimize.Check());
        Assert.Equal("1", bound.Upper);
        using (SolverBounds.ObserveWorkerStartsForTests(() => throw new OutOfMemoryException("allocation stopped")))
            Assert.Throws<OutOfMemoryException>(() => optimize.Check());
        Assert.Throws<InvalidOperationException>(() => bound.Upper);
    }
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types",
        Justification = "Controlled allocation-failure injection verifies resource loss without exhausting the host.")]
    public void AllocationFailure_IsMeasurementLossNeverAKilledMutant()
    {
        var entry = new VerifyEntry("allocation", "host", 1, 1, "allocation", 1,
            _ => throw new OutOfMemoryException("allocation stopped"));
        var row = Assert.Single(VerificationExecutor.Run([entry]));
        Assert.Equal(VerificationState.Unverified, row.State);
        Assert.Equal(MutationPolicy.RowReason.Infrastructure, MutationOutcomePolicy.CategorizeRow(row));
        var sample = ConjectureSampler.EscapedSample(new OutOfMemoryException("allocation stopped"),
            1, 7, true, "case 7");
        Assert.Equal(ConjectureSampler.Outcome.Unverified, sample.Outcome);
        Assert.Equal(7, sample.CasesRun);
    }

    [Theory]
    [InlineData("exists")]
    [InlineData("forall")]
    [InlineData("forall-exists")]
    [InlineData("exists-forall")]
    public void RealQuantifiers_ProvideNoModelOrProofEvidence(string pattern)
    {
        using var context = new Context();
        var x = context.MkRealConst("x");
        var body = context.MkEq(context.MkMul(x, x), context.MkReal(2));
        using var solver = SolverBounds.NewSolver(context);
        var y = context.MkRealConst("y");
        solver.Assert(pattern switch
        {
            "exists" => context.MkExists([x], body),
            "forall" => context.MkForall([x], body),
            "forall-exists" => context.MkForall([x], context.MkExists([y], context.MkEq(context.MkMul(y, y), x))),
            "exists-forall" => context.MkExists([x], context.MkForall([y], context.MkNot(context.MkEq(context.MkMul(y, y), x)))),
            _ => throw new InvalidOperationException(),
        });
        Assert.Equal(Status.UNKNOWN, solver.Check());
        Assert.Empty(solver.UnsatCore);
        Assert.Throws<InvalidOperationException>(() => solver.Model);
        Assert.Contains("real quantifiers", solver.ReasonUnknown, StringComparison.Ordinal);
    }
}
