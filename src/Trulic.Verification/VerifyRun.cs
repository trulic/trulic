using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification;

internal sealed record VerificationDiagnostic(
    string? ModuleName, Diagnostic Diagnostic, string Target, VerificationResult? Result = null)
    : ModuleDiagnostic(ModuleName, Diagnostic);

public sealed record VerifyRun(
    IReadOnlyList<Diagnostic> Diagnostics,
    IReadOnlyList<VerificationResult> Results)
{
    public IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics { get; init; } =
        System.Array.Empty<ModuleDiagnostic>();

    public IReadOnlyDictionary<string, string> ModuleFiles { get; init; } =
        new Dictionary<string, string>();

    public IReadOnlyList<Trulic.Compiler.Syntax.ParsedModule> Modules { get; init; } =
        System.Array.Empty<Trulic.Compiler.Syntax.ParsedModule>();

    public AnalysisResult? Analysis { get; init; }

    internal IReadOnlyList<Coverage.FunctionCoverage>? OutcomeCoverage { get; init; }

    internal IReadOnlyList<DecisionComparison> DecisionReviews { get; init; } = [];
    internal int ReusedRows { get; init; }
    internal DecisionLedger Ledger { get; init; } = new();

    /// <summary>The parsed text of each module of <see cref="Modules"/>, by module name. The mutation step writes its
    /// variants as edits of this text (ADR 0051).</summary>
    public IReadOnlyDictionary<string, Trulic.Compiler.Syntax.SourceModule> Sources { get; init; } =
        new Dictionary<string, Trulic.Compiler.Syntax.SourceModule>();

    public IReadOnlyList<string> ModulePaths { get; init; } = System.Array.Empty<string>();

    /// <summary>The text of each C# implementation file that the rows ran against, by canonical path. Null when no row
    /// could run.</summary>
    internal IReadOnlyDictionary<string, string>? ImplTexts { get; init; }

    /// <summary>SHA-256 stamps of the exact C# implementation file bytes compiled for the run, by resolved path.</summary>
    internal IReadOnlyDictionary<string, string>? ImplStamps { get; init; }

    /// <summary>Claim keys of verify rows that produced landing failure diagnostics (<c>TRULIC2173</c>, etc.).</summary>
    internal IReadOnlySet<string>? LandingFailedKeys { get; init; }

    public IReadOnlyDictionary<string, IReadOnlyList<Trulic.Compiler.Lowering.EmittedBranchSite>> BranchTables { get; init; } =
        new Dictionary<string, IReadOnlyList<Trulic.Compiler.Lowering.EmittedBranchSite>>();

    public IReadOnlyList<SkippedClaim> SkippedClaims { get; init; } = System.Array.Empty<SkippedClaim>();

    public IReadOnlyDictionary<string, IReadOnlyList<Coverage.OutcomeKey>> ClaimOutcomes { get; init; } =
        new Dictionary<string, IReadOnlyList<Coverage.OutcomeKey>>();

    public static string ClaimKey(string targetFunction, string entryName) =>
        $"{targetFunction}::{entryName}";

    public IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> DeadOutcomes { get; init; } =
        new Dictionary<string, IReadOnlySet<Coverage.OutcomeKey>>();

    public IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> UntakenOutcomes { get; init; } =
        new Dictionary<string, IReadOnlySet<Coverage.OutcomeKey>>();

    /// <summary>The findings behind <see cref="DeadOutcomes"/>, each with the diagnostic it reports.</summary>
    internal IReadOnlyList<DeadOutcomeRule.Finding> DeadOutcomeFindings { get; init; } = [];

    internal IReadOnlyList<Compiler.Docs.DocSearch> Searches { get; init; } = [];

    internal Smt.ExplorationInputs? Inputs { get; init; }

    internal Discovery.DiscoveryRun Discovery { get; init; } = Verification.Discovery.DiscoveryRun.Empty;

    public IReadOnlyList<RowSuggestion.Suggested> SuggestedRows { get; init; } = [];

    public bool StoppedBeforeRunning { get; init; }

    public Trulic.Compiler.Config.TrulicProjectConfig? Config { get; init; }

    /// <summary>The modules of referenced projects (ADR-0050): in <see cref="Modules"/> so names resolve, but
    /// the run reports, measures and documents none of them.</summary>
    public IReadOnlySet<string> ReferenceModules { get; init; } = new HashSet<string>();

    public IEnumerable<Trulic.Compiler.Syntax.ParsedModule> OwnModules =>
        ReferenceModules.Count == 0 ? Modules : Modules.Where(m => !ReferenceModules.Contains(m.Name));

    /// <summary>Whether a target (<c>Module.Name</c>) belongs to the project under compile.</summary>
    public bool IsOwnTarget(string target)
    {
        if (ReferenceModules.Count == 0)
            return true;
        string? owner = null;
        foreach (var module in Modules)
            if (target.StartsWith(module.Name + ".", System.StringComparison.Ordinal)
                && (owner is null || module.Name.Length > owner.Length))
                owner = module.Name;
        return owner is null || !ReferenceModules.Contains(owner);
    }

    public bool HasFailures =>
        Internal.VerificationPipeline.TheBuildRejects(Diagnostics, Config) ||
        Results.Any(r => r.State is VerificationState.Failed or VerificationState.Unverified);

    public (int Verified, int Failed, int Unverified, int Refused) Counts()
    {
        var v = 0; var f = 0; var u = 0; var r = 0;
        foreach (var result in Results)
        {
            switch (result.State)
            {
                case VerificationState.Verified: v++; break;
                case VerificationState.Failed: f++; break;
                case VerificationState.Unverified: u++; break;
                case VerificationState.Refused: r++; break;
            }
        }
        return (v, f, u, r);
    }
}

public sealed record SkippedClaim(
    string EntryName,
    string TargetFunction,
    Trulic.Runtime.Internal.Verification.ClaimKind Kind,
    string SourceFile,
    int Line,
    int Column);
