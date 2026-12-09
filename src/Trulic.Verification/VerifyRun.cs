using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification;

public sealed record VerifyRun(
    IReadOnlyList<Diagnostic> Diagnostics,
    IReadOnlyList<VerificationResult> Results)
{
    public IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics { get; init; } =
        System.Array.Empty<ModuleDiagnostic>();

    public IReadOnlyDictionary<string, string> ModuleFiles { get; init; } =
        new Dictionary<string, string>();

    public IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> Modules { get; init; } =
        System.Array.Empty<Trulic.Compiler.Ast.ModuleDecl>();

    public AnalysisResult? Analysis { get; init; }

    public IReadOnlyList<string> ModulePaths { get; init; } = System.Array.Empty<string>();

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

    public IReadOnlyList<RowSuggestion.Suggested> SuggestedRows { get; init; } = [];

    public bool StoppedBeforeRunning { get; init; }

    public Trulic.Compiler.Config.TrulicProjectConfig? Config { get; init; }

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
