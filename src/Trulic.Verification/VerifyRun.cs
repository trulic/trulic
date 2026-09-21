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
    /// True when any compiler error or verification failure/unverified
    /// state is present. Drives <c>compile verify</c>'s exit code.
    /// </summary>
    public bool HasFailures =>
        Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) ||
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
