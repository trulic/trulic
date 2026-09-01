namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A test attribute that is not spelled <c>Fact</c> or <c>Theory</c>.
/// </summary>
/// <remarks>
/// xunit discovers a test by asking a method for an attribute ASSIGNABLE to
/// <see cref="FactAttribute"/>, so a subclass of it is a test attribute and the
/// method that carries one is a test. A population read by matching the name
/// <c>Fact</c>, or by matching a class name ending in <c>Tests</c>, misses the
/// class below — and misses it in silence, because the class still runs.
/// </remarks>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class CustomFactAttribute : FactAttribute;

/// <summary>
/// The test class that separates asking xunit from matching a name.
/// </summary>
/// <remarks>
/// The committed half of <see cref="GateProvenanceAudit.TestClasses"/>. Every
/// other test class in this assembly is named <c>…Tests</c> and carries
/// <c>[Fact]</c> or <c>[Theory]</c> written out, so a derivation narrowed to
/// either spelling finds all of them and every assertion in
/// <see cref="GateProvenanceAuditTests"/> stays green. This class is the one
/// input that tells the two readings apart, and
/// <see cref="GateProvenanceAuditTests.TheDerivation_AsksXunitRatherThanMatchingAName"/>
/// is where it is asked.
/// </remarks>
public class CustomFactFixture
{
    /// <summary>
    /// The fixture is the shape it is here to be.
    /// </summary>
    /// <remarks>
    /// A rename to <c>…Tests</c>, or a swap of <see cref="CustomFactAttribute"/>
    /// back to a written-out <c>[Fact]</c>, would leave the turnstile passing
    /// while it had stopped separating anything. Both halves fail here instead.
    /// <para>
    /// That this method RUNS is the other half, and it is not asserted from
    /// inside — an assertion that leaves the run cannot fail. It is asserted
    /// from outside instead, by
    /// <see cref="GateProvenanceAuditTests.TheDerivation_FindsWhatXunitItselfDiscovers"/>,
    /// which asks xunit's own discovery rather than this reading of it.
    /// </para>
    /// </remarks>
    [CustomFact]
    public void ItsFactIsSubclassedAndItsNameIsNotAMatch()
    {
        var fact = typeof(CustomFactFixture)
            .GetMethod(nameof(ItsFactIsSubclassedAndItsNameIsNotAMatch))!
            .GetCustomAttributes(typeof(FactAttribute), inherit: true);

        Assert.Single(fact);
        Assert.IsNotType<FactAttribute>(fact[0]);
        Assert.EndsWith("Fixture", nameof(CustomFactFixture), StringComparison.Ordinal);
    }
}
