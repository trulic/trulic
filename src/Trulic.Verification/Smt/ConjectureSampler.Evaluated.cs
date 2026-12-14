using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Runtime;

namespace Trulic.Verification.Smt;

public sealed partial class ConjectureSampler
{
    /// <summary>A <c>forall</c> claim run on the Core-IR evaluator (ADR-0049): each binding of its binders runs its
    /// <c>where</c> and its rows over the lowered program, and the failed checks the run reports decide the case.</summary>
    private sealed class EvaluatedForall
    {
        private readonly SampleRun _run;
        private readonly CoreForallScope _scope;
        private readonly BoundFunctionDecl _function;

        private EvaluatedForall(SampleRun run, CoreForallScope scope, BoundFunctionDecl function)
        {
            _run = run;
            _scope = scope;
            _function = function;
        }

        public static EvaluatedForall Of(ForallBlock conjecture, FunctionDecl function, BoundModule hir)
        {
            var run = new SampleRun(SampleProgram.For(hir, function), $"{hir.Name}.{function.Name}");
            var scope = run.Evaluator.Forall(hir.Name, function.Name, conjecture.Location)
                ?? throw new InvalidOperationException($"the claim `{conjecture.Name}` has no core IR to run");
            return new EvaluatedForall(run, scope, hir.BindFunction(function));
        }

        private CoreProgramModule Module => _scope.Function.Module;

        /// <summary>Whether <paramref name="value"/>, drawn by <paramref name="gen"/>, passes every check of the type
        /// <paramref name="gen"/> draws, at every level.</summary>
        public bool Admits(ValueGen gen, object value) =>
            gen.Type is { } type && _run.Run(() => Converts(_run, value, type, Module, _scope.Block));

        public CaseVerdict Judge(Dictionary<string, object> assignment) => _run.Run(() => JudgeCase(assignment));

        public IReadOnlyList<Coverage.OutcomeKey>? Taken() => _run.Taken(_function);

        private object?[] Binders(Dictionary<string, object> assignment) =>
            [.. _scope.Block.Binders.Select(binder => SampleValues.ToEvaluator(
                _run.Evaluator,
                assignment.TryGetValue(binder.SourceName, out var value)
                    ? value
                    : throw new InvalidOperationException($"binding `{binder.SourceName}` has no value"),
                binder.Type ?? throw new InvalidOperationException($"binding `{binder.SourceName}` has no type"),
                Module, _scope.Block))];

        private CaseVerdict JudgeCase(Dictionary<string, object> assignment)
        {
            var counted = false;
            try
            {
                CoreForallCase bound;
                try
                {
                    _run.BeginRow();
                    bound = _run.Evaluator.Bind(_scope, Binders(assignment));
                    if (!bound.Where())
                        return new(CaseKind.Excluded, Counted: false);
                }
                catch (Exception filterEscape) when (DefectOf(filterEscape) is not null)
                {
                    return new(CaseKind.FilterUnevaluated, Counted: false);
                }

                counted = true;
                var anyRowEvaluated = false;
                for (var row = 0; row < _scope.Block.Rows.Length; row++)
                {
                    _run.BeginRow();
                    CoreForallRowOutcome outcome;
                    try
                    {
                        outcome = bound.Row(row);
                    }
                    catch (Exception rejected) when (rejected is SampleCheckRejectedException or SampleLandingRejectedException or CoreForallRejectionException
                        || _run.LandingOf(rejected) is { OutsideBodies: true })
                    {
                        continue;
                    }
                    if (outcome == CoreForallRowOutcome.Rejected)
                        continue;
                    _run.CommitRow();
                    anyRowEvaluated = true;
                    if (outcome == CoreForallRowOutcome.Failed)
                        return new(CaseKind.Fails, Counted: true);
                }
                return anyRowEvaluated ? new(CaseKind.Held, Counted: true) : new(CaseKind.Unreached, Counted: false);
            }
            catch (Exception rejected) when (rejected is SampleCheckRejectedException or SampleLandingRejectedException or CoreForallRejectionException)
            {
                return new(CaseKind.Excluded, Counted: false);
            }
            catch (Exception threw) when (_run.LandingOf(threw) is { } landing)
            {
                return landing.OutsideBodies
                    ? new(CaseKind.Excluded, Counted: false)
                    : new(CaseKind.LandingThrew, counted, LandingThrewException.Of(landing));
            }
            catch (Exception escaped)
            {
                return new(CaseKind.Escaped, counted, escaped);
            }
        }
    }

    /// <summary>Whether <paramref name="value"/> converts to an evaluator value of <paramref name="type"/>: every check
    /// on the way holds, and none of them faults.</summary>
    private static bool Converts(SampleRun run, object? value, BoundType type, CoreProgramModule module, CoreNode at)
    {
        try
        {
            _ = SampleValues.ToEvaluator(run.Evaluator, value, type, module, at);
            return true;
        }
        catch (Exception refused) when (OutsideDomain(run, refused))
        {
            return false;
        }
    }

    /// <summary>Whether <paramref name="refused"/> says the value is outside its type's domain: a failed check of a
    /// function, an alias or a record, or a defect while one ran.</summary>
    private static bool OutsideDomain(SampleRun run, Exception refused) =>
        refused is SampleCheckRejectedException or SampleLandingRejectedException or CoreForallRejectionException
            or AliasValidationException or RecordValidationException
        || run.LandingOf(refused) is not null
        || DefectOf(refused) is not null;
}
