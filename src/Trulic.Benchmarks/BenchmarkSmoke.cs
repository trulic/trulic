using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using BenchmarkDotNet.Attributes;

namespace Trulic.Benchmarks;

/// <summary>
/// In-process smoke runner for every benchmark class in this assembly.
/// Discovers each class containing <c>[Benchmark]</c> methods via reflection
/// and drives <c>[GlobalSetup]</c>, every <c>[Benchmark]</c> method once (with
/// its matching <c>[IterationSetup]</c>/<c>[IterationCleanup]</c>), and
/// <c>[GlobalCleanup]</c>, returning a non-zero exit code if anything throws.
///
/// <para>BenchmarkDotNet catches benchmark exceptions and still exits 0, so a
/// <c>--job Dry</c> run can't gate "the benchmark actually executes". This can:
/// CI invokes <c>Trulic.Benchmarks --smoke</c> so a broken benchmark (e.g.
/// setup reading a path never written to disk, the bug a review caught) fails
/// the build. Discovery is reflection-driven, so new benchmark classes and
/// methods are gated automatically without touching this file. Kept out of the
/// test projects on purpose — referencing the benchmark assembly from a test
/// project would drag its harness code into the coverage denominator.</para>
///
/// <para>Fidelity note: BenchmarkDotNet runs each benchmark case in its own
/// process with a fresh instance; the smoke runner uses one instance per class
/// and runs untargeted <c>[GlobalSetup]</c>/<c>[GlobalCleanup]</c> once around
/// all of that class's benchmarks. That is enough to prove "it executes", which
/// is all this gate asserts.</para>
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Dev/CI smoke harness, exercised via `Trulic.Benchmarks --smoke` in CI, not by unit tests.")]
internal static partial class BenchmarkSmoke
{
    /// <summary>
    /// Discovery casts the widest possible net (non-public members included) so
    /// that declarations BenchmarkDotNet would reject are reported as failures
    /// instead of being silently invisible to the gate.
    /// </summary>
    private const BindingFlags AllMembers =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    public static async Task<int> RunAsync()
    {
        // Benchmarks resolve their corpus (examples/, stdlib/) relative to the
        // working directory; BenchmarkDotNet runs them from the build output,
        // where the csproj copies both. Match that so --smoke behaves the same
        // regardless of the caller's working directory.
        Environment.CurrentDirectory = AppContext.BaseDirectory;

        // The gate's own parameter-injection logic has failure branches no
        // well-formed benchmark reaches. Prove they still behave before trusting
        // the sweep below — a broken gate reports success on a broken benchmark.
        if (await RunSelfTestAsync().ConfigureAwait(false) > 0)
            return 1;

        var benchmarkClasses = typeof(BenchmarkSmoke).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } &&
                        t.GetMethods(AllMembers).Any(m => m.GetCustomAttribute<BenchmarkAttribute>() is not null))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();

        if (benchmarkClasses.Count == 0)
        {
            await Console.Error.WriteLineAsync(
                "Benchmark smoke FAILED: no [Benchmark] classes discovered in the assembly.").ConfigureAwait(false);
            return 1;
        }

        var failures = new List<string>();
        var methodsRun = 0;
        foreach (var benchmarkClass in benchmarkClasses)
            methodsRun += await RunClassAsync(benchmarkClass, failures).ConfigureAwait(false);

        if (failures.Count > 0)
        {
            await Console.Error.WriteLineAsync($"Benchmark smoke FAILED ({failures.Count} failure(s)):").ConfigureAwait(false);
            foreach (var failure in failures)
                await Console.Error.WriteLineAsync($"  {failure}").ConfigureAwait(false);
            return 1;
        }

        await Console.Out.WriteLineAsync(
            $"Benchmark smoke OK: {benchmarkClasses.Count} classes, {methodsRun} [Benchmark] methods ran one iteration each.").ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> RunClassAsync(Type benchmarkClass, List<string> failures)
    {
        // BenchmarkDotNet refuses non-public benchmark classes and non-public
        // attributed methods (InvalidBenchmarkDeclarationException: "... has
        // incorrect access modifiers. Method must be public."). Mirror that
        // validation: without it, a non-public [Benchmark] or hook would be
        // invisible to the public-only discovery below — smoke green, real
        // benchmark run broken.
        var accessibilityErrors = AccessibilityErrorsFor(benchmarkClass);
        if (accessibilityErrors.Count > 0)
        {
            failures.AddRange(accessibilityErrors);
            return 0;
        }

        var benchmarks = BenchmarkMethodsOf(benchmarkClass);

        object instance;
        try
        {
            instance = Activator.CreateInstance(benchmarkClass)!;
        }
        catch (Exception ex)
        {
            failures.Add(Describe(benchmarkClass.Name, "constructor", ex));
            return 0;
        }

        // Parameter members are left at their CLR defaults unless injected,
        // which would silently mis-set-up the benchmark — exactly the bug class
        // this gate exists to catch. Assign one real value per member before
        // [GlobalSetup] runs.
        var injected = InjectParameters(benchmarkClass, instance, failures);
        if (injected is null) return 0;

        var ran = 0;
        try
        {
            // All [GlobalSetup] methods run once per class up front (BDN runs
            // targeted ones per benchmark case; once-up-front is equivalent
            // for proving executability).
            if (!await TryRunHooksAsync(
                instance, HooksOf<GlobalSetupAttribute>(benchmarkClass), "GlobalSetup", failures).ConfigureAwait(false))
            {
                return ran;
            }

            foreach (var benchmark in benchmarks)
            {
                var ok =
                    await TryRunHooksAsync(
                        instance, IterationHooksFor<IterationSetupAttribute>(benchmarkClass, benchmark),
                        "IterationSetup", failures).ConfigureAwait(false)
                    && await TryInvokeAsync(instance, benchmark, failures).ConfigureAwait(false)
                    && await TryRunHooksAsync(
                        instance, IterationHooksFor<IterationCleanupAttribute>(benchmarkClass, benchmark),
                        "IterationCleanup", failures).ConfigureAwait(false);
                if (ok) ran++;
            }
        }
        finally
        {
            await TryRunHooksAsync(
                instance, HooksOf<GlobalCleanupAttribute>(benchmarkClass), "GlobalCleanup", failures).ConfigureAwait(false);
            if (instance is IAsyncDisposable asyncDisposable)
            {
                try
                {
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    failures.Add(Describe(benchmarkClass.Name, "DisposeAsync", ex));
                }
            }
            else if (instance is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch (Exception ex)
                {
                    failures.Add(Describe(benchmarkClass.Name, "Dispose", ex));
                }
            }
        }

        await Console.Out.WriteLineAsync(
            $"  {benchmarkClass.Name}: {ran}/{benchmarks.Count} [Benchmark] methods OK{injected}").ConfigureAwait(false);
        return ran;
    }

    /// <summary>
    /// Assign one value to every parameter member of
    /// <paramref name="benchmarkClass"/> — <c>[Params]</c>,
    /// <c>[ParamsSource]</c>, or <c>[ParamsAllValues]</c> — mirroring what
    /// BenchmarkDotNet does before <c>[GlobalSetup]</c>.
    /// <para>
    /// BenchmarkDotNet runs the cartesian product of all parameter values as
    /// separate cases; the smoke gate only asserts "it executes", so it uses the
    /// first declared value of each member — enough to drive setup and every
    /// benchmark body down a real code path without multiplying the gate's
    /// runtime by the parameter matrix. The chosen values are echoed in the
    /// per-class line so the output never implies the whole matrix ran.
    /// </para>
    /// </summary>
    /// <returns>
    /// A suffix describing the injected values (empty when the class has no
    /// parameters), or <c>null</c> if a parameter could not be resolved — in
    /// which case a failure has been recorded.
    /// </returns>
    private static string? InjectParameters(Type benchmarkClass, object instance, List<string> failures)
    {
        var members = benchmarkClass.GetMembers(AllMembers)
            .Where(IsParameterMember)
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ToList();
        if (members.Count == 0) return "";

        var assigned = new List<string>(members.Count);
        foreach (var member in members)
        {
            // BenchmarkDotNet requires a public, writable property or a public
            // field; anything else fails its declaration validation, so mirror
            // that here rather than reflecting past it.
            if (!IsWritablePublicMember(member))
            {
                failures.Add($"{benchmarkClass.Name}.{member.Name}: parameter member must be " +
                    "a public writable property or a public field — BenchmarkDotNet cannot assign it.");
                return null;
            }

            object? value;
            try
            {
                var values = ValuesFor(member, benchmarkClass, instance).ToList();
                if (values.Count == 0)
                {
                    failures.Add($"{benchmarkClass.Name}.{member.Name}: parameter yielded no values.");
                    return null;
                }
                value = values[0];
            }
            catch (Exception ex)
            {
                failures.Add(Describe(benchmarkClass.Name, $"{member.Name} (parameter)", ex));
                return null;
            }

            try
            {
                switch (member)
                {
                    case PropertyInfo property:
                        property.SetValue(instance, value);
                        break;
                    case FieldInfo field:
                        field.SetValue(instance, value);
                        break;
                }
            }
            catch (Exception ex)
            {
                failures.Add(Describe(benchmarkClass.Name, $"{member.Name} (parameter)", ex));
                return null;
            }

            assigned.Add($"{member.Name}={value}");
        }

        return $" [params: {string.Join(", ", assigned)}]";
    }

    /// <summary>
    /// Every attribute through which BenchmarkDotNet supplies parameter values.
    /// <c>[ParamsAllValues]</c> belongs here as much as the other two: a member
    /// carrying it that the gate did not recognise would silently run at its CLR
    /// default with no <c>[params:]</c> suffix printed — invisible in the output
    /// and never exercised on its other values.
    /// </summary>
    private static bool IsParameterMember(MemberInfo member) =>
        member.GetCustomAttribute<ParamsAttribute>() is not null ||
        member.GetCustomAttribute<ParamsSourceAttribute>() is not null ||
        member.GetCustomAttribute<ParamsAllValuesAttribute>() is not null;

    private static bool IsWritablePublicMember(MemberInfo member) => member switch
    {
        PropertyInfo p => p.SetMethod is { IsPublic: true } && p.GetMethod is { IsPublic: true },
        FieldInfo f => f.IsPublic && !f.IsInitOnly && !f.IsLiteral,
        _ => false,
    };

    private static Type TypeOf(MemberInfo member) => member switch
    {
        PropertyInfo p => p.PropertyType,
        FieldInfo f => f.FieldType,
        _ => throw new InvalidOperationException($"{member.Name} is neither a property nor a field."),
    };

    /// <summary>
    /// The candidate values for a parameter member: the literals on
    /// <c>[Params]</c>; the sequence produced by the member named by
    /// <c>[ParamsSource]</c> (a public property, field, or no-argument method,
    /// static or instance); or, for <c>[ParamsAllValues]</c>, every value the
    /// member's type inhabits.
    /// </summary>
    private static IEnumerable<object?> ValuesFor(MemberInfo member, Type benchmarkClass, object instance)
    {
        if (member.GetCustomAttribute<ParamsAttribute>() is { } literals)
            return literals.Values ?? [];

        if (member.GetCustomAttribute<ParamsAllValuesAttribute>() is not null)
            return AllValuesOf(TypeOf(member), member.Name);

        var sourceName = member.GetCustomAttribute<ParamsSourceAttribute>()!.Name;
        var source = benchmarkClass.GetMember(sourceName, AllMembers).FirstOrDefault()
            ?? throw new InvalidOperationException(
                $"[ParamsSource(\"{sourceName}\")] names no member on {benchmarkClass.Name}.");

        // BenchmarkDotNet requires the source member itself to be public. The
        // gate searches non-public members too — otherwise a non-public source
        // would look like "names no member" — so reject it explicitly here.
        // Without this the gate passes while a real BDN run fails.
        if (!IsPublicSource(source))
        {
            throw new InvalidOperationException(
                $"[ParamsSource(\"{sourceName}\")] must name a public member — BenchmarkDotNet cannot read it.");
        }

        var raw = source switch
        {
            PropertyInfo p => p.GetValue(p.GetMethod!.IsStatic ? null : instance),
            FieldInfo f => f.GetValue(f.IsStatic ? null : instance),
            MethodInfo m => m.Invoke(m.IsStatic ? null : instance, null),
            _ => throw new InvalidOperationException(
                $"[ParamsSource(\"{sourceName}\")] must name a property, field, or method."),
        };

        if (raw is not System.Collections.IEnumerable sequence)
        {
            throw new InvalidOperationException(
                $"[ParamsSource(\"{sourceName}\")] must yield an IEnumerable of values.");
        }

        return sequence.Cast<object?>();
    }

    private static bool IsPublicSource(MemberInfo source) => source switch
    {
        PropertyInfo p => p.GetMethod is { IsPublic: true },
        FieldInfo f => f.IsPublic,
        MethodInfo m => m.IsPublic,
        _ => false,
    };

    /// <summary>
    /// Every value of a <c>[ParamsAllValues]</c> member's type, in the order
    /// BenchmarkDotNet uses: <c>bool</c> is false then true, an enum is its
    /// declared members, and <c>Nullable&lt;T&gt;</c> is null followed by T's
    /// values. Any other type has no enumerable value set and is an error —
    /// BenchmarkDotNet rejects it too.
    /// </summary>
    private static IEnumerable<object?> AllValuesOf(Type type, string memberName)
    {
        if (Nullable.GetUnderlyingType(type) is { } underlying)
            return AllValuesOf(underlying, memberName).Prepend(null);

        if (type == typeof(bool))
            return [false, true];

        if (type.IsEnum)
            return Enum.GetValues(type).Cast<object?>();

        throw new InvalidOperationException(
            $"[ParamsAllValues] on {memberName} requires a bool, an enum, or a Nullable of either; " +
            $"{type.Name} has no enumerable value set.");
    }

    /// <summary>
    /// Declarations BenchmarkDotNet itself would reject with
    /// <c>InvalidBenchmarkDeclarationException</c>: non-public benchmark
    /// classes, and non-public methods carrying a benchmark/hook attribute.
    /// </summary>
    private static List<string> AccessibilityErrorsFor(Type benchmarkClass)
    {
        var errors = new List<string>();
        if (!benchmarkClass.IsVisible)
        {
            errors.Add($"{benchmarkClass.Name}: benchmark class must be public — " +
                "BenchmarkDotNet rejects non-public benchmark classes.");
        }

        foreach (var method in benchmarkClass.GetMethods(AllMembers))
        {
            if (method.IsPublic)
                continue;
            var attribute = BdnAttributeNamesOf(method).FirstOrDefault();
            if (attribute is not null)
            {
                errors.Add($"{benchmarkClass.Name}.{method.Name}: [{attribute}] method must be public — " +
                    "BenchmarkDotNet rejects non-public benchmark/hook methods.");
            }
        }
        return errors;
    }

    private static IEnumerable<string> BdnAttributeNamesOf(MethodInfo method)
    {
        if (method.GetCustomAttribute<BenchmarkAttribute>() is not null) yield return "Benchmark";
        if (method.GetCustomAttribute<GlobalSetupAttribute>() is not null) yield return "GlobalSetup";
        if (method.GetCustomAttribute<GlobalCleanupAttribute>() is not null) yield return "GlobalCleanup";
        if (method.GetCustomAttribute<IterationSetupAttribute>() is not null) yield return "IterationSetup";
        if (method.GetCustomAttribute<IterationCleanupAttribute>() is not null) yield return "IterationCleanup";
    }

    private static List<MethodInfo> BenchmarkMethodsOf(Type benchmarkClass) =>
        benchmarkClass.GetMethods()
            .Where(m => m.GetCustomAttribute<BenchmarkAttribute>() is not null)
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ToList();

    private static List<MethodInfo> HooksOf<TAttribute>(Type benchmarkClass)
        where TAttribute : Attribute =>
        benchmarkClass.GetMethods()
            .Where(m => m.GetCustomAttribute<TAttribute>() is not null)
            .ToList();

    /// <summary>
    /// The iteration hooks BenchmarkDotNet would run for <paramref name="benchmark"/>:
    /// hooks targeting it by name, or the untargeted hooks if none target it.
    /// </summary>
    private static List<MethodInfo> IterationHooksFor<TAttribute>(Type benchmarkClass, MethodInfo benchmark)
        where TAttribute : TargetedAttribute
    {
        var hooks = benchmarkClass.GetMethods()
            .Select(m => (Method: m, Attribute: m.GetCustomAttribute<TAttribute>()))
            .Where(h => h.Attribute is not null)
            .ToList();

        var targeted = hooks
            .Where(h => h.Attribute!.Targets?.Contains(benchmark.Name, StringComparer.Ordinal) == true)
            .Select(h => h.Method)
            .ToList();
        if (targeted.Count > 0)
            return targeted;

        return hooks
            .Where(h => h.Attribute!.Targets is null or { Length: 0 })
            .Select(h => h.Method)
            .ToList();
    }

    private static async Task<bool> TryRunHooksAsync(
        object instance, List<MethodInfo> hooks, string phase, List<string> failures)
    {
        foreach (var hook in hooks)
        {
            if (!await TryInvokeAsync(instance, hook, failures, phase).ConfigureAwait(false))
                return false;
        }
        return true;
    }

    private static async Task<bool> TryInvokeAsync(
        object instance, MethodInfo method, List<string> failures, string? phase = null)
    {
        try
        {
            await AwaitIfAsync(method.Invoke(instance, null)).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            var label = phase is null ? method.Name : $"{phase} {method.Name}";
            failures.Add(Describe(instance.GetType().Name, label, ex));
            return false;
        }
    }

    private static async Task AwaitIfAsync(object? result)
    {
        switch (result)
        {
            case Task task:
                await task.ConfigureAwait(false);
                break;
            case ValueTask valueTask:
                await valueTask.ConfigureAwait(false);
                break;
            default:
                // ValueTask<T> is a distinct generic struct; bridge it via AsTask().
                if (result?.GetType() is { IsGenericType: true } resultType &&
                    resultType.GetGenericTypeDefinition() == typeof(ValueTask<>))
                {
                    await ((Task)resultType.GetMethod(nameof(ValueTask.AsTask))!.Invoke(result, null)!).ConfigureAwait(false);
                }
                break;
        }
    }

    private static string Describe(string className, string member, Exception ex)
    {
        // Method.Invoke wraps benchmark exceptions; report the real cause.
        var cause = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
        return $"{className}.{member}: {cause.GetType().Name}: {cause.Message}";
    }
}
