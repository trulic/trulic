using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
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
    /// Witnessed-variant keys (<see cref="Key"/>): the function and the
    /// declaring identity of the kind a passing row names, as the function's
    /// channels judge the row in its module's scope
    /// (<see cref="RejectionConstructions"/>), which
    /// <see cref="RejectionCompletenessGenerator"/> looks up.
    /// </summary>
    public static IReadOnlySet<string> Build(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<VerificationResult> executedResults)
    {
        // Index passing manifest verify rows by (TargetFunction, EntryName).
        // Module-VC rows are excluded by their non-None Claim. The join below
        // keys strictly on verify-derived entry names (VerifyEntryNaming), so
        // forall results never match a verify assertion — no EntryName prefix
        // filter is needed, and adding one wrongly excludes a verify block on a
        // function literally named `forall_*`.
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
            RejectionScope? scope = null;
            foreach (var decl in module.Declarations)
            {
                if (decl is not FunctionDecl fn || fn.Rejects is null) continue;
                var target = $"{module.Name}.{fn.Name}";
                scope ??= RejectionScope.For(module, modules);
                var constructions = RejectionConstructions.For(fn, scope.Value);

                foreach (var block in fn.VerifyBlocks)
                {
                    for (int i = 0; i < block.Assertions.Count; i++)
                    {
                        var rej = block.Assertions[i].Expected.RejectsValue;
                        if (rej is null) continue;
                        var entryName = VerifyEntryNaming.EntryName(
                            fn.Name, block.Name, i, block.Assertions.Count);
                        if (passed.Contains((target, entryName))
                            && constructions.RowIdentityOf(rej) is { } identity)
                            witnessed.Add(Key(target, identity));
                    }
                }
            }
        }
        return witnessed;
    }

    /// <summary>The key of a witness: <c>{Module.Fn}::{identity}</c>, where
    /// the identity is <see cref="Trulic.Compiler.Analysis.RejectionKind.Identity"/>.</summary>
    public static string Key(string target, string identity) => $"{target}::{identity}";
}
