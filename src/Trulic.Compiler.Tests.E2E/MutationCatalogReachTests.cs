using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// What the mutation catalog REACHES in a real dogfooded tree, asked of the
/// tree itself rather than of a fixture. `SmtEncodingPolicy.trulic` writes every
/// decision as a `match` whose arms return union variants, so the v1 catalog
/// derived nothing from it at all: a mutation run over
/// src/Trulic.Verification listed `MutationPolicy.*` only, and its exit 0 was
/// not evidence about that module (ship-plan-913 deferred §3, #755 gap 3).
/// <para>
/// The counts are the run's own: a per-declaration map, exact in both
/// directions, so a declaration that stops deriving is as visible as one that
/// starts. They move when the module's arms move — which is the measurement,
/// not churn.
/// </para>
/// </summary>
public class MutationCatalogReachTests
{
    private const string PolicyModule = "Trulic.Verification.SmtEncodingPolicy";

    /// <summary>
    /// Every declaration of <c>SmtEncodingPolicy</c> that derives a match-arm
    /// result step, with the number of steps each derives — one per arm whose
    /// result is a zero-payload variant of an enumerable union or a Boolean
    /// literal (#1039).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, int> ExpectedSteps =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [PolicyModule + ".SortFamily"] = 10, // Rational has its own unbounded Real domain.
            [PolicyModule + ".EqualityEncodingFor"] = 5,
            [PolicyModule + ".UndeclaredEquality"] = 10, // #1246: one width arm left with the widths
            [PolicyModule + ".PrimitiveEquality"] = 5,
            [PolicyModule + ".RefusalOwnershipOf"] = 13, // #748: UnencodedCapabilityInput
            [PolicyModule + ".CanCarrySlotObligation"] = 4, // #1039: four arms return `true`
        };

    [Fact]
    public void TheCatalogDerivesMatchArmStepsFromSmtEncodingPolicy()
    {
        var modules = DogfoodedModules("Trulic.Verification");
        var subject = modules.SingleOrDefault(
            m => string.Equals(m.Name, PolicyModule, StringComparison.Ordinal))
            ?? throw new InvalidOperationException(
                $"{PolicyModule} is not in src/Trulic.Verification — the reach claim has no subject.");

        var variants = MutationVariantGenerator.Generate(subject, modules);

        var steps = variants
            .Where(v => v.Op == MutationOp.MatchArmResultStep)
            .GroupBy(v => v.TargetFqn, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        Assert.Equal(
            ExpectedSteps.OrderBy(p => p.Key, StringComparer.Ordinal).ToList(),
            steps.OrderBy(p => p.Key, StringComparer.Ordinal).ToList());

        // The module's OWN reach, not only the new operator's: before this
        // step entered the catalog the whole module derived zero variants of
        // any kind, so the total is asserted too.
        Assert.Equal(new Dictionary<MutationOp, int>
        {
            [MutationOp.MatchArmResultStep] = 47,
            [MutationOp.RelationalSwap] = 7,
            [MutationOp.BooleanConnectiveSwap] = 5,
            [MutationOp.ParameterTransposition] = 1,
        }.OrderBy(pair => pair.Key), variants.GroupBy(variant => variant.Op)
            .ToDictionary(group => group.Key, group => group.Count()).OrderBy(pair => pair.Key));
        Assert.Equal(60, variants.Count);
    }

    /// <summary>The analysed `.trulic` modules of one dogfooded project — the
    /// project's share of the population mutation analysis reads.</summary>
    private static List<ModuleDecl> DogfoodedModules(string project)
    {
        var root = Path.Combine(GoldenFile.RepoRoot(), "src", project);
        var modules = Directory
            .EnumerateFiles(root, "*.trulic", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => TrulicParser.Parse(File.ReadAllText(path)))
            .ToList();

        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0,
            $"src/{project} must analyse clean for a reach claim; got:\n" + string.Join("\n", errors));

        return modules;
    }
}
