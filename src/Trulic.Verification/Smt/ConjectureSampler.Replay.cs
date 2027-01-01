using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    internal enum ReplayKind
    {
        Falsified,

        Held,

        OutsideDomain,

        Unreached,

        LandingThrew,

        Unknown,
    }

    internal readonly record struct ReplayResult(
        ReplayKind Kind,
        string Detail,
        VerificationFailureReason? Reason = null,
        SubjectOutcome? Original = null,
        SubjectOutcome? Candidate = null,
        DefectKind? Defect = null,
        bool InFilter = false)
    {
        internal object?[]? Arguments { get; init; }
    }

    internal static ReplayResult CompleteInput(
        BoundForall block, BoundFunctionDecl fn, BoundModule hir, WitnessModel? witness, bool falsify, int? assertion = null)
    {
        try
        {
            var judge = EvaluatedForall.Of(block, fn, hir);
            var replay = judge.CompleteInput(witness, assertion, falsify);
            return replay.Kind == ReplayKind.Falsified ? replay with { Arguments = judge.Arguments } : replay;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception escaped)
        {
            return new(ReplayKind.Unknown, escaped.Message, OperationalReason(escaped));
        }
    }

    internal static ReplayResult Replay(
        BoundForall conjecture,
        BoundFunctionDecl enclosingFunction,
        BoundModule hir,
        IReadOnlyDictionary<string, object> assignment, int? assertion = null)
    {
        if (enclosingFunction.Kind == FunctionKind.Extern || enclosingFunction.Body is null)
            return new(ReplayKind.Unknown, $"`{enclosingFunction.Name}` has no body to run");
        try
        {
            var judge = EvaluatedForall.Of(conjecture, enclosingFunction, hir);
            var env = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var binding in conjecture.Bindings)
            {
                if (!assignment.TryGetValue(binding.Name, out var value))
                    return new(ReplayKind.Unknown, $"binding `{binding.Name}` has no value");
                env[binding.Name] = value;
            }
            // Only a type with a generator names the binding whose checks fail; the judge excludes the others.
            foreach (var binding in ResolveBindings(conjecture, hir, seed: 0).Bindings)
            {
                if (binding.Record is { } record && !judge.Admits(record, env[binding.Name]))
                    return new(ReplayKind.OutsideDomain, $"{binding.Name} = {Show(env[binding.Name])} fails its type's checks");
            }
            var verdict = judge.Judge(env, assertion);
            if (verdict.Kind == CaseKind.Escaped && verdict.Escape is OperationCanceledException)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(verdict.Escape);
            var replay = ReplayOf(verdict, FormatAssignment(env));
            return replay.Kind == ReplayKind.Falsified ? replay with { Arguments = judge.Arguments } : replay;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception escaped)
        {
            return new(ReplayKind.Unknown, CoreEvaluationRefusal.Told(escaped), OperationalReason(escaped));
        }
    }

    internal static ReplayResult ReplayOf(CaseVerdict verdict, string shown) => verdict.Kind switch
    {
        CaseKind.Held => new(ReplayKind.Held, shown),
        CaseKind.Fails => new(ReplayKind.Falsified, shown),
        CaseKind.LandingThrew => new(ReplayKind.LandingThrew, $"{verdict.Escape!.Message}; {shown}"),
        CaseKind.Excluded or CaseKind.BindingUnevaluated => new(ReplayKind.OutsideDomain, shown),
        CaseKind.FilterRejected => new(ReplayKind.Unknown, $"a call in the `where` clause rejected: {shown}",
            VerificationFailureReason.SolverIncomplete),
        CaseKind.Unreached => new(ReplayKind.Unreached, shown),
        _ => DefectOf(verdict.Escape!) is { } defect
            ? new(ReplayKind.Falsified, $"defect ({defect.Label()}): {RuntimeDefects.Text(verdict.Escape!, defect)}; {shown}",
                Defect: defect, InFilter: verdict.Kind == CaseKind.FilterDefect)
            : new(ReplayKind.Unknown,
                $"interpreter could not evaluate: {CoreEvaluationRefusal.Told(verdict.Escape!)}; {shown}",
                OperationalReason(verdict.Escape!)),
    };
}
