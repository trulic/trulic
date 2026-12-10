using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Smt;
using Trulic.Compiler.Naming;

namespace Trulic.Verification.Tests;

/// <summary>
/// The sampler's own answer to a <c>verify … forall</c> claim of a finished
/// run. The pipeline samples a claim only when Z3 refuses it (#922), so a test
/// that pins what BOTH tiers say about one claim asks the sampler here. The
/// claim is normalized, analysed and seeded exactly as
/// <see cref="ProofConjectureDispatcher"/> does, and the outcome and reason
/// are mapped by the dispatcher's own mappers, so this is the row the
/// dispatcher would build from the sample, before the Z3 refusal is folded in.
/// </summary>
internal static class SamplerTier
{
    public static VerificationResult Answer(VerifyRun run, string entryName) =>
        Answer(run.Modules, run.ModulePaths, entryName);

    public static VerificationResult Answer(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string> modulePaths, string entryName)
    {
        var calleeEmits = ModuleVisibility.BuildCalleeEmits(modules);
        var targetHashes = LogicHasher.ComputeTargetHashes(modules);
        for (var i = 0; i < modules.Count; i++)
        {
            var module = ProofClaimKeys.Normalize(modules, i, calleeEmits);
            foreach (var fn in module.Declarations.OfType<FunctionDecl>())
            {
                foreach (var block in fn.ForallBlocks)
                {
                    if (VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, fn.Name, block.Name) != entryName)
                        continue;

                    var sample = ConjectureSampler.Sample(
                        block, fn, module, ModuleAnalysis.Build(module, modules),
                        ProofClaimKeys.For(module.Name, fn.Name, block, targetHashes));
                    return new VerificationResult(
                        EntryName: entryName,
                        SourceFile: i < modulePaths.Count ? modulePaths[i] : "",
                        Line: block.Location.Line,
                        Column: block.Location.Column,
                        State: ProofConjectureDispatcher.MapConjectureOutcome(sample.Outcome),
                        Message: sample.Detail,
                        TargetFunction: $"{module.Name}.{fn.Name}",
                        Reason: ProofConjectureDispatcher.ConjectureReason(sample.Outcome, sample.Declined),
                        SampledCases: sample.CasesRun);
                }
            }
        }

        throw new InvalidOperationException($"no forall claim is named '{entryName}'");
    }
}
