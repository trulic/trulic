using System.Reflection;
using Microsoft.CodeAnalysis;
using Trulic.Verification;
using Trulic.Verification.Internal;

namespace Trulic.Benchmarks;

public partial class VerificationRuntimeBenchmarks
{
    private static readonly (string Entry, string Target, string File)[] SingleRows =
        [("Double_doubles", "Bench.Single.Double", "single.trulic")];

    private static readonly (string Entry, string Target, string File)[] FiftyRows =
        Enumerable.Range(0, 25).SelectMany(function => Enumerable.Range(1, 2)
            .Select(row => ($"Compute{function}_both_branches_Case{row}",
                $"Bench.Fifty.Compute{function}", "fifty.trulic"))).ToArray();

    private static readonly (string Entry, string Target, string File)[] TransitionRows =
        Enumerable.Range(1, 4).Select(row =>
            ($"Vault_vault_lifecycle_Case{row}", "Bench.Transitions.Vault", "transitions.trulic")).ToArray();

    private static readonly (string Entry, string Target, string File)[] ProjectionRows =
    [
        ("AccountSummary_accumulates_deposits_and_withdrawals", "Bench.Projections.AccountSummary", "projections.trulic"),
        ("AccountSummary_freeze_leaves_the_balance_untouched", "Bench.Projections.AccountSummary", "projections.trulic"),
    ];

    private void AssertRowPopulation(IEnumerable<(string Entry, string Target, string File)> actual,
        IReadOnlyList<(string Entry, string Target, string File)> expected, string corpus)
    {
        static IOrderedEnumerable<(string Entry, string Target, string File)> Sort(
            IEnumerable<(string Entry, string Target, string File)> rows) => rows
            .OrderBy(row => row.Entry, StringComparer.Ordinal)
            .ThenBy(row => row.Target, StringComparer.Ordinal)
            .ThenBy(row => row.File, StringComparer.Ordinal);

        var fullPaths = expected.Select(row => (row.Entry, row.Target, Path.Combine(_tempDir, row.File)));
        if (!Sort(actual).SequenceEqual(Sort(fullPaths)))
            throw new InvalidOperationException($"Benchmark corpus '{corpus}' changed its verification-row population.");
    }

    private static Assembly CompileSources(IReadOnlyList<(string HintName, string SourceText)> sources,
        MetadataReference[] references)
    {
        var (assembly, context, diagnostics) =
            VerificationPipeline.CompileInMemory(sources, references, CancellationToken.None);
        try
        {
            if (assembly is null || context is null || VerificationPipeline.HasErrors(diagnostics))
                throw new InvalidOperationException("Phase-isolation corpus failed to compile.");
            return assembly;
        }
        finally
        {
            context?.Unload();
        }
    }

    private void AssertCompileGuardRejectsInvalidSources()
    {
        var rejected = false;
        try { CompileSources([("invalid.cs", "public class {")], _references); }
        catch (InvalidOperationException exception) when (exception.Message == "Phase-isolation corpus failed to compile.")
        { rejected = true; }
        if (!rejected)
            throw new InvalidOperationException("Compilation guard accepted invalid emitted C#.");
    }

    private void AssertPopulationGuardRejectsChangedRuns()
    {
        var row = new VerificationResult(SingleRows[0].Entry, Path.Combine(_tempDir, SingleRows[0].File), 1, 1,
            VerificationState.Verified, TargetFunction: SingleRows[0].Target);
        var baseline = new VerifyRun([], [row]);
        AssertVerified(baseline, "guard control", SingleRows);
        var cases = new List<(string Name, VerifyRun Run)>
        {
            ("missing row", baseline with { Results = [] }),
            ("extra row", baseline with { Results = [row, row] }),
            ("changed entry", baseline with { Results = [row with { EntryName = "Different" }] }),
            ("changed target", baseline with { Results = [row with { TargetFunction = "Different" }] }),
            ("changed source", baseline with { Results = [row with { SourceFile = "different.trulic" }] }),
            ("changed source directory", baseline with
                { Results = [row with { SourceFile = Path.Combine(_tempDir, "other", SingleRows[0].File) }] }),
            ("extra module VC", baseline with { Results = [row, row with { Claim = ModuleVcClaim.CheckSatisfiability }] }),
        };
        foreach (var state in Enum.GetValues<VerificationState>().Where(state => state != VerificationState.Verified))
            cases.Add(($"state {state}", baseline with { Results = [row with { State = state }] }));

        foreach (var (name, changed) in cases)
        {
            var rejected = false;
            try { AssertVerified(changed, "guard control", SingleRows, requireOnlyVerifyRows: true); }
            catch (InvalidOperationException) { rejected = true; }
            if (!rejected)
                throw new InvalidOperationException($"Verification population guard accepted {name}.");
        }
    }
}
