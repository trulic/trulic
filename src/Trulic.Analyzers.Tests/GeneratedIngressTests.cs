using Microsoft.CodeAnalysis;

namespace Trulic.Analyzers.Tests;

/// <summary>
/// The site set is derived, never listed. A hand-written list of emitters is the
/// next bug: the rule would stop seeing a construct on the day an emitter grows
/// one, and nothing would fail (AGENTS.md, "a convergence gate must DERIVE its
/// axis"). So this suite reads every public member that takes a
/// <c>System.DateTimeOffset</c> straight out of the generated assembly and holds
/// the analyzer's positive determination to that set.
/// <para>
/// The fire tests prove the reporting path for the two operation shapes a value
/// can arrive through — an argument and an assignment. This suite proves the
/// other half: that every ingress the emitters produce is one the analyzer
/// recognises as generated.
/// </para>
/// </summary>
public class GeneratedIngressTests
{
    [Fact]
    public void EveryGeneratedInstantIngress_IsSeenAsGenerated()
    {
        var ingresses = Ingresses();

        Assert.NotEmpty(ingresses);
        Assert.All(ingresses, ingress => Assert.True(
            GeneratedCallSite.IsGenerated(ingress.Symbol),
            $"the analyzer does not see '{ingress.Description}' as generated, so the rule is blind to it"));
    }

    /// <summary>
    /// Keeps the gate above honest. It is an "every" assertion, so an empty or
    /// shrunken ingress set would pass it while proving nothing. Each construct
    /// the fixture declares must still contribute an ingress.
    /// </summary>
    [Theory]
    [InlineData("Host.Domain.Booking")]                    // ShapeEmitter
    [InlineData("Host.Domain.Reservation")]                // EntityEmitter
    [InlineData("Host.Domain.Event")]                      // UnionEmitter, variant factory
    [InlineData("Host.Domain.Event.Variants.Created")]     // UnionEmitter, variant record
    [InlineData("Host.Domain.Deadline")]                   // TypeEmitter, alias
    [InlineData("Host.Domain.DomainFunctions")]            // function parameters and the Moment capability
    public void EveryDeclaringConstruct_ContributesAnIngress(string owner)
    {
        var owners = Ingresses().Select(i => i.Owner).ToHashSet(StringComparer.Ordinal);

        Assert.Contains(owner, owners);
    }

    private static List<(ISymbol Symbol, string Owner, string Description)> Ingresses()
    {
        var compilation = HostCompilation.GeneratedDomain();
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

                var owner = member.ContainingType?.ToDisplayString() ?? "";

                // An `out` parameter carries a value out of generated code, so no
                // host value is converted into it. Deconstruct is the only such
                // member the emitters produce.
                //
                // An accessor is reached through its property, never called with
                // an argument list, so its synthesized `value` parameter is not
                // an ingress of its own — the property below is the ingress.
                if (member is IMethodSymbol method && !IsAccessor(method))
                {
                    foreach (var parameter in method.Parameters)
                    {
                        if (parameter.RefKind == RefKind.Out
                            || !SymbolEqualityComparer.Default.Equals(parameter.Type, dateTimeOffset))
                        {
                            continue;
                        }

                        found.Add((parameter, owner, $"{method.ToDisplayString()} parameter '{parameter.Name}'"));
                    }
                }

                if (member is IPropertySymbol property
                    && property.SetMethod is not null
                    && SymbolEqualityComparer.Default.Equals(property.Type, dateTimeOffset))
                {
                    found.Add((property, owner, property.ToDisplayString()));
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
