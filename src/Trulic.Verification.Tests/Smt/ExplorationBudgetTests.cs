using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Coverage;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Tests.Smt;

public sealed class ExplorationBudgetTests
{
    private const string Target = "Check.Fees.Due";
    private const string Amounts = """
        module Check.Amounts
        pure Amount(n: Integer): Integer {
          return n
          verify "one" { (1) == 1 }
        }
        """;
    private const string Fees = """
        module Check.Fees
        import Check.Amounts
        pure Due(n: Integer): Integer {
          return Amount(n) + 0
          verify "one" { (1) == 1 }
          verify "same" forall (n) { (n) == n }
        }
        pure Other(n: Integer): Integer {
          return n
          verify "two" { (2) == 2 }
        }
        """;

    private static VerifyRun Program(string amounts = Amounts, string fees = Fees) => new([], [])
    {
        Modules = [TrulicParser.Parse(amounts), TrulicParser.Parse(fees)],
        ModulePaths = ["Amounts.trulic", "Fees.trulic"],
        ReferenceModules = new HashSet<string> { "Check.Amounts" },
    };

    private static readonly ExplorationConfig Options = new(Budget: 34, Engines: "evaluator", Claims: false);

    private static MutationRatchet.Stored Baseline(VerifyRun run)
    {
        var entries = MutationRatchet.Current(run.Modules)
            .ToDictionary(p => p.Key, p => p.Value with { Variants = [], Verdicts = DocMutationCounts.Of([]) }, StringComparer.Ordinal);
        DocMutationVariant[] variants =
        [
            new(Target, [Target], "ArithmeticSwap", "+ -> -", 1, DocMutationVerdict.Indistinguishable,
                null, null, null, null, null, null),
        ];
        entries[Target] = entries[Target] with { Verdicts = DocMutationCounts.Of(variants), Variants = variants };
        return MutationRatchet.Read(MutationRatchet.Write(entries)).Stored!;
    }

    [Fact]
    public void RotateTheFirstTurnWhenOnlyOneInputFits()
    {
        var run = Program();
        foreach (var seed in new[] { 0, 1, 2 })
        {
            var checks = ProjectExploration.Run(run, Options with { Budget = 1, Seed = seed }, default);
            Assert.Equal(2, checks.Count);
            var active = checks[seed % 2];
            Assert.Equal((1, 1), (active.Spent, active.Search.Independent));
            Assert.True(Assert.Single(active.Search.Trials).Input.Source.HasFlag(InputSource.Draw));
            Assert.Equal("no budget", checks[1 - seed % 2].Search.Reason);
        }
    }

    [Fact]
    public void ACurrentSurvivorGetsExtraTurnsButTheCatalogMustMatch()
    {
        var run = Program();
        var baseline = Baseline(run);
        var checks = ProjectExploration.Run(run, Options, default, baseline);
        Assert.Equal([(Focus.Survivor, 23), (Focus.Routine, 11)], checks.Select(c => (c.Focus, c.Spent)));
        var stale = ProjectExploration.Run(run, Options, default, baseline with { Catalog = baseline.Catalog - 1 });
        Assert.Equal([(Focus.Routine, 17), (Focus.Routine, 17)], stale.Select(c => (c.Focus, c.Spent)));
    }

    [Theory]
    [InlineData("return n", "return 0", true)]
    [InlineData("verify \"one\" { (1) == 1 }", "verify \"one\" { (2) == 2 }", false)]
    [InlineData("(n) == n", "(n) >= n", false)]
    public void AChangeInvalidatesTheSurvivor(string from, string to, bool imported)
    {
        var baseline = Baseline(Program());
        var run = imported ? Program(amounts: Amounts.Replace(from, to, StringComparison.Ordinal))
            : Program(fees: Fees.Replace(from, to, StringComparison.Ordinal));
        var checks = ProjectExploration.Run(run, Options, default, baseline);
        Assert.Equal([(Focus.Changed, 21), (Focus.Routine, 13)], checks.Select(c => (c.Focus, c.Spent)));
        var fresh = ProjectExploration.Run(run, Options, default, baseline);
        Assert.Equal(checks.SelectMany(Calls), fresh.SelectMany(Calls));
        if (imported) Assert.All(Calls(checks[0]), c => Assert.Equal(System.Numerics.BigInteger.Zero, c.Result));

        static IEnumerable<(object Input, object Result)> Calls(ExplorationCheck check) =>
            check.Search.Trials.Select(t => (t.Input.Values["n"], t.Result!.Value.Value));
    }

    [Fact]
    public void ADisputedProofOutranksARefusalAndAMissedOutcome()
    {
        var key = new OutcomeKey(4, 3, BranchSiteKind.If, 1);
        var run = Program() with
        {
            UntakenOutcomes = new Dictionary<string, IReadOnlySet<OutcomeKey>> { [Target] = new HashSet<OutcomeKey> { key } },
        };
        var refusal = new VerificationResult("claim", "Fees.trulic", 6, 3, VerificationState.Verified,
            TargetFunction: Target, SampledCases: 100);
        var dispute = refusal with { CrossCheck = new(CrossCheckKind.Disputed, "different answers") };
        var dead = run with { DeadOutcomes = run.UntakenOutcomes };
        Assert.Equal([Focus.Routine, Focus.MissedOutcome, Focus.SolverGap, Focus.Disagreement],
            new[] { dead, run, run with { Results = [refusal] }, run with { Results = [dispute] } }
                .Select(r => ProjectExploration.Run(r, Options, default)[0].Focus));
    }

    [Fact]
    public void AProvedRuleKeepsFreshDrawsAcrossChangedTargets()
    {
        var run = Program();
        var proof = new VerificationResult("forall_Due_same", "Fees.trulic", 6, 3, VerificationState.Verified,
            TargetFunction: Target, ClaimKind: Trulic.Runtime.Internal.Verification.ClaimKind.Forall);
        var config = Options with { Budget = 100, Rule = Target, Claims = true };
        var checks = ProjectExploration.Run(run with { Results = [proof] }, config, default);
        Assert.Equal([(false, 100, 10), (true, 0, 0)], checks.Select(c => (c.Proved, c.Spent, c.Search.Independent)));
        Assert.Equal(100, checks[1].Search.Checked);
        var changed = Program(fees: Fees.Replace("(1) == 1", "(7000) == 7000", StringComparison.Ordinal));
        var other = ProjectExploration.Run(changed, config with { Claims = false }, default)[0];
        Assert.Equal(Control(checks[0]), Control(other));
        Assert.NotEqual(Control(other), Control(ProjectExploration.Run(changed,
            config with { Claims = false, Seed = 123 }, default)[0]));

        static object[] Control(ExplorationCheck c) =>
            c.Search.Trials.Take(c.Search.Independent).Select(t => t.Input.Values["n"]).ToArray();
    }
}
