using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using BenchmarkDotNet.Attributes;

namespace Trulic.Benchmarks;

/// <summary>
/// Self-test for the smoke gate's own parameter-injection logic.
/// <para>
/// <see cref="BenchmarkSmoke.InjectParameters"/> and the helpers it calls are
/// reflection over BenchmarkDotNet's declaration rules, with several failure
/// branches that the real benchmark suite never reaches — every shipped
/// benchmark is, by construction, well-formed. Those branches are what keep a
/// mis-declared benchmark from passing the gate, so they are pinned here against
/// probe classes that are deliberately malformed.
/// </para>
/// <para>
/// The probes declare no <c>[Benchmark]</c> methods, so the assembly sweep in
/// <see cref="BenchmarkSmoke.RunAsync"/> — which selects on exactly that — never
/// picks them up. <c>--smoke</c> runs this self-test first and fails the gate if
/// it does not pass, so the error paths are exercised by the same CI job that
/// runs the benchmarks.
/// </para>
/// </summary>
// [ExcludeFromCodeCoverage] is declared once on the other half of this partial.
internal static partial class BenchmarkSmoke
{
    /// <summary>
    /// Run every probe case. Returns the number of failures, writing each to
    /// stderr; zero means the gate's parameter logic behaves as specified.
    /// </summary>
    public static async Task<int> RunSelfTestAsync()
    {
        var failures = new List<string>();

        foreach (var (probe, expectedSuffix, expectedFailure) in InjectionCases())
            CheckInjection(probe, expectedSuffix, expectedFailure, failures);

        foreach (var (probe, memberName, expected) in ValueSetCases())
            CheckValueSet(probe, memberName, expected, failures);

        CheckProbesAreNotDiscoveredAsBenchmarks(failures);

        if (failures.Count > 0)
        {
            await Console.Error.WriteLineAsync(
                $"Benchmark smoke SELF-TEST FAILED ({failures.Count} failure(s)):").ConfigureAwait(false);
            foreach (var failure in failures)
                await Console.Error.WriteLineAsync($"  {failure}").ConfigureAwait(false);
            return failures.Count;
        }

        await Console.Out.WriteLineAsync(
            $"  Self-test: {InjectionCases().Count} injection cases, {ValueSetCases().Count} value-set cases OK").ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Each case is a probe class, the exact <c>[params: ...]</c> suffix
    /// injection must return (or <c>null</c> when it must fail), and the
    /// fragment the recorded failure must contain (empty when it must succeed).
    /// </summary>
    private static List<(Type Probe, string? Suffix, string Failure)> InjectionCases() =>
    [
        // --- accepted declarations -------------------------------------
        (typeof(NoParameters), "", ""),
        (typeof(LiteralParams), " [params: Size=100]", ""),
        (typeof(PublicField), " [params: Size=5]", ""),
        (typeof(AllValuesBool), " [params: Flag=False]", ""),
        (typeof(AllValuesEnum), " [params: Kind=Fast]", ""),
        // A Nullable<T> starts at null, which renders as an empty value.
        (typeof(AllValuesNullableBool), " [params: Maybe=]", ""),
        (typeof(SourceStaticProperty), " [params: N=7]", ""),
        (typeof(SourceInstanceMethod), " [params: S=a]", ""),
        (typeof(SourceStaticField), " [params: N=11]", ""),
        // Members are injected in Ordinal name order, not reflection order.
        (typeof(TwoParameters), " [params: Alpha=1, Zeta=2]", ""),

        // --- rejected declarations -------------------------------------
        (typeof(ReadOnlyProperty), null, "must be a public writable property or a public field"),
        (typeof(NonPublicSetter), null, "must be a public writable property or a public field"),
        (typeof(ReadOnlyField), null, "must be a public writable property or a public field"),
        (typeof(ConstField), null, "must be a public writable property or a public field"),
        (typeof(EmptyParams), null, "parameter yielded no values"),
        (typeof(MissingSource), null, "names no member on"),
        (typeof(NonPublicSource), null, "must name a public member"),
        (typeof(NonEnumerableSource), null, "must yield an IEnumerable of values"),
        (typeof(AllValuesUnsupportedType), null, "requires a bool, an enum, or a Nullable of either"),
        (typeof(ThrowingSource), null, "source exploded"),
        (typeof(ThrowingSetter), null, "setter exploded"),
    ];

    /// <summary>
    /// Injection only ever assigns the first value, so the full value set a
    /// member expands to is asserted separately — otherwise
    /// <c>[ParamsAllValues]</c> on a bool would look correct while silently
    /// yielding only <c>false</c>.
    /// </summary>
    private static List<(Type Probe, string Member, string[] Expected)> ValueSetCases() =>
    [
        (typeof(AllValuesBool), nameof(AllValuesBool.Flag), ["False", "True"]),
        (typeof(AllValuesEnum), nameof(AllValuesEnum.Kind), ["Fast", "Slow", "Balanced"]),
        (typeof(AllValuesNullableBool), nameof(AllValuesNullableBool.Maybe), ["<null>", "False", "True"]),
        (typeof(LiteralParams), nameof(LiteralParams.Size), ["100", "400", "1600"]),
        (typeof(SourceStaticProperty), nameof(SourceStaticProperty.N), ["7", "8"]),
    ];

    private static void CheckInjection(Type probe, string? expectedSuffix, string expectedFailure, List<string> failures)
    {
        var recorded = new List<string>();
        string? suffix;
        try
        {
            suffix = InjectParameters(probe, Activator.CreateInstance(probe)!, recorded);
        }
        catch (Exception ex)
        {
            failures.Add($"{probe.Name}: injection threw instead of recording a failure: {ex.GetType().Name}: {ex.Message}");
            return;
        }

        if (expectedSuffix is null)
        {
            if (suffix is not null)
            {
                failures.Add($"{probe.Name}: expected injection to fail, but it returned \"{suffix}\".");
                return;
            }
            if (recorded.Count != 1)
            {
                failures.Add($"{probe.Name}: expected exactly 1 recorded failure, got {recorded.Count}.");
                return;
            }
            if (!recorded[0].Contains(expectedFailure, StringComparison.Ordinal))
                failures.Add($"{probe.Name}: failure did not mention \"{expectedFailure}\" — got \"{recorded[0]}\".");
            return;
        }

        if (recorded.Count != 0)
        {
            failures.Add($"{probe.Name}: expected no failures, got {recorded.Count}: {string.Join("; ", recorded)}");
            return;
        }
        if (!string.Equals(suffix, expectedSuffix, StringComparison.Ordinal))
            failures.Add($"{probe.Name}: expected suffix \"{expectedSuffix}\", got \"{suffix}\".");
    }

    private static void CheckValueSet(Type probe, string memberName, string[] expected, List<string> failures)
    {
        var member = probe.GetMember(memberName, AllMembers)[0];
        List<string> actual;
        try
        {
            actual = ValuesFor(member, probe, Activator.CreateInstance(probe)!)
                .Select(v => v is null ? "<null>" : Convert.ToString(v, CultureInfo.InvariantCulture)!)
                .ToList();
        }
        catch (Exception ex)
        {
            failures.Add($"{probe.Name}.{memberName}: value set threw: {ex.GetType().Name}: {ex.Message}");
            return;
        }

        if (!actual.SequenceEqual(expected, StringComparer.Ordinal))
        {
            failures.Add($"{probe.Name}.{memberName}: expected value set [{string.Join(", ", expected)}], " +
                $"got [{string.Join(", ", actual)}]");
        }
    }

    /// <summary>
    /// The probes must stay invisible to the assembly sweep — if one ever grew a
    /// <c>[Benchmark]</c> method it would be run as a real benchmark and its
    /// deliberate malformation would fail the gate it exists to test.
    /// </summary>
    private static void CheckProbesAreNotDiscoveredAsBenchmarks(List<string> failures)
    {
        foreach (var (probe, _, _) in InjectionCases())
        {
            if (BenchmarkMethodsOf(probe).Count > 0)
                failures.Add($"{probe.Name}: self-test probe declares a [Benchmark] method; it would be run as a real benchmark.");
        }
    }

    // -----------------------------------------------------------------
    // Probe classes. Deliberately malformed where the case name says so.
    // No [Benchmark] methods anywhere, so the assembly sweep skips them.
    // -----------------------------------------------------------------

    private enum ProbeMode { Fast, Slow, Balanced }

    private sealed class NoParameters;

    private sealed class LiteralParams
    {
        [Params(100, 400, 1600)]
        public int Size { get; set; }
    }

    private sealed class PublicField
    {
        // Seeded to a value no case injects, so the asserted suffix proves the
        // field really was written rather than read back at its default.
        [Params(5, 6)]
        public int Size = -1;
    }

    private sealed class AllValuesBool
    {
        [ParamsAllValues]
        public bool Flag { get; set; }
    }

    private sealed class AllValuesEnum
    {
        [ParamsAllValues]
        public ProbeMode Kind { get; set; }
    }

    private sealed class AllValuesNullableBool
    {
        [ParamsAllValues]
        public bool? Maybe { get; set; }
    }

    private sealed class SourceStaticProperty
    {
        [ParamsSource(nameof(Values))]
        public int N { get; set; }

        public static IEnumerable<int> Values => [7, 8];
    }

    private sealed class SourceInstanceMethod
    {
        [ParamsSource(nameof(Values))]
        public string S { get; set; } = "";

        public IEnumerable<string> Values() => ["a", "b"];
    }

    private sealed class SourceStaticField
    {
        [ParamsSource(nameof(Values))]
        public int N { get; set; }

        public static readonly int[] Values = [11, 12];
    }

    private sealed class TwoParameters
    {
        [Params(2)]
        public int Zeta { get; set; }

        [Params(1)]
        public int Alpha { get; set; }
    }

    private sealed class ReadOnlyProperty
    {
        [Params(1)]
        public int Size { get; }
    }

    private sealed class NonPublicSetter
    {
        [Params(1)]
        public int Size { get; internal set; }
    }

    private sealed class ReadOnlyField
    {
        [Params(1)]
        public readonly int Size = 1;
    }

    private sealed class ConstField
    {
        [Params(1)]
        public const int Size = 1;
    }

    private sealed class EmptyParams
    {
        [Params]
        public int Size { get; set; }
    }

    private sealed class MissingSource
    {
        [ParamsSource("NoSuchMember")]
        public int N { get; set; }
    }

    private sealed class NonPublicSource
    {
        [ParamsSource(nameof(Values))]
        public int N { get; set; }

        private static IEnumerable<int> Values => [1];
    }

    private sealed class NonEnumerableSource
    {
        [ParamsSource(nameof(Value))]
        public int N { get; set; }

        public static int Value => 3;
    }

    private sealed class AllValuesUnsupportedType
    {
        [ParamsAllValues]
        public int Size { get; set; }
    }

    private sealed class ThrowingSource
    {
        [ParamsSource(nameof(Values))]
        public int N { get; set; }

        public static IEnumerable<int> Values => throw new InvalidOperationException("source exploded");
    }

    private sealed class ThrowingSetter
    {
        [Params(1)]
        public int Size
        {
            get => 0;
            set => throw new InvalidOperationException("setter exploded");
        }
    }
}
