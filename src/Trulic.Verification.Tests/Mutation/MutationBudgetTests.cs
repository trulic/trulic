using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Docs;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

[CollectionDefinition("Solver budget", DisableParallelization = true)]
public sealed class SolverBudgetCollection;

[Collection("Solver budget")]
public sealed class MutationBudgetTests
{
    [Fact]
    public void ExhaustedLandingBudgetCannotRejectMoneyByAnalysis()
    {
        const string target = "Examples.Shared.Money";
        var root = Path.Combine(Trulic.Testing.GoldenFile.RepoRoot(), "examples");
        var files = Directory.GetFiles(root, "*.trulic")
            .Where(path => !path.EndsWith("MutationUnderConstrained.trulic", StringComparison.Ordinal)).ToArray();
        var baseline = MutationBaseline.Run(files, configDirectory: root);
        Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");
        using var runner = new MutationRunner();
        string Measure()
        {
            var results = runner.Run(baseline.Value, new MutationRunOptions { TargetFqn = target }).Variants;
            var identities = MutationRatchet.Identities(results.Select(r => r.Variant));
            var original = Assert.Single(baseline.Value.Modules, module => module.Name == "Examples.Shared");
            var variants = results.Select(r => MutationEvidence.Of(r, identities[r.Variant], original)).ToArray();
            Assert.Equal(2, variants.Length);
            var drop = Assert.Single(variants, v => v.Op == nameof(MutationOp.CheckOperandDrop));
            Assert.Equal("value >= 0.0 -> true", drop.Edit);
            Assert.Equal(DocMutationVerdict.DistinguishedByRowFailure, drop.Verdict);
            Assert.True(drop.ExecutedRows > 0);
            var swap = Assert.Single(variants, v => v.Op == nameof(MutationOp.RelationalSwap));
            Assert.Equal(DocMutationVerdict.DistinguishedByAnalysis, swap.Verdict);
            Assert.Equal(0, swap.ExecutedRows);
            var entry = MutationRatchet.Current(baseline.Value.Modules)[target];
            return MutationRatchet.Write(new Dictionary<string, MutationRatchet.Entry>
            {
                [target] = entry with { Verdicts = DocMutationCounts.Of(variants), Variants = variants },
            });
        }

        var previous = Environment.GetEnvironmentVariable(SolverBounds.RlimitOverrideVariable);
        try
        {
            Environment.SetEnvironmentVariable(SolverBounds.RlimitOverrideVariable, null);
            var normal = Measure();
            using var z3 = SolverBounds.UseInternalSolverDisabledForTests();
            Environment.SetEnvironmentVariable(SolverBounds.RlimitOverrideVariable, "1");
            Assert.Equal(normal, Measure());
        }
        finally
        {
            Environment.SetEnvironmentVariable(SolverBounds.RlimitOverrideVariable, previous);
        }
    }
}
