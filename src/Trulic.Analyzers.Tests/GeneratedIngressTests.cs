using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;

namespace Trulic.Analyzers.Tests;

/// <summary>
/// The site set is derived, never listed. A gate that needs manual extension to
/// see a new case is the next bug (AGENTS.md, "a convergence gate must DERIVE
/// its axis"): a gate that reflects only over its own fixture module, which
/// declares no <c>transitions</c>, leaves every ingress
/// <c>TransitionEmitter</c> produces outside the gate.
/// <para>
/// The axis is the shipped corpus — <c>examples/</c>, <c>stdlib/</c> and the
/// codegen snapshot modules. Whatever those make the emitters produce is what
/// the analyzer must be able to see. A new emitter, or a new construct on an
/// existing one, enters this gate as soon as the corpus exercises it, with no
/// edit here.
/// </para>
/// <para>
/// What this gate cannot do: attribute an ingress back to the emitter that
/// produced it. It therefore proves that every ingress the corpus produces is
/// visible, not that every emitter still produces one — a single emitter losing
/// its ingress while others keep theirs would not fail it. The corpus's own
/// drift gates keep the corpus representative, and
/// <see cref="HostInstantConversionAnalyzerTests"/> pins each emitter family
/// with an explicit fire test.
/// </para>
/// </summary>
public class GeneratedIngressTests
{
    /// <summary>
    /// The corpus, mirroring <c>CodegenPathParityTests.ValidCorpus</c>: the
    /// examples and the stdlib as one multi-module compilation each (the
    /// canonical adopter command verifies a whole directory, and one stdlib
    /// module imports another), each snapshot module on its own, plus this
    /// suite's own fixture.
    /// </summary>
    public static TheoryData<string, string[]> Corpus()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "corpus");
        var data = new TheoryData<string, string[]> { { "fixture", [] } };

        foreach (var group in new[] { "examples", "stdlib" })
        {
            var modules = Modules(Path.Combine(root, group));
            if (modules.Length > 0)
                data.Add($"{group} (group)", modules);
        }

        foreach (var module in Modules(Path.Combine(root, "snapshots")))
            data.Add($"snapshots:{Path.GetFileNameWithoutExtension(module)}", [module]);

        return data;

        static string[] Modules(string directory) => Directory.Exists(directory)
            ? [.. Directory.GetFiles(directory, "*.trulic", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.Ordinal)]
            : [];
    }

    [Theory]
    [MemberData(nameof(Corpus))]
    public void EveryGeneratedInstantIngress_IsSeenAsGenerated(string label, string[] modulePaths)
    {
        var ingresses = Ingresses(modulePaths);

        Assert.All(ingresses, ingress => Assert.True(
            GeneratedCallSite.IsGenerated(ingress.Symbol),
            $"{label}: the analyzer does not see '{ingress.Description}' as generated, "
                + "so the rule is blind to it"));
    }

    /// <summary>
    /// Keeps the gate above honest. It is an "every" assertion, so an empty
    /// ingress set would pass it while proving nothing. The shapes are read off
    /// Roslyn's own symbol kinds rather than named per construct, so this stays
    /// derived too: a host value reaches generated code as a constructor
    /// argument, as a method argument, or through a record property.
    /// </summary>
    [Fact]
    public void TheCorpus_ProducesEveryIngressShape()
    {
        var shapes = Corpus()
            .SelectMany(row => Ingresses((string[])row[1]))
            .Select(ingress => ingress.Shape)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(
            ["constructor parameter", "method parameter", "record property"],
            shapes.OrderBy(s => s, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// The corpus must keep exercising the capability path. <c>Moment</c> is the
    /// one ingress a host never writes a field for — it appears only because a
    /// declaration asked for the capability — so it is the ingress most likely
    /// to vanish from the corpus unnoticed.
    /// </summary>
    [Fact]
    public void TheCorpus_ProducesAMomentCapabilityIngress()
    {
        var moments = Corpus()
            .SelectMany(row => Ingresses((string[])row[1]))
            .Where(ingress => ingress.Symbol.Name == "moment")
            .ToList();

        Assert.NotEmpty(moments);
        Assert.All(moments, ingress => Assert.True(GeneratedCallSite.IsGenerated(ingress.Symbol)));
    }

    private static readonly ConcurrentDictionary<string, List<(ISymbol Symbol, string Shape, string Description)>> CachedIngresses = new(StringComparer.Ordinal);

    private static List<(ISymbol Symbol, string Shape, string Description)> Ingresses(string[] modulePaths) =>
        CachedIngresses.GetOrAdd(string.Join("\0", modulePaths), _ => ComputeIngresses(modulePaths));

    private static List<(ISymbol Symbol, string Shape, string Description)> ComputeIngresses(string[] modulePaths)
    {
        var compilation = modulePaths.Length == 0
            ? HostCompilation.GeneratedDomain()
            : HostCompilation.GeneratedFrom(modulePaths);

        var dateTimeOffset = compilation.GetTypeByMetadataName("System.DateTimeOffset");
        Assert.NotNull(dateTimeOffset);

        var found = new List<(ISymbol, string, string)>();
        Visit(compilation.Assembly.GlobalNamespace);
        return found;

        void Visit(INamespaceOrTypeSymbol scope)
        {
            foreach (var member in scope.GetMembers())
            {
                if (member is INamespaceOrTypeSymbol nested)
                    Visit(nested);

                if (member.DeclaredAccessibility != Accessibility.Public)
                    continue;

                // An accessor is reached through its property, never called with
                // an argument list, so its synthesized `value` parameter is not
                // an ingress of its own — the property below is the ingress.
                if (member is IMethodSymbol method && !IsAccessor(method))
                {
                    var shape = method.MethodKind == MethodKind.Constructor
                        ? "constructor parameter"
                        : "method parameter";

                    foreach (var parameter in method.Parameters)
                    {
                        // An `out` parameter carries a value out of generated
                        // code, so no host value is converted into it.
                        // Deconstruct is the only such member the emitters
                        // produce.
                        if (parameter.RefKind == RefKind.Out
                            || !SymbolEqualityComparer.Default.Equals(parameter.Type, dateTimeOffset))
                        {
                            continue;
                        }

                        found.Add((parameter, shape, $"{method.ToDisplayString()} parameter '{parameter.Name}'"));
                    }
                }

                if (member is IPropertySymbol property
                    && property.SetMethod is not null
                    && SymbolEqualityComparer.Default.Equals(property.Type, dateTimeOffset))
                {
                    found.Add((property, "record property", property.ToDisplayString()));
                }
            }
        }

        static bool IsAccessor(IMethodSymbol method) => method.MethodKind
            is MethodKind.PropertyGet
            or MethodKind.PropertySet
            or MethodKind.EventAdd
            or MethodKind.EventRemove;
    }
}
