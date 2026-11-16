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
            foreach (var decl in module.Declarations)
            {
                if (decl is not FunctionDecl fn || fn.Rejects is null) continue;
                var channels = fn.RejectsChannels.Select(c => ChannelKey(c.Name, module.Name)).ToList();
                var target = $"{module.Name}.{fn.Name}";

                foreach (var block in fn.VerifyBlocks)
                {
                    for (int i = 0; i < block.Assertions.Count; i++)
                    {
                        var rej = block.Assertions[i].Expected.RejectsValue;
                        if (rej is null) continue;
                        var entryName = VerifyEntryNaming.EntryName(
                            fn.Name, block.Name, i, block.Assertions.Count);
                        if (!passed.Contains((target, entryName))) continue;
                        foreach (var rejectsName in channels)
                        {
                            if (VariantKeyOf(rej, rejectsName) is { } variantKey)
                                witnessed.Add($"{target}::{variantKey}");
                        }
                    }
                }
            }
        }
        return witnessed;
    }

    /// <summary>The key <see cref="RejectionCompletenessGenerator"/> gives a
    /// channel: a whole error behind the module's own name (<c>M.E</c>) is the
    /// module's <c>E</c>.</summary>
    private static string ChannelKey(string channel, string module) =>
        channel.StartsWith(module + ".", StringComparison.Ordinal)
        && channel.IndexOf('.', module.Length + 1) < 0
            ? channel.Substring(module.Length + 1)
            : channel;

    /// <summary>
    /// The `{rejectsName}.{Variant}` key a row addresses, or null when it
    /// addresses no variant of the channel <paramref name="rejectsName"/>. A
    /// bare variant is keyed under every channel; only a channel that declares
    /// it is ever looked up, and a bare name two channels share is TRULIC2003. The
    /// spelling resolves through <see cref="RejectionForms"/> — the owner
    /// <c>ContractValidator</c> and <c>ManifestEmitter</c> read — so a row the
    /// manifest checked against a member credits that same member here.
    /// </summary>
    private static string? VariantKeyOf(AstNode rejectsValue, string rejectsName)
    {
        if (RejectionForms.Resolve(rejectsValue) is not { } form) return null;
        // A qualified reference must name this function's rejects union; a bare
        // variant inherits it. `OwnerType` is where the rule that an import
        // qualifier sits in FRONT of the type is stated.
        return form.OwnerType is null || form.OwnerType == rejectsName
            ? $"{rejectsName}.{form.Variant}"
            : null;
    }
}
