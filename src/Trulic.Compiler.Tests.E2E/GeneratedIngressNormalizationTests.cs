using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Every public member a Trulic emitter generates normalizes a
/// <c>DateTimeOffset</c> input to UTC (the ADR "Host instants must carry their
/// own offset"). A <c>shape</c> constructor is public, so a host reaches the
/// domain without passing a boundary parser — normalization at every ingress is
/// what makes "a stored instant sits at offset zero" a real invariant rather
/// than a convention the parser alone upholds.
///
/// <para>The rule is stated over what the emitters PRODUCE, never as a list of
/// sites, and this file keeps it that way in the two halves the claim needs.
/// <b>Completeness</b> is derived from the shipped corpus, the same axis
/// <c>GeneratedIngressTests</c> uses in the analyzer suite: whatever
/// <c>examples/</c>, <c>stdlib/</c> and the codegen snapshot modules make the
/// emitters produce is what must normalize, so a new emitter enters this gate as
/// soon as the corpus exercises it and with no edit here.
/// <b>Correctness</b> is executed on a fixture that names every construct once,
/// because an IL property can say a call is present and not that the value comes
/// back at offset zero.</para>
///
/// <para>WHAT THIS DOES NOT CLAIM. Normalization cannot repair a
/// <c>Kind.Unspecified</c> host <c>System.DateTime</c>: that value is already
/// the wrong instant before any generated code runs, and the analyzer in the
/// generator package refuses the conversion where it happens. And an instant
/// reached through a TYPE PARAMETER — <c>Batch&lt;Instant&gt;</c> over
/// <c>shape Batch&lt;T&gt; { Items: List&lt;T&gt; }</c> — is not normalized,
/// because the generic definition cannot name <c>ToUniversalTime</c> on a
/// <c>T</c>. That gap is pinned by
/// <see cref="AnInstantBehindATypeParameter_IsNotNormalized"/> so it stays a
/// stated boundary rather than an assumed one.</para>
/// </summary>
public class GeneratedIngressNormalizationTests
{
    /// <summary>The offset a host may legitimately hand in. Every assertion
    /// below reads the same instant back at offset zero.</summary>
    private static readonly DateTimeOffset PlusTwo =
        new(2026, 6, 11, 11, 30, 0, TimeSpan.FromHours(2));

    private static readonly DateTimeOffset Utc =
        new(2026, 6, 11, 9, 30, 0, TimeSpan.Zero);

    // -------------------------------------------------------------------------
    // Completeness: derived from the shipped corpus.
    // -------------------------------------------------------------------------

    public static TheoryData<string, string[]> Corpus()
    {
        var root = GoldenFile.RepoRoot();
        var data = new TheoryData<string, string[]>();

        foreach (var file in Modules(Path.Combine(
            root, "src", "Trulic.Compiler.Tests", "CodeGen", "Snapshots")))
        {
            data.Add("snapshot:" + Path.GetFileNameWithoutExtension(file), [file]);
        }

        // The examples and the stdlib are each ONE compilation: the canonical
        // adopter command verifies a whole directory, and one stdlib module
        // imports another for its fixed-length return aliases.
        data.Add("examples (group)", Modules(Path.Combine(root, "examples")));
        data.Add("stdlib (group)", Modules(Path.Combine(root, "stdlib")));

        return data;

        static string[] Modules(string directory) =>
            [.. Directory.GetFiles(directory, "*.trulic").OrderBy(p => p, StringComparer.Ordinal)];
    }

    /// <summary>
    /// For every public member the corpus makes an emitter produce that takes a
    /// <c>DateTimeOffset</c> DIRECTLY, <c>DateTimeOffset.ToUniversalTime</c> is
    /// reachable from its IL — directly, or through a member it delegates to
    /// inside the same emitted assembly. The transitive reading is what lets a
    /// union variant factory and an alias conversion satisfy the rule by handing
    /// the value to a record whose own property normalizes it, instead of each
    /// forwarder repeating the call.
    /// </summary>
    [Theory]
    [MemberData(nameof(Corpus))]
    public void EveryGeneratedInstantIngress_NormalizesToUtc(string label, string[] modulePaths)
    {
        var assembly = CompileCorpus(modulePaths);
        var offenders = Ingresses(assembly)
            .Where(ingress => !NormalizesTransitively(ingress.Member, assembly))
            .Select(ingress => ingress.Description)
            .OrderBy(d => d, StringComparer.Ordinal)
            .ToList();

        Assert.True(offenders.Count == 0,
            $"{label}: these generated ingresses never normalize their instant, so a "
            + "host value reaches the domain at whatever offset it arrived with:\n  "
            + string.Join("\n  ", offenders));
    }

    /// <summary>
    /// Keeps the gate above honest: it is an "every" assertion, so an empty
    /// ingress set would pass it while proving nothing. The shapes are read off
    /// Roslyn's own member kinds rather than named per construct, so a host value
    /// reaching generated code as a constructor argument, as a method argument,
    /// or through a record property each has to be present in the corpus.
    /// </summary>
    [Fact]
    public void TheCorpus_ProducesEveryIngressShape()
    {
        var shapes = Corpus()
            .SelectMany(row => Ingresses(CompileCorpus((string[])row[1])))
            .Select(ingress => ingress.Shape)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(
            ["constructor parameter", "method parameter", "property"],
            shapes.OrderBy(s => s, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// <c>Moment</c> is the one ingress no author writes a field for — it exists
    /// only because a declaration asked for the capability — so it is the
    /// ingress most likely to leave the corpus unnoticed.
    /// </summary>
    [Fact]
    public void TheCorpus_ProducesAMomentCapabilityIngress()
    {
        var moments = Corpus()
            .SelectMany(row => Ingresses(CompileCorpus((string[])row[1])))
            .Where(ingress => ingress.Description.Contains("(moment)", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(moments);
    }

    // -------------------------------------------------------------------------
    // Correctness: executed, one cell per construct.
    // -------------------------------------------------------------------------

    private const string Fixture = """
        module Test.Ingress

        type Stamp: Instant

        shape Stamped {
          Label: String
          At: Instant
          Maybe: Option<Instant>
          Many: List<Instant>
          Keyed: Map<String, Instant>
        }

        entity Booking {
          Id: Uuid
          At: Instant
        }

        union Status {
          Draft
          Ready(At: Instant)
        }

        pure Echo(at: Instant): Instant
          verify "echo" { ("2026-06-11T09:30:00Z") == "2026-06-11T09:30:00Z" }
        {
          return at;
        }

        contextual Now(): Instant
          using [Moment]
          verify "now" { (moment: "2026-06-11T09:30:00Z") == "2026-06-11T09:30:00Z" }
        {
          return Moment;
        }

        entity Job {
          Id: Uuid
          State: JobState
          At: Instant

          example Started {
            Id: "00000000-0000-0000-0000-000000000001"
            State: JobState.Running
            At: "2026-06-11T09:30:00Z"
          }

          transitions on State {
            Finish(at: Instant) {
              Running => Done
                with { At: at }
            }

            verify "finishing stamps the instant" {
              Finish(Job.Started, "2026-06-11T09:30:00Z") is { State: JobState.Done }
            }
          }
        }

        union JobState {
          Running
          Done
        }
        """;

    private static readonly Assembly Compiled = CompileSources([("fixture.trulic", Fixture)]);

    [Fact]
    public void ShapeConstructor_NormalizesEveryInstantItStores()
    {
        var stamped = Construct("Stamped", "x", PlusTwo,
            Option.Some(PlusTwo), TrulicList.Of(PlusTwo), TrulicMap.Of(("k", PlusTwo)));

        AssertNormalized(Member<DateTimeOffset>(stamped, "At"));
        AssertNormalized(Member<Option<DateTimeOffset>>(stamped, "Maybe").Value);
        AssertNormalized(Member<TrulicList<DateTimeOffset>>(stamped, "Many").Single());
        AssertNormalized(Member<TrulicMap<string, DateTimeOffset>>(stamped, "Keyed").Single().Value);
    }

    /// <summary>
    /// A <c>with</c> expression and an object initializer assign the property
    /// directly, bypassing the constructor. An <c>init</c> auto-property would
    /// normalize the first path and not the other two, which is why the emitted
    /// property carries an explicit backing field.
    /// </summary>
    [Fact]
    public void RecordProperty_NormalizesOnWithAndOnObjectInitializer()
    {
        var stamped = Construct("Stamped", "x", Utc,
            Option.None<DateTimeOffset>(), TrulicList.Empty<DateTimeOffset>(),
            TrulicMap.Empty<string, DateTimeOffset>());

        var property = stamped.GetType().GetProperty("At")!;
        var clone = stamped.GetType().GetMethod("<Clone>$")!.Invoke(stamped, null)!;
        property.SetValue(clone, PlusTwo);

        AssertNormalized((DateTimeOffset)property.GetValue(clone)!);
    }

    [Fact]
    public void EntityConstructor_NormalizesItsInstant()
    {
        var booking = Construct("Booking", Guid.Empty, PlusTwo);
        AssertNormalized(Member<DateTimeOffset>(booking, "At"));
    }

    [Fact]
    public void UnionVariantFactory_NormalizesItsPayload()
    {
        var status = Compiled.GetType("Test.Ingress.Status")!
            .GetMethod("Ready", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [PlusTwo])!;

        AssertNormalized(Member<DateTimeOffset>(status, "At"));
    }

    [Fact]
    public void AliasConversion_NormalizesItsValue()
    {
        var stamp = Compiled.GetType("Test.Ingress.Stamp")!;
        var created = stamp.GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [PlusTwo])!;
        var converted = stamp
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "op_Implicit" && m.ReturnType == stamp)
            .Invoke(null, [PlusTwo])!;

        AssertNormalized(Member<DateTimeOffset>(created, "Value"));
        AssertNormalized(Member<DateTimeOffset>(converted, "Value"));
    }

    [Fact]
    public void FunctionParameter_NormalizesBeforeTheBodyReadsIt()
    {
        var actual = (DateTimeOffset)Compiled
            .GetType("Test.Ingress.IngressFunctions")!
            .GetMethod("Echo", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [PlusTwo])!;

        AssertNormalized(actual);
    }

    [Fact]
    public void CapabilityParameter_NormalizesTheSuppliedMoment()
    {
        var actual = (DateTimeOffset)Compiled
            .GetType("Test.Ingress.IngressFunctions")!
            .GetMethod("Now", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [PlusTwo])!;

        AssertNormalized(actual);
    }

    [Fact]
    public void TransitionEntryParameter_NormalizesBeforeTheUpdateStoresIt()
    {
        var jobState = Compiled.GetType("Test.Ingress.JobState")!;
        var running = jobState.GetField("Running", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null);
        var job = Construct("Job", Guid.Empty, running, Utc);

        var result = Compiled.GetType("Test.Ingress.JobTransitions")!
            .GetMethod("Finish", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [job, PlusTwo])!;

        var value = result.GetType().GetProperty("Value")!.GetValue(result)!;
        AssertNormalized(Member<DateTimeOffset>(value, "At"));
    }

    /// <summary>
    /// The stated gap. A generic definition cannot name <c>ToUniversalTime</c>
    /// on a <c>T</c>, so an instant that reaches storage only through a type
    /// argument keeps the offset it arrived with. Pinned so the boundary is a
    /// decision with evidence; §3.1 says the same thing in prose.
    /// </summary>
    [Fact]
    public void AnInstantBehindATypeParameter_IsNotNormalized()
    {
        var assembly = CompileSources([("generic.trulic", """
            module Test.Generic

            shape Box<T> {
              Item: T
            }
            """)]);

        var box = assembly.GetType("Test.Generic.Box`1")!
            .MakeGenericType(typeof(DateTimeOffset));
        var value = Activator.CreateInstance(box, PlusTwo)!;

        Assert.Equal(TimeSpan.FromHours(2), Member<DateTimeOffset>(value, "Item").Offset);
    }

    // -------------------------------------------------------------------------
    // Harness
    // -------------------------------------------------------------------------

    private sealed record Ingress(MethodBase Member, string Shape, string Description);

    /// <summary>
    /// Every public member of an emitted assembly that takes a
    /// <c>DateTimeOffset</c> directly. A property is read through its
    /// <c>init</c> accessor, which is the member a <c>with</c> expression and an
    /// object initializer actually call.
    /// </summary>
    private static List<Ingress> Ingresses(Assembly assembly)
    {
        var found = new List<Ingress>();
        foreach (var type in assembly.GetTypes())
        {
            if (!type.IsPublic && !type.IsNestedPublic) continue;

            foreach (var property in type.GetProperties(
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (property.PropertyType != typeof(DateTimeOffset)) continue;
                if (property.SetMethod is not { } setter) continue;
                found.Add(new Ingress(
                    setter, "property", $"{type.Name}.{property.Name} (init)"));
            }

            foreach (var method in type.GetMembers(
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static
                | BindingFlags.DeclaredOnly).OfType<MethodBase>())
            {
                if (method.IsSpecialName && method.Name.StartsWith("set_", StringComparison.Ordinal))
                    continue;
                var instants = method.GetParameters()
                    .Where(p => p.RefKind() != "out" && p.ParameterType == typeof(DateTimeOffset))
                    .ToList();
                if (instants.Count == 0) continue;

                found.Add(new Ingress(
                    method,
                    method.IsConstructor ? "constructor parameter" : "method parameter",
                    $"{type.Name}.{method.Name}"
                    + $"({string.Join(", ", instants.Select(p => p.Name))})"));
            }
        }
        return found;
    }

    /// <summary>
    /// Whether <c>DateTimeOffset.ToUniversalTime</c> is reachable from
    /// <paramref name="member"/> through calls into the emitted assembly. The
    /// walk stays inside that assembly, so it follows a factory into the record
    /// it constructs and a lambda into its own body, and stops at the framework.
    /// </summary>
    private static bool NormalizesTransitively(MethodBase member, Assembly assembly)
    {
        var seen = new HashSet<MethodBase>();
        var queue = new Queue<MethodBase>();
        queue.Enqueue(member);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!seen.Add(current)) continue;

            foreach (var callee in IlProbe.Callees(current))
            {
                if (callee.DeclaringType == typeof(DateTimeOffset)
                    && callee.Name == "ToUniversalTime")
                {
                    return true;
                }
                if (callee.DeclaringType?.Assembly == assembly)
                    queue.Enqueue(callee);
            }
        }
        return false;
    }

    private static object Construct(string typeName, params object?[] arguments)
    {
        var type = Compiled.GetType("Test.Ingress." + typeName)
            ?? throw new InvalidOperationException($"{typeName} not emitted");
        return Activator.CreateInstance(type, arguments)!;
    }

    private static T Member<T>(object value, string name) =>
        (T)value.GetType().GetProperty(name)!.GetValue(value)!;

    /// <summary>
    /// Asserts the normalization, not merely the instant.
    /// <c>DateTimeOffset.Equals</c> compares UTC instants, so
    /// <c>Assert.Equal(Utc, plusTwo)</c> holds whether or not anything
    /// normalized — measured: five cells here could not fail until the offset
    /// itself was asserted. The offset is the observable the rule moves.
    /// </summary>
    private static void AssertNormalized(DateTimeOffset actual)
    {
        Assert.Equal(TimeSpan.Zero, actual.Offset);
        Assert.Equal(Utc, actual);
    }

    /// <summary>
    /// An <c>extern</c> module emits UNIMPLEMENTED partial methods; the host
    /// <c>.cs</c> named by its <c>impl "…"</c> clause supplies the bodies
    /// (ADR-0005), and without them the corpus row would not compile at all.
    /// Each impl is read from the module's OWN directory through that clause,
    /// so a stdlib module that gains or renames one is followed rather than
    /// listed here.
    /// </summary>
    private static Assembly CompileCorpus(string[] modulePaths)
    {
        var sources = modulePaths
            .Select(p => (Name: Path.GetFileName(p), Source: File.ReadAllText(p)))
            .ToList();

        var impls = new List<string>();
        foreach (var path in modulePaths)
        {
            var directory = Path.GetDirectoryName(path)!;
            foreach (var impl in TrulicParser.Parse(File.ReadAllText(path)).ImplPaths)
            {
                var implPath = Path.Combine(directory, impl);
                if (File.Exists(implPath)) impls.Add(File.ReadAllText(implPath));
            }
        }

        return CompileSources(sources, impls);
    }

    private static Assembly CompileSources(
        IReadOnlyList<(string Name, string Source)> sources,
        IReadOnlyList<string>? hostImplementations = null)
    {
        var modules = sources.Select(s => TrulicParser.Parse(s.Source)).ToList();
        var analysis = SemanticAnalyzer.Analyze(modules);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0,
            "corpus module failed analysis:\n"
            + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = analysis.Modules.SelectMany(m => CSharpEmitter.Emit(m, analysis.Modules)).ToList();
        var trees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();
        foreach (var impl in hostImplementations ?? [])
            trees.Add(CSharpSyntaxTree.ParseText(impl));

        var compilation = CSharpCompilation.Create(
            "Ingress_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        var result = CompilationCache.Emit(compilation, pe);
        Assert.True(result.Success,
            "emitted C# failed to compile:\n"
            + string.Join("\n", result.Diagnostics
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => $"  {d.Location}: {d.GetMessage()}")));
        return Assembly.Load(pe.ToArray());
    }
}

internal static class ParameterInfoExtensions
{
    public static string RefKind(this ParameterInfo parameter) =>
        parameter.IsOut ? "out" : parameter.ParameterType.IsByRef ? "ref" : "in";
}
