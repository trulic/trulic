using Trulic.Compiler.Analysis;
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

        public int[] Accepted { get; }

        private EvaluatedForall(SampleRun run, CoreForallScope scope, BoundFunctionDecl function)
        {
            _run = run;
            _scope = scope;
            _function = function;
            Accepted = new int[scope.Block.Rows.Length];
        }

        public static EvaluatedForall Of(BoundForall conjecture, BoundFunctionDecl function, BoundModule hir)
        {
            var run = new SampleRun(SampleProgram.For(hir, function), $"{hir.Name}.{function.Name}") { EvaluatesForall = true };
            var scope = run.Evaluator.Forall(hir.Name, function.Name, conjecture.Location)
                ?? throw new InvalidOperationException($"the claim `{conjecture.Name}` has no core IR to run");
            return new EvaluatedForall(run, scope, function);
        }

        private CoreProgramModule Module => _scope.Function.Module;

        /// <summary>Whether <paramref name="value"/>, drawn by <paramref name="gen"/>, passes every check of the type
        /// <paramref name="gen"/> draws, at every level.</summary>
        public bool Admits(ValueGen gen, object value) =>
            gen.Type is { } type && _run.Run(() => Converts(_run, value, type, Module, _scope.Block));

        public IEnumerable<Dictionary<string, object>> ExampleInputs(Dictionary<string, string> slots, int limit)
        {
            foreach (var row in _scope.Function.Core.Verify.SelectMany(block => block.Rows).Take(limit))
            {
                var values = new Dictionary<string, object>(StringComparer.Ordinal);
                try
                {
                    foreach (var (slot, raw) in _run.Run(() => _run.Evaluator.RowInputs(Module.Name, row)))
                    {
                        // A candidate supplies parameters only. The assertion evaluates its own capabilities.
                        if (slot.Kind == BoundRowSlotKind.Parameter && slots.TryGetValue(slot.Name, out var name)
                            && SampleValues.FromEvaluator(raw, _run.Program.Program) is { } value)
                            values.TryAdd(name, value);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (OperationalReason(ex) is null)
                {
                    // A row whose inputs cannot be built supplies no assignment.
                    continue;
                }
                if (values.Count == _scope.Block.Binders.Length) yield return values;
            }
        }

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
                    Accepted[row]++;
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
