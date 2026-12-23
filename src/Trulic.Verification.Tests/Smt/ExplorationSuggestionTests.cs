using System.Numerics;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Smt;
using Xunit;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Tests.Smt;

public sealed class ExplorationSuggestionTests
{
    private static VerifyRun Parse(string source) =>
        VerifyRunner.RunParsed([ParsedSource.Parse("Fee.trulic", "module Test.Fee\n" + source)],
            null, null, null, null, default, execute: false);

    [Fact]
    public void RecountOnlyTheGapsLeftAfterEachDraft()
    {
        const string rule = """
            pure Fee(n: Integer): Integer {
              return n
              verify "low" { (0) == 0 }
            }
            """;
        var run = Parse(rule);
        var module = EngineModules.Bind(run.Modules.Single());
        var fn = module.DeclarationsOf<BoundFunctionDecl>().Single();
        var changes = new[] { "n == 1 || n == 2", "n == 1 || n == 11", "n == 2 || n == 3", "n == 2 || n == 4", "n == 4" };
        var edits = changes.Select(condition =>
        {
            var replacement = condition + " ? 0 : n";
            var other = Parse(rule.Replace("return n", "return " + replacement, StringComparison.Ordinal));
            return new MutationVariant(other.Modules.Single(), "Test.Fee.Fee", MutationOp.ArithmeticSwap,
                fn.Location, null, "n", replacement, MutationSubjectKind.Function);
        }).ToArray();
        using var batch = new EngineBatch(module, run.ModulePaths);
        var search = batch.Run(fn, new SearchOptions(40, 42)
        {
            PriorOnly = true,
            Prior = new[] { 11, 4, 3, 2, 1 }.Select(n => new SearchInput(InputSource.Trace,
                new Dictionary<string, object> { ["n"] = new BigInteger(n) })).ToArray(),
        });
        var check = new ExplorationCheck("Test.Fee.Fee", fn.Location, null, false, search, null, null, 5, Focus.Survivor);
        var plan = ProjectExploration.Suggest(run, [check], edits, 40, default);
        Assert.Equal(["(2) == ___", "(1) == ___", "(4) == ___"], plan.Choices.Select(c => c.Candidate.Row));
        Assert.Equal([3, 2, 2], plan.Choices.Select(c => c.Candidate.Variants.Count));
        Assert.Equal([3, 1, 1], plan.Choices.Select(c => c.NewVariants.Count));
        Assert.Equal([edits[0], edits[2], edits[3]], plan.Choices[0].NewVariants);
        Assert.Equal([edits[1]], plan.Choices[1].NewVariants);
        Assert.Equal([edits[4]], plan.Choices[2].NewVariants);
        Assert.Empty(plan.RemainingVariants);
        var limited = ProjectExploration.Suggest(run, [check], edits.Reverse().ToArray(), 40, default, limit: 2);
        Assert.Equal(["(2) == ___", "(1) == ___"], limited.Choices.Select(c => c.Candidate.Row));
        Assert.Equal(edits[4], Assert.Single(limited.RemainingVariants));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyTheCallersObservableResultCanDistinguishAHelper(bool masked)
    {
        var run = Parse($$"""
            pure High(n: Integer): Boolean {
              return n > 20
              verify "low" { (0) == false }
            }
            pure Fee(n: Integer): Integer {
              return High(n) ? {{(masked ? 5 : 12)}} : 5
              verify "low" { (0) == 5 }
            }
            """);
        var source = run.Modules.Single();
        var variant = MutationVariantGenerator.Generate(source, run.Modules, run.Sources[source.Name])
            .Single(v => v.TargetFqn == "Test.Fee.High" && v.Replacement == ">=");
        var checks = ProjectExploration.Run(run, new(Rule: "Test.Fee.Fee", Budget: 50), default);
        var plan = ProjectExploration.Suggest(run, checks, [variant], 50, default);
        if (masked)
        {
            Assert.Empty(plan.Choices);
            Assert.Equal(variant, Assert.Single(plan.RemainingVariants));
        }
        else
        {
            Assert.Equal("(20) == ___", Assert.Single(plan.Choices).Candidate.Row);
            Assert.Empty(plan.RemainingVariants);
        }
    }
}
