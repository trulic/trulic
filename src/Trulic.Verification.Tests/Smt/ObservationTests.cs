using System.Numerics;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;
using ReplayKind = Trulic.Verification.ProofPolicy.ReplayKind;

namespace Trulic.Verification.Tests.Smt;

public sealed class ObservationTests
{
    internal sealed class Work : VerificationWork, IDisposable
    {
        private readonly VerificationWork? _previous = Current.Value;

        public Work() => Current.Value = this;
        public List<string> Calls { get; } = [];
        public List<(int? Consumer, int? Source)> Reused { get; } = [];
        public void Dispose() => Current.Value = _previous;

        internal override IDisposable Scope(string phase) => new EmptyScope();
        private sealed class EmptyScope : IDisposable { public void Dispose() { } }
        internal int Queries { get; private set; }
        internal override void Count(string operation, int count = 1)
        {
            if (operation == "query") Queries += count;
        }
        internal override Action<object?[]> StartComparison() => _ => { };
        internal override void Call(string function, object?[] arguments, int capabilityCount, bool evaluator) =>
            Calls.Add(function);
        internal override void Decision(string target, string reason, int? consumer = null, int? source = null)
        {
            if (reason == "reuse") Reused.Add((consumer, source));
        }
    }

    private static (BoundModule Module, BoundFunctionDecl Function) Bind(string source)
    {
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Empty(errors);
        var hir = EngineModules.Bind(module);
        return (hir, hir.DeclarationsOf<BoundFunctionDecl>().Single(fn => fn.Name == "Rate"));
    }

    [Fact]
    public void EachAssertionBuildsItsExampleEvenWhenTheSubjectCallIsShared()
    {
        var (hir, fn) = Bind("""
            module Test.Fees
            pure Double(n: Integer): Integer {
              return n * 2
              verify "small" { (2) == 4 }
            }
            shape Fee {
              Amount: Integer
              example Small { Amount: Double(2) }
            }
            pure Rate(n: Integer): Integer {
              return 4
              verify "small" { (10) == 4 }
              verify "rate" forall (n) {
                (n) == Fee.Small.Amount
                (n) <= Fee.Small.Amount
              }
            }
            """);
        using var work = new Work();
        var sample = ConjectureSampler.Sample(fn.Forall.Single(), fn, hir, 1, 1);
        Assert.Equal(ConjectureSampler.Outcome.Verified, sample.Outcome);
        Assert.Equal([1, 1], sample.AcceptedPerAssertion);
        Assert.Equal(["Test.Fees.Rate", "Test.Fees.Double", "Test.Fees.Double"], work.Calls);
        Assert.Equal([(1, 0)], work.Reused);

        work.Calls.Clear();
        var control = ConjectureSampler.Sample(fn.Forall.Single(), fn, hir, 1, 1, reuse: false);
        Assert.Equal(control.Outcome, sample.Outcome);
        Assert.Equal(control.AcceptedPerAssertion, sample.AcceptedPerAssertion);
        Assert.Equal(["Test.Fees.Rate", "Test.Fees.Double", "Test.Fees.Rate", "Test.Fees.Double"], work.Calls);
    }

    [Theory]
    [InlineData("== 5", ConjectureSampler.Outcome.Verified)]
    [InlineData("!= 5", ConjectureSampler.Outcome.Failed)]
    public void OneCallAnswersTwoAssertions(string expectation, ConjectureSampler.Outcome expected)
    {
        var (hir, fn) = Bind($$"""
            module Test.Fees
            pure Rate(n: Integer): Integer {
              return n > 20 ? 12 : 5

              verify "small" { (10) == 5 }
              verify "rate" forall (n) {
                (n) <= 12
                (n) {{expectation}}
              }
            }
            """);
        var claim = fn.Forall.Single();
        using var work = new Work();
        var sample = ConjectureSampler.Sample(claim, fn, hir, 1, 1);
        Assert.Equal(expected, sample.Outcome);
        Assert.Equal([1, 1], sample.AcceptedPerAssertion);
        Assert.True(sample.Measurement is { Attempts: 1, Executions: 1, Reused: 1, Excluded: 0, Lost: 0, Accepted: [1, 1] });
        Assert.Equal(["Test.Fees.Rate"], work.Calls);
        Assert.Equal([(1, 0)], work.Reused);

        work.Calls.Clear();
        var control = ConjectureSampler.Sample(claim, fn, hir, 1, 1, reuse: false);
        Assert.Equal(JsonSerializer.Serialize(control), JsonSerializer.Serialize(sample));
        Assert.Equal(control.AcceptedPerAssertion, sample.AcceptedPerAssertion);
        Assert.True(control.Measurement is { Attempts: 1, Executions: 2, Reused: 0, Excluded: 0, Lost: 0, Accepted: [1, 1] });
        Assert.Equal(["Test.Fees.Rate", "Test.Fees.Rate"], work.Calls);
        if (expected == ConjectureSampler.Outcome.Verified)
        {
            Assert.Single(sample.Taken!);
            return;
        }

        work.Calls.Clear();
        var proof = ClaimCrossCheck.SampleProof(claim, fn, hir, 1);
        Assert.Equal(new CrossCheck(CrossCheckKind.Disputed, "Z3 proved the claim, and the run falsifies it: " + proof.Sample.Detail), proof.Check);
        Assert.Equal(["Test.Fees.Rate", "Test.Fees.Rate"], work.Calls);
        work.Calls.Clear();
        var replay = ConjectureSampler.Replay(claim, fn, hir, new Dictionary<string, object> { ["n"] = new BigInteger(10) });
        Assert.Equal(ReplayKind.Falsified, replay.Kind);
        Assert.Equal(["Test.Fees.Rate", "Test.Fees.Rate"], work.Calls);
        Assert.Single(work.Reused);
    }

    [Fact]
    public void TheReplayExplainsWhichPartOfTheSolverAnswerItDisputes()
    {
        var (hir, fn) = Bind("""
            module Test.Fees
            error E { Invalid }
            pure Rate(n: Integer): Integer rejects E
              check n > 0 rejects E.Invalid
            {
              return n
              verify "zero" { (0) rejects E.Invalid }
              verify "positive" { (1) == 1 }
              verify "filtered" forall (n) where n > 0 { (n) > 1 }
              verify "threshold" forall (n) { (n) > 1 }
            }
            """);
        ConjectureSampler.ReplayResult Replay(BoundForall claim, int n) =>
            ConjectureSampler.Replay(claim, fn, hir, new Dictionary<string, object> { ["n"] = new BigInteger(n) });

        var outside = Replay(fn.Forall[0], 0);
        var claim = fn.Forall[1];
        var rejected = Replay(claim, 0);
        var unknown = ConjectureSampler.Replay(claim, fn, hir, new Dictionary<string, object>());
        Check(outside, true,
            new(CrossCheckKind.Disputed, "Z3's counterexample is outside the claim's domain when run: n = 0"),
            new(CrossCheckKind.Disputed, "Z3's domain input is outside the claim's domain when run: n = 0"));
        Check(outside, false,
            new(CrossCheckKind.NotRun, "a value Z3 left free took its zero, which is outside the domain: n = 0"),
            new(CrossCheckKind.NotRun, "the interpreter cannot judge Z3's input: n = 0"));
        Check(rejected, true,
            new(CrossCheckKind.Disputed, "every row rejects Z3's counterexample when run: n = 0"),
            new(CrossCheckKind.Disputed, "the assertion rejects Z3's domain input when run: n = 0"));
        Check(rejected, false,
            new(CrossCheckKind.NotRun, "a value Z3 left free took its zero, which every row rejects: n = 0"),
            new(CrossCheckKind.NotRun, "the interpreter cannot judge Z3's input: n = 0"));
        Check(Replay(claim, 1), true,
            new(CrossCheckKind.Confirmed, "Z3's counterexample fails when run: n = 1", Cases: 1),
            new(CrossCheckKind.Disputed, "Z3 proved the claim, and its domain input fails when run: n = 1"));
        Check(Replay(claim, 2), true,
            new(CrossCheckKind.Disputed, "Z3's counterexample holds when run: n = 2"),
            new(CrossCheckKind.Confirmed, "Z3's input holds when run: n = 2", Cases: 1));
        Check(unknown, false,
            new(CrossCheckKind.NotRun, "the interpreter cannot run Z3's counterexample: binding `n` has no value"),
            new(CrossCheckKind.NotRun, "the interpreter cannot judge Z3's input: binding `n` has no value"));
        Assert.Equal(new CrossCheck(CrossCheckKind.NotRun, "the run rejects it: n = 0"),
            ClaimCrossCheck.OfCounterexample(rejected, complete: true, unreadCheck: "n > 0"));

        static void Check(ConjectureSampler.ReplayResult replay, bool complete, CrossCheck counterexample, CrossCheck domain)
        {
            Assert.Equal(counterexample, ClaimCrossCheck.OfCounterexample(replay, complete));
            Assert.Equal(domain, ClaimCrossCheck.OfDomainInput(replay, complete));
        }
    }

    [Fact]
    public void AProtectedProofCheckWithholdsTheRejectedFilterPosition()
    {
        var source = TrulicParser.Parse("""
            module Test.Fees
            tag Secret redacts
            error E { Invalid }
            @Secret
            const Pin: Integer = 0
            pure Check(n: Integer): Integer rejects E
              check n > Pin rejects E.Invalid
            {
              return n
              verify "works" {
                (0) rejects E.Invalid
                (1) == 1
              }
            }
            pure Rate(n: Integer): Integer {
              return n
              verify "one" { (1) == 1 }
              verify "all" forall (n) where Check(n) > Pin { (n) == n }
            }
            """);
        var hir = EngineModules.Bind(source);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Name == "Rate");
        var claim = fn.Forall.Single();
        var (check, loss, sample, _) = ClaimCrossCheck.CheckProof(claim, fn, hir, 1);
        Assert.Equal(CrossCheckKind.NotRun, check.Kind);
        Assert.Equal(VerificationFailureReason.SolverIncomplete, loss);
        var result = new VerificationResult("forall_Rate_all", "Rule.trulic", claim.Location.Line, claim.Location.Column,
            VerificationState.Unverified, check.Detail, TargetFunction: "Test.Fees.Rate", CrossCheck: check,
            ClaimKind: Trulic.Runtime.Internal.Verification.ClaimKind.Forall) { Sample = sample };
        var shown = FailedExample.WithheldClaims([source], [result])[result];
        Assert.Equal("[redacted]", shown.Message);
        Assert.Equal(new CrossCheck(CrossCheckKind.NotRun, "[redacted]"), shown.CrossCheck);
    }

    [Theory]
    [InlineData("where n > 0", "(n) == Pin", "[redacted]")]
    [InlineData("where n == Pin", "(n) == 7", "[redacted]")]
    [InlineData("where n > 0", "(n) == 7", "n = 8193761")]
    public void ACounterexampleOfAClaimThatReadsAProtectedValueIsWithheld(string filter, string row, string shown)
    {
        var source = TrulicParser.Parse($$"""
            module Test.Pins
            tag Secret redacts
            @Secret
            const Pin: Integer = 8193761
            pure Same(n: Integer): Integer {
              return n
              verify "one" { (1) == 1 }
              verify "all" forall (n: Integer) {{filter}} { {{row}} }
            }
            """);
        var claim = EngineModules.Bind(source).DeclarationsOf<BoundFunctionDecl>().Single().Forall.Single();
        var result = new VerificationResult("forall_Same_all", "Pins.trulic", claim.Location.Line, claim.Location.Column,
            VerificationState.Failed, "n = 8193761", TargetFunction: "Test.Pins.Same",
            ClaimKind: Trulic.Runtime.Internal.Verification.ClaimKind.Forall);
        var withheld = FailedExample.WithheldClaims([source], [result]);
        Assert.Equal(shown, (withheld.TryGetValue(result, out var text) ? text : result).Message);
    }

    [Fact]
    public void ARejectedInputCanStillAnswerARejectionAssertion()
    {
        var (hir, fn) = Bind("""
            module Test.Rejections
            error E { Bad }
            pure Rate(n: Integer): Integer rejects E
              check n > 0 rejects E.Bad
            {
              return n

              verify "bad" { (0) rejects E.Bad }
              verify "good" { (1) == 1 }
              verify "domain" forall (n) {
                (n) == n
                (n) rejects E.Bad
              }
            }
            """);
        using var work = new Work();
        var sample = ConjectureSampler.Sample(fn.Forall.Single(), fn, hir, 1, 1);
        Assert.Equal(ConjectureSampler.Outcome.Refused, sample.Outcome);
        Assert.Equal(ConjectureSampler.Decline.AssertionUnreached, sample.Declined);
        Assert.Equal([0, 1], sample.AcceptedPerAssertion);
        Assert.Empty(work.Reused);
        Assert.Equal(2, work.Calls.Count);
    }

    [Fact]
    public void CapabilitiesRequireFreshCalls()
    {
        var (hir, fn) = Bind("""
            module Test.Fees
            contextual Rate(n: Integer): Boolean
              using [Collation]
            {
              return ["b", "a"].sort(value => value, Collation) == ["a", "b"]

              verify "example" { (1) == true }
              verify "order" forall (n) {
                (n) == true
                (n) != false
              }
            }
            """);
        using var work = new Work();
        var sample = ConjectureSampler.Sample(fn.Forall.Single(), fn, hir, 1, 1);
        Assert.Equal(ConjectureSampler.Outcome.Verified, sample.Outcome);
        Assert.Empty(work.Reused);
        Assert.Equal(2, work.Calls.Count);
    }

    [Fact]
    public void EachSideAndEachNewProgramStartsFresh()
    {
        const string source = """
            module Test.Fees
            private pure BaseRate(): Integer { return 5 }
            pure Rate(n: Boolean): Integer {
              return n ? BaseRate() : 1

              verify "low" { (false) == 1 }
            }
            """;
        var (hir, fn) = Bind(source);
        var (changed, variant) = Bind(source.Replace("return 5", "return 6", StringComparison.Ordinal));
        using var work = new Work();
        EquivalenceAssessment Compare(BoundModule right, BoundFunctionDecl candidate, bool reuse) =>
            ConjectureSampler.SampleEquivalence(fn, candidate, hir, right, EquivalenceSeeds.None, 1, 10, default, reuse: reuse);
        var sample = Compare(hir, fn, true);
        Assert.Equal(EquivalenceVerdict.Refused, sample.Verdict);
        Assert.Equal(10, sample.Sampling!.Compared);
        Assert.Equal(4, work.Calls.Count(name => name == "Test.Fees.Rate"));
        Assert.Equal(2, work.Calls.Count(name => name == "Test.Fees.BaseRate"));
        Assert.Equal(16, work.Reused.Count);
        work.Calls.Clear();
        var control = Compare(hir, fn, false);
        Assert.Equal(JsonSerializer.Serialize(control), JsonSerializer.Serialize(sample));
        Assert.Equal(20, work.Calls.Count(name => name == "Test.Fees.Rate"));
        work.Calls.Clear();
        var difference = Compare(changed, variant, true);
        Assert.Equal(EquivalenceVerdict.Disproved, difference.Verdict);
        Assert.Equal(2, work.Calls.Count(name => name == "Test.Fees.BaseRate"));
        Assert.Equal(true, difference.Arguments!["n"]);
    }
}
