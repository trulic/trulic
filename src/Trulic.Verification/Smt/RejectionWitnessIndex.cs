using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification.Smt;

/// <summary>
/// Builds the set of rejection variants <em>witnessed</em> by a passing verify
/// row (ADR-0010, tier 1). A verify assertion of the form <c>(args) rejects
/// Err.Variant</c> that executed and passed is a concrete existence proof that
/// the variant is producible — so rejection-completeness can discharge it
/// without the solver.
///
/// <para>This couples the module-VC phase to verify-row outcomes: the driver
/// executes rows first and passes their results here, so the index reflects the
/// current run's row health (a broken witness row drops out, degrading the VC to
/// the symbolic tier — the correct signal per ADR-0010).</para>
/// </summary>
internal static class RejectionWitnessIndex
{
    /// <summary>
    /// Witnessed-variant keys, formatted <c>"{Module.Fn}::{Union}.{Variant}"</c>
    /// to match <see cref="RejectionCompletenessGenerator"/>'s lookup.
    /// </summary>
    public static IReadOnlySet<string> Build(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<VerificationResult> executedResults)
    {
        // Index passing manifest verify rows by (TargetFunction, EntryName).
        // Module-VC rows are excluded by their non-None Claim. The join below
        // keys strictly on verify-derived entry names (VerifyEntryNaming), so
        // proof / conjecture results never match a verify assertion — no
        // EntryName prefix filter is needed, and adding one wrongly excludes a
        // verify block on a function literally named `proof_*` / `conjecture_*`.
        var passed = new HashSet<(string Target, string Entry)>();
        foreach (var r in executedResults)
        {
            if (r.State != VerificationState.Verified) continue;
            if (r.Claim != ModuleVcClaim.None) continue;
            passed.Add((r.TargetFunction, r.EntryName));
        }

        var witnessed = new HashSet<string>(StringComparer.Ordinal);
        if (passed.Count == 0) return witnessed;

        foreach (var module in modules)
        {
            foreach (var decl in module.Declarations)
            {
                if (decl is not FunctionDecl fn || fn.Rejects is null) continue;
                var rejectsName = fn.Rejects.Name;
                var target = $"{module.Name}.{fn.Name}";

                foreach (var block in fn.VerifyBlocks)
                {
                    for (int i = 0; i < block.Assertions.Count; i++)
                    {
                        var rej = block.Assertions[i].Expected.RejectsValue;
                        if (rej is null) continue;
                        var variantKey = VariantKeyOf(rej, rejectsName);
                        if (variantKey is null) continue;

                        var entryName = VerifyEntryNaming.EntryName(
                            fn.Name, block.Name, i, block.Assertions.Count);
                        if (passed.Contains((target, entryName)))
                            witnessed.Add($"{target}::{variantKey}");
                    }
                }
            }
        }
        return witnessed;
    }

    // A `rejects` expectation names a variant as `Union.Variant`,
    // `Union.Variant(...)`, or a bare `Variant`. Normalise to the
    // `{rejectsName}.{Variant}` key the generator uses; return null when it does
    // not address a variant of this function's declared rejects union.
    private static string? VariantKeyOf(AstNode rejectsValue, string rejectsName)
    {
        var (union, variant) = LastTwoSegments(rejectsValue);
        if (variant is null) return null;
        // A qualified reference must name this function's rejects union; a bare
        // variant inherits it.
        if (union is null || union == rejectsName)
            return $"{rejectsName}.{variant}";
        return null;
    }

    private static (string? Union, string? Variant) LastTwoSegments(AstNode node) => node switch
    {
        CallExpr call => LastTwoSegments(call.Target),
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 => (q.Parts[^2], q.Parts[^1]),
        QualifiedIdentifierExpr q => (null, q.Parts[0]),
        IdentifierExpr id => (null, id.Name),
        _ => (null, null),
    };
}
