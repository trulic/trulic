using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    /// <summary>What one assignment does to a claim when run (#1049).</summary>
    internal enum ReplayKind
    {
        /// <summary>A row fails, or the run reaches a defect.</summary>
        Falsified,

        /// <summary>Every row that ran holds.</summary>
        Held,

        /// <summary>The assignment fails the claim's domain: its <c>where</c>
        /// clause, a binding's alias checks, or a record's checks.</summary>
        OutsideDomain,

        /// <summary>Every row rejects the assignment, so no row ran.</summary>
        Unreached,

        /// <summary>A landing throws: the landing gate (<c>TRULIC3020</c>),
        /// not the claim, answers for it, so the run says nothing about Z3's
        /// answer.</summary>
        LandingThrew,

        /// <summary>The interpreter cannot run the claim on it.</summary>
        Unknown,
    }

    internal readonly record struct ReplayResult(
        ReplayKind Kind,
        string Detail,
        VerificationFailureReason? Reason = null,
        SubjectOutcome? Original = null,
        SubjectOutcome? Candidate = null);

    /// <summary>
    /// Runs one assignment of the claim's bindings through the interpreter the
    /// sampler uses, judged by the same rule as a drawn sample
    /// (<see cref="JudgeCase"/>). The cross-check replays Z3's counterexample
    /// and Z3's domain input here.
    /// </summary>
    internal static ReplayResult Replay(
        ForallBlock conjecture,
        FunctionDecl enclosingFunction,
        ModuleAnalysis analysis,
        IReadOnlyDictionary<string, object> assignment)
    {
        if (enclosingFunction.Kind == FunctionKind.Extern || enclosingFunction.Body is null)
            return new(ReplayKind.Unknown, $"`{enclosingFunction.Name}` has no body to run");
        try
        {
            var (bindings, refusal) = ResolveBindings(conjecture, analysis, seed: 0);
            if (refusal is { } refused) return new(ReplayKind.Unknown, refused.Detail);
            var interpreter = new Interpreter(enclosingFunction, analysis.FunctionsByName, null, analysis);
            var env = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var binding in bindings)
            {
                if (!assignment.TryGetValue(binding.Name, out var value))
                    return new(ReplayKind.Unknown, $"binding `{binding.Name}` has no value");
                if (binding.Record is { } record && !Admits(record, value, interpreter))
                    return new(ReplayKind.OutsideDomain, $"{binding.Name} = {Show(value)} fails its type's checks");
                env[binding.Name] = value;
            }
            var verdict = JudgeCase(conjecture, enclosingFunction, analysis, bindings, env, interpreter);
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

    /// <summary>What a judged case says about the replayed assignment
    /// <paramref name="shown"/>.</summary>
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

    /// <summary>Whether <paramref name="value"/> is one <paramref name="gen"/>
    /// could have drawn: each field and item inside its own checks, and the
    /// record inside its own.</summary>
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
