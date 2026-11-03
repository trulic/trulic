using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification;

/// <summary>
/// Aggregate result of one <see cref="VerifyRunner.Run"/> invocation:
/// the compiler diagnostics from parse + semantic analysis, plus the
/// per-entry verification results produced by the verification runtime.
/// </summary>
/// <param name="Diagnostics">Parse and semantic-analysis diagnostics.</param>
/// <param name="Results">One per executed <see cref="Trulic.Runtime.Verification.VerifyEntry"/>.</param>
public sealed record VerifyRun(
    IReadOnlyList<Diagnostic> Diagnostics,
    IReadOnlyList<VerificationResult> Results)
{
    /// <summary>
    /// <see cref="Diagnostics"/> paired 1:1 with the module each came from,
    /// where known. Diagnostic locations carry only line/column, so a
    /// multi-file consumer routes each diagnostic to its source file through
    /// <see cref="ModuleFiles"/> using this attribution; entries whose module
    /// cannot be determined (e.g. host-compile errors) carry a null module.
    /// </summary>
    public IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics { get; init; } =
        System.Array.Empty<ModuleDiagnostic>();

    /// <summary>Module name → originating source file path, for diagnostic attribution.</summary>
    public IReadOnlyDictionary<string, string> ModuleFiles { get; init; } =
        new Dictionary<string, string>();

    /// <summary>
    /// The parsed modules of this run, positionally aligned with
    /// <see cref="ModulePaths"/>. Empty when parsing failed outright.
    /// Consumed by source-level coverage (<see cref="Coverage.TrulicCoverage"/>)
    /// and doc emission, which need the AST alongside the results.
    /// </summary>
    public IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl> Modules { get; init; } =
        System.Array.Empty<Trulic.Compiler.Ast.ModuleDecl>();

    /// <summary>The semantic analysis of <see cref="Modules"/>, or null when nothing parsed.</summary>
    public AnalysisResult? Analysis { get; init; }

    /// <summary>Originating .trulic path per module, aligned with <see cref="Modules"/>.</summary>
    public IReadOnlyList<string> ModulePaths { get; init; } = System.Array.Empty<string>();

    /// <summary>
    /// Emission-time branch table (target FQN → instrumented decision points),
    /// the authoritative branchId → source-span map coverage reporting joins
    /// against each result's <see cref="VerificationResult.BranchPath"/>.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<Trulic.Compiler.CodeGen.EmittedBranchSite>> BranchTables { get; init; } =
        new Dictionary<string, IReadOnlyList<Trulic.Compiler.CodeGen.EmittedBranchSite>>();

    /// <summary>
    /// The <c>proof</c> and <c>conjecture</c> claims the run did not discharge
    /// because a verify row of the same function failed (Q48). The row failure
    /// already fails the run; discharging the function's universal claims as
    /// well would spend solver time on logic known to be wrong.
    /// </summary>
    public IReadOnlyList<SkippedClaim> SkippedClaims { get; init; } = System.Array.Empty<SkippedClaim>();

    /// <summary>
    /// The body outcomes each <c>verify … forall</c> claim credits, keyed by
    /// <see cref="ClaimKey"/>
    /// (<see cref="Smt.ProofConjectureDispatcher.Output.ClaimOutcomes"/>).
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<Coverage.OutcomeKey>> ClaimOutcomes { get; init; } =
        new Dictionary<string, IReadOnlyList<Coverage.OutcomeKey>>();

    /// <summary>
    /// The key that names one claim across the run,
    /// <c>TargetFunction::EntryName</c>: the target (<c>Module.Function</c>)
    /// qualifies the entry, so two modules can each host a claim of one
    /// entry name. Every writer and reader of a claim-keyed map builds it here.
    /// </summary>
    public static string ClaimKey(string targetFunction, string entryName) =>
        $"{targetFunction}::{entryName}";

    /// <summary>
    /// Every decision outcome Z3 proved no legal input reaches, by target
    /// (<c>Module.Function</c>), nested ones included
    /// (<see cref="DeadOutcomeRule.Output.Dead"/>).
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> DeadOutcomes { get; init; } =
        new Dictionary<string, IReadOnlySet<Coverage.OutcomeKey>>();

    /// <summary>
    /// The outcomes the build named in a TRULIC3005 (<see cref="OutcomeObligationRule"/>),
    /// by target (<c>Module.Function</c>). The mutation step skips the sites
    /// they hold (#302): one hole, one report.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> UntakenOutcomes { get; init; } =
        new Dictionary<string, IReadOnlySet<Coverage.OutcomeKey>>();

    /// <summary>
    /// The rows Z3's inputs make for the untaken outcomes (#1276 Q2), the
    /// ones each TRULIC3005 names: what <c>trulic compile fix</c> inserts
    /// (<see cref="RowSuggestion.Rewrite"/>).
    /// </summary>
    public IReadOnlyList<RowSuggestion.Suggested> SuggestedRows { get; init; } = [];

    /// <summary>
    /// True when the run was asked to execute, the program carries a verify
    /// row or claim, and nothing of it ran
    /// (<see cref="VerifyRunner.StoppedBeforeRunning"/>). Such a run always
    /// holds an error the build rejects, so its
    /// <see cref="HasFailures"/> is true and <c>trulic compile</c> aborts it.
    /// </summary>
    public bool StoppedBeforeRunning { get; init; }

    /// <summary>
    /// The project configuration the run was made under, whose
    /// <c>diagnostics</c> overrides give each diagnostic the severity the
    /// build judges it at. Null for a run made without one.
    /// </summary>
    public Trulic.Compiler.Config.TrulicProjectConfig? Config { get; init; }

    /// <summary>
    /// True when the build rejects a diagnostic of the run at the severity
    /// <see cref="Config"/> gives it (a lowered error is no failure, a warning
    /// the project raises to an error is one; #1276 pass 8), or a result is
    /// Failed or Unverified. <c>trulic compile</c> counts the same
    /// diagnostics, then applies <c>verify.failOn</c> to the states.
    /// </summary>
    public bool HasFailures =>
        Internal.VerificationPipeline.TheBuildRejects(Diagnostics, Config) ||
        Results.Any(r => r.State is VerificationState.Failed or VerificationState.Unverified);

    /// <summary>Count of results in each four-state category.</summary>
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

/// <summary>
/// A <c>proof</c> or <c>conjecture</c> that a run did not discharge, because a
/// verify row of <paramref name="TargetFunction"/> failed or did not run (Q48).
/// </summary>
/// <param name="EntryName">The entry name the claim's result row would carry.</param>
/// <param name="TargetFunction">The module-qualified function, <c>Module.Function</c>.</param>
/// <param name="Kind">The claim kind, <see cref="Trulic.Runtime.Verification.ClaimKind.Forall"/>.</param>
/// <param name="SourceFile">The claim's source file.</param>
/// <param name="Line">The claim block's line.</param>
/// <param name="Column">The claim block's column.</param>
public sealed record SkippedClaim(
    string EntryName,
    string TargetFunction,
    Trulic.Runtime.Verification.ClaimKind Kind,
    string SourceFile,
    int Line,
    int Column);
