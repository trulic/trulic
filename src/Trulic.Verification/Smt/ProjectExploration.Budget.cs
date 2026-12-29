using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Mutation;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Smt;

internal static partial class ProjectExploration
{
    private static List<Question> PrepareQuestions(
        Question[] questions,
        VerifyRun run,
        MutationRatchet.Stored? baseline,
        Trulic.Compiler.CoreIr.Evaluation.CoreProgram? sharedProgram,
        IReadOnlyDictionary<string, MutationRatchet.Entry>? current,
        CancellationToken token)
    {
        if (baseline?.Catalog != MutationRatchet.CatalogVersion) baseline = null;
        current ??= baseline is null ? null : MutationRatchet.Current(run.Modules, run.UntakenOutcomes, run.Analysis);
        var results = run.Results.ToLookup(r => r.TargetFunction, StringComparer.Ordinal);
        var hosts = new HashSet<string>(StringComparer.Ordinal);
        if (run.Modules.Any(m => m.IsExtern))
        {
            var links = ModuleLinks.Of(run.Modules);
            for (var i = 0; i < run.Modules.Count; i++)
                if (links.WithImports([i]).Any(j => run.Modules[j].IsExtern)) hosts.Add(run.Modules[i].Name);
        }
        var open = new List<Question>();
        foreach (var q in questions)
        {
            token.ThrowIfCancellationRequested();
            if (q.Proved) continue;
            q.Control = q.Claim is null && hosts.Contains(q.Module.Name)
                ? IndependentInputs.Unavailable : IndependentInputs.For(q.Function, q.Module, q.Claim, q.Row);
            if (q.Control.Capacity == 0) continue;
            if (q.Claim is null && !EngineBatch.CanInvoke((sharedProgram ?? SampleProgram.For(q.Module).Program).Function(q.Module.Name, q.Function.Name)))
            {
                q.Control = IndependentInputs.Unavailable;
                continue;
            }

            var target = q.Target;
            var changed = baseline is not null && MutationRatchet.IsChanged(target, current!, baseline.Entries);
            var prior = changed ? null : baseline?.Entries.GetValueOrDefault(target);
            var evidence = results[target];
            q.Focus = ExplorationPolicyFunctions.Prioritize(
                evidence.Any(r => r.Reason == VerificationFailureReason.ToolchainDisagreement || r.CrossCheck?.Kind == CrossCheckKind.Disputed)
                    || prior?.Variants?.Any(v => v.DiagnosticCode == DiagnosticCodes.ToolchainDisagreement) == true,
                prior?.Verdicts?.Survivors > 0,
                evidence.Any(r => r.SolverRefusal is not null || r.SampledCases is not null
                    || VerificationStatePolicy.IsForall(r) && r.State is VerificationState.Refused or VerificationState.Unverified),
                run.UntakenOutcomes.GetValueOrDefault(target)?.Any(k => run.DeadOutcomes.GetValueOrDefault(target)?.Contains(k) != true) == true,
                HasHistory(q), changed);
            open.Add(q);
        }
        return open;
    }

    private static void DistributeBudget(List<Question> open, ExplorationConfig config)
    {
        // A narrow budget rotates the first turn with the seed. Let each question reach common boundaries.
        const int initialTurns = 7;
        var left = config.Budget;
        var start = left < open.Count ? config.Seed % open.Count : 0;
        for (var turn = 0; turn < initialTurns && left > 0; turn++)
            for (var i = 0; i < open.Count && left > 0; i++)
            {
                var question = open[(start + i) % open.Count];
                if (question.Budget == question.Control!.Capacity) continue;
                question.Budget++;
                left--;
            }

        var queue = new Queue<Question>(open.Where(q => q.Budget < q.Control!.Capacity)
            .OrderByDescending(q => ExplorationPolicyFunctions.Turns(q.Focus)));
        while (left > 0 && queue.TryDequeue(out var question))
        {
            var turns = (int)ExplorationPolicyFunctions.Turns(question.Focus);
            var available = question.Control!.Capacity - question.Budget;
            var extra = Math.Min(left, Math.Min(available, turns));
            question.Budget += extra;
            left -= extra;
            if (available > extra) queue.Enqueue(question);
        }
    }

    private static bool HasHistory(Question q)
    {
        foreach (var parameter in q.Function.Parameters)
        {
            if (parameter.Type.Type is not { } type || q.Module.Analysis.ResolvedDeclarationOf(type) is not { } found) continue;
            var transitions = q.Module.Declaring(found.Module).Node(found.Declaration) switch
            {
                BoundRecordDecl record => record.Transitions,
                BoundUnionDecl union => union.Transitions,
                _ => null,
            };
            if (transitions?.Verify.Any(block => block.Rows.Any(row => row.ContinuesHistory)) == true) return true;
        }
        return false;
    }
}
