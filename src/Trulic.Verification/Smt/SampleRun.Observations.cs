using System.Collections;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Verification.Smt;

internal sealed partial class SampleRun
{
    internal static bool ReuseEnabled =>
        !string.Equals(Environment.GetEnvironmentVariable("TRULIC_VERIFICATION_REUSE"), "off", StringComparison.OrdinalIgnoreCase);

    private List<string>? _observedCalls;

    // A table belongs to one bound subject in one sample. Neither replay nor compiled rows use it.
    internal sealed class Observations
    {
        private readonly CoreProgramFunction _function;
        private readonly Hashtable _seen = new(StructuralComparisons.StructuralEqualityComparer);

        private sealed record Observation(int Source, object Result, long Steps,
            (int Site, int Outcome)[] Decisions, List<string> Calls);

        private Observations(CoreProgramFunction function) => _function = function;

        internal static Observations? For(CoreProgramFunction function) =>
            function.Core is { Kind: FunctionKind.Pure, Capabilities.Length: 0, Body: not null }
                && !function.Emits && !function.Declared.Synthesized
                && ReuseEnabled
                ? new(function) : null;

        internal void Clear() => _seen.Clear();

        private static bool Scalar(object? value) => value is long or bool or string or decimal or Rational
            or EvaluatedCase { Values.Length: 0 };

        internal object? Invoke(SampleRun run, int index, object?[] arguments)
        {
            if (run._runEntered || run._calls.Count != 0 || arguments.Any(value => !Scalar(value)))
                return run.Evaluator.CallBody(_function, arguments);

            // InvokeBody settles its arguments in place. Decimal equality also discards scale and signed zero.
            var key = arguments.Select(value => value is decimal number ? decimal.GetBits(number) : value).ToArray();
            var budget = run.Evaluator.Budget;
            if (_seen[key] is Observation found && found.Steps <= budget.MaxSteps - budget.Steps)
            {
                for (long step = 0; step < found.Steps; step++) budget.Step();
                run._running.UnionWith(found.Decisions);
                run.Reused++;
                run._runEntered = true;
                var work = VerificationWork.Current.Value;
                work?.Decision(_function.Target, "reuse", index, found.Source);
                work?.Count("avoidedCalls", found.Calls.Count);
                return found.Result;
            }

            var before = budget.Steps;
            var landings = run._landings.Count;
            var calls = run._observedCalls = [];
            try
            {
                var result = run.Evaluator.CallBody(_function, arguments);
                if (run._runEntered && run._calls.Count == 0 && run._landings.Count == landings && Scalar(result))
                    _seen[key] = new Observation(index, result!, budget.Steps - before, [.. run._running], calls);
                return result;
            }
            finally
            {
                run._observedCalls = null;
            }
        }
    }
}
