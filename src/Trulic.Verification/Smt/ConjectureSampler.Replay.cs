using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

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
        SubjectOutcome? Candidate = null);

    internal static ReplayResult Replay(
        ForallBlock conjecture,
        FunctionDecl enclosingFunction,
        BoundModule hir,
        IReadOnlyDictionary<string, object> assignment)
    {
        if (enclosingFunction.Kind == FunctionKind.Extern || enclosingFunction.Body is null)
            return new(ReplayKind.Unknown, $"`{enclosingFunction.Name}` has no body to run");
        try
        {
            var (bindings, refusal) = ResolveBindings(conjecture, hir, seed: 0);
            if (refusal is { } refused) return new(ReplayKind.Unknown, refused.Detail);
            var interpreter = new Interpreter(enclosingFunction, hir.Analysis.FunctionsByName, hir);
            var env = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var binding in bindings)
            {
                if (!assignment.TryGetValue(binding.Name, out var value))
                    return new(ReplayKind.Unknown, $"binding `{binding.Name}` has no value");
                if (binding.Record is { } record && !Admits(record, value, interpreter))
                    return new(ReplayKind.OutsideDomain, $"{binding.Name} = {Show(value)} fails its type's checks");
                env[binding.Name] = value;
            }
            var verdict = JudgeCase(conjecture, enclosingFunction, hir, bindings, env, interpreter);
            if (verdict.Kind == CaseKind.Escaped && verdict.Escape is OperationCanceledException)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(verdict.Escape);
            return ReplayOf(verdict, FormatAssignment(env));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception escaped)
        {
            return new(ReplayKind.Unknown, $"{escaped.GetType().Name}: {escaped.Message}", OperationalReason(escaped));
        }
    }

    internal static ReplayResult ReplayOf(CaseVerdict verdict, string shown) => verdict.Kind switch
    {
        CaseKind.Held => new(ReplayKind.Held, shown),
        CaseKind.Fails => new(ReplayKind.Falsified, shown),
        CaseKind.LandingThrew => new(ReplayKind.LandingThrew, $"{verdict.Escape!.Message}; {shown}"),
        CaseKind.Excluded or CaseKind.FilterUnevaluated => new(ReplayKind.OutsideDomain, shown),
        CaseKind.Unreached => new(ReplayKind.Unreached, shown),
        _ => DefectOf(verdict.Escape!) is { } defect
            ? new(ReplayKind.Falsified, $"defect ({defect.Label()}): {verdict.Escape!.Message}; {shown}")
            : new(ReplayKind.Unknown,
                $"interpreter could not evaluate: {verdict.Escape!.GetType().Name}: {verdict.Escape.Message}; {shown}",
                OperationalReason(verdict.Escape)),
    };

    private static bool Admits(ValueGen gen, object value, Interpreter interpreter) => gen switch
    {
        ScalarGen scalar => scalar.AliasChecks.Count == 0 || interpreter.ChecksHold(scalar.AliasChecks, ValueEnv(value)),
        FiniteGen finite => interpreter.ChecksHold(finite.Checks, ValueEnv(value)),
        ListGen list => value is System.Collections.IList items
            && (list.Element is null
                ? items.Count == 0
                : items.Cast<object>().All(item => Admits(list.Element, item, interpreter))),
        RecordGen record => value is RecordValue drawn
            && record.Fields.All(field => drawn.Fields.TryGetValue(field.Name, out var fieldValue)
                && Admits(field.Gen, fieldValue, interpreter))
            && interpreter.ChecksHold(record.Checks, Interpreter.RecordEnv(drawn))
            && (record.AliasChecks.Count == 0 || interpreter.ChecksHold(record.AliasChecks, ValueEnv(value))),
        _ => false,
    };
}
