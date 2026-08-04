using System.Reflection;
using Trulic.Compiler.Analysis;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #592 review round 25 — the enumerated-axis failure in its smallest form.
///
/// <para>Built-in type names live in THREE sets: scalars and domain primitives
/// (<c>BuiltInTypeNames</c>), the generic containers (<c>BuiltInGenericNames</c>
/// — <c>List</c>, <c>Map</c>, <c>Option</c>, <c>Result</c>), and the
/// rejects-context error names (<c>BuiltInErrorNames</c>). A predicate asking
/// "is this a built-in" read ONE of them, so it was right about <c>Integer</c>
/// and wrong about <c>List</c>. Round 24 had just removed the retry that used to
/// mask the gap, which turned a harmless omission into a production false
/// negative: an alias over <c>List&lt;Integer&gt;</c> left the alias-walk
/// terminal unset, the subject went untyped, and TRULIC2097 was skipped on a
/// guarded non-total match.</para>
///
/// <para>The repair is one predicate over all three sets. These tests DERIVE
/// their axis from the sets by reflection rather than listing names, so a set
/// gaining a member cannot leave a consumer behind — which is the whole failure
/// mode, and listing the names here would reproduce it exactly one level up.</para>
/// </summary>
public class BuiltInNameSetTests
{
    /// <summary>Every built-in name set on <see cref="SymbolTable"/>, found by
    /// reflection. The axis is derived: a fourth set added to the class is
    /// picked up here without anyone remembering to add it.</summary>
    private static Dictionary<string, HashSet<string>> NameSets()
    {
        var sets = typeof(SymbolTable)
            .GetFields(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(HashSet<string>))
            .Where(f => f.Name.StartsWith("BuiltIn", StringComparison.Ordinal))
            .ToDictionary(f => f.Name, f => (HashSet<string>)f.GetValue(null)!, StringComparer.Ordinal);

        // The derivation is pinned in both directions: if the reflection filter
        // ever matched nothing (or everything), the sweeps below would be
        // vacuously green.
        Assert.Equal(
            ["BuiltInErrorNames", "BuiltInGenericNames", "BuiltInTypeNames"],
            sets.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.All(sets.Values, s => Assert.NotEmpty(s));
        return sets;
    }

    /// <summary>
    /// THE PREDICATE COVERS EVERY SET. Swept over the sets themselves, so the
    /// day a name is added anywhere it is covered here by construction.
    /// </summary>
    [Fact]
    public void IsBuiltInTypeName_AnswersTrueForEveryNameInEverySet()
    {
        var sets = NameSets();
        foreach (var (setName, names) in sets)
        {
            foreach (var name in names)
            {
                Assert.True(
                    SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true),
                    $"{setName} member '{name}' is not recognised as a built-in");

                // Without error types admitted, MEMBERSHIP decides — not set
                // identity, since `ExternFault` sits in the primitive set too.
                Assert.Equal(
                    sets["BuiltInTypeNames"].Contains(name)
                        || sets["BuiltInGenericNames"].Contains(name),
                    SymbolTable.IsBuiltInTypeName(name));
            }
        }
    }

    /// <summary>The other direction, so the predicate is not simply true of
    /// everything — which would satisfy the sweep above and nothing else.</summary>
    [Theory]
    [InlineData("Status")]
    [InlineData("Order")]
    [InlineData("list")]
    [InlineData("")]
    public void IsBuiltInTypeName_AnswersFalseForANameNoSetHolds(string name)
    {
        Assert.False(SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true));
    }

    /// <summary>
    /// The generic containers are exactly the names that carry ARITY. That is
    /// the real reason the sets are split, and it is also the mirror
    /// <c>TypeChecker.BuiltInGenericArity</c> keeps by hand — its own comment
    /// says "Mirrors SymbolTable.BuiltInGenericNames", which was an undefended
    /// claim until this test. Derived from the set, so adding a container to one
    /// side without the other fails here.
    /// </summary>
    [Fact]
    public void EveryGenericContainer_HasANonZeroArity_AndNothingElseDoes()
    {
        var arity = typeof(TypeChecker).GetMethod(
            "BuiltInGenericArity", BindingFlags.NonPublic | BindingFlags.Static)!;
        int Arity(string name) => (int)arity.Invoke(null, [name])!;

        var sets = NameSets();
        foreach (var name in sets["BuiltInGenericNames"])
        {
            Assert.True(Arity(name) > 0, $"generic container '{name}' has no declared arity");
        }

        // Scalars and domain primitives carry none — so the mirror cannot drift
        // by gaining an entry either.
        foreach (var name in sets["BuiltInTypeNames"])
        {
            Assert.Equal(0, Arity(name));
        }
    }

    /// <summary>
    /// The candidate list and the predicate read the same sets, so a "did you
    /// mean?" suggestion can never name something the resolver would then refuse
    /// — or omit something it accepts.
    /// </summary>
    [Fact]
    public void TypeNameCandidates_OffersExactlyWhatThePredicateAccepts()
    {
        var table = new SymbolTable("Test.M");

        foreach (var includeErrors in new[] { false, true })
        {
            var offered = table.TypeNameCandidates(includeErrors).ToHashSet(StringComparer.Ordinal);
            var expected = SymbolTable.AllBuiltInTypeNames(includeErrors).ToHashSet(StringComparer.Ordinal);

            Assert.Equal(
                expected.OrderBy(n => n, StringComparer.Ordinal).ToArray(),
                offered.OrderBy(n => n, StringComparer.Ordinal).ToArray());
            Assert.All(offered, n => Assert.True(SymbolTable.IsBuiltInTypeName(n, includeErrors)));
        }
    }
}
