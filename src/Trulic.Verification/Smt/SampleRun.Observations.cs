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
        private readonly Dictionary<object?[], Observation> _seen = new(ArgKeyComparer.Instance);

        private sealed class ArgKeyComparer : IEqualityComparer<object?[]>
        {
            public static readonly ArgKeyComparer Instance = new();

            public bool Equals(object?[]? x, object?[]? y)
            {
                if (ReferenceEquals(x, y)) return true;
                if (x is null || y is null || x.Length != y.Length) return false;
                for (var i = 0; i < x.Length; i++)
                {
                    if (!ScalarEquals(x[i], y[i])) return false;
                }
                return true;
            }

            public int GetHashCode(object?[] obj)
            {
                var hash = new HashCode();
                for (var i = 0; i < obj.Length; i++)
                    AddScalarHash(ref hash, obj[i]);
                return hash.ToHashCode();
            }

            private static bool ScalarEquals(object? a, object? b)
            {
                if (ReferenceEquals(a, b)) return true;
                if (a is null || b is null) return false;
                if (a is decimal da && b is decimal db)
                {
                    Span<int> ba = stackalloc int[4];
                    Span<int> bb = stackalloc int[4];
                    decimal.GetBits(da, ba);
                    decimal.GetBits(db, bb);
                    return ba[0] == bb[0] && ba[1] == bb[1] && ba[2] == bb[2] && ba[3] == bb[3];
                }
                return a.Equals(b);
            }

            private static void AddScalarHash(ref HashCode hash, object? value)
            {
                if (value is decimal d)
                {
                    Span<int> bits = stackalloc int[4];
                    decimal.GetBits(d, bits);
                    hash.Add(bits[0]);
                    hash.Add(bits[1]);
                    hash.Add(bits[2]);
                    hash.Add(bits[3]);
                }
                else
                {
                    hash.Add(value);
                }
            }
        }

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
            if (run._runEntered || run._calls.Count != 0)
                return run.Evaluator.CallBody(_function, arguments);
            for (var i = 0; i < arguments.Length; i++)
                if (!Scalar(arguments[i]))
                    return run.Evaluator.CallBody(_function, arguments);

            var budget = run.Evaluator.Budget;
            if (_seen.TryGetValue(arguments, out var found) && found.Steps <= budget.MaxSteps - budget.Steps)
            {
                budget.AddSteps(found.Steps);
                run._running.AddRange(found.Decisions);
                run.Reused++;
                run._runEntered = true;
                var work = VerificationWork.Current.Value;
                work?.Decision(_function.Target, "reuse", index, found.Source);
                work?.Count("avoidedCalls", found.Calls.Count);
                return found.Result;
            }

            // Copy key before InvokeBody settles arguments in place.
            var key = new object?[arguments.Length];
            Array.Copy(arguments, key, arguments.Length);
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
