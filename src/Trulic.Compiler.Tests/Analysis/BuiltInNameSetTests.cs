using System.Reflection;
using Trulic.Compiler.Analysis;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The enumerated-axis failure in its smallest form.
///
/// <para>Built-in type names live in THREE sets: scalars and domain primitives
/// (<c>BuiltInTypeNames</c>), the generic containers (<c>BuiltInGenericNames</c>
/// — <c>List</c>, <c>Map</c>, <c>Option</c>, <c>Result</c>), and the
/// rejects-context error names (<c>BuiltInErrorNames</c>). A predicate asking
/// "is this a built-in" that reads ONE of them is right about <c>Integer</c>
/// and wrong about <c>List</c>, and with no retry to mask the gap that is a
/// production false negative: an alias over <c>List&lt;Integer&gt;</c> leaves
/// the alias-walk terminal unset, the subject goes untyped, and TRULIC2097 is
/// skipped on a guarded non-total match.</para>
///
/// <para>One predicate covers all three sets. These tests DERIVE
/// their axis from the sets by reflection rather than listing names, so a set
/// gaining a member cannot leave a consumer behind — which is the whole failure
/// mode, and listing the names here would reproduce it exactly one level up.</para>
/// </summary>
public class BuiltInNameSetTests
{
    private static readonly string[] WithdrawnDomainNames =
        ["Money", "Quantity", "Sku", "Email", "Weight", "Length", "Volume"];

    [Fact]
    public void DomainNamesRequireDeclarations_WhileDurationRemainsBuiltIn()
    {
        var builtIns = SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true).ToHashSet(
            StringComparer.Ordinal);

        Assert.DoesNotContain(WithdrawnDomainNames, builtIns.Contains);
        Assert.Contains("Duration", builtIns);
    }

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
    /// ARITY IS NOT A MIRROR. <c>BuiltInGenericNames</c> is derived
    /// from <c>BuiltInGenericArities</c>' keys and <c>TypeChecker</c> reads that
    /// table, so "the set and the switch agree" is true by construction rather
    /// than by assertion. A sweep over the CURRENT set names would never probe
    /// a case left behind in a switch for a removed or renamed container: such
    /// a test could not observe the drift it exists to catch.
    /// <para>
    /// What remains testable is that <c>TypeChecker</c> really reads the table
    /// rather than having reacquired a private opinion. The names come from the
    /// TABLE and the answers from the METHOD — two different sources, so they
    /// can disagree.
    /// </para>
    /// <para>
    /// WHAT THIS STILL CANNOT SEE, stated rather than implied. A hardcoded
    /// branch for a name NO SET HOLDS — <c>name == "Seq" ? 1 : …</c> — passes
    /// every test here, and that is not an oversight: a sweep whose axis is the
    /// sets cannot probe a name outside them, and enumerating candidate stale
    /// names would be the hand-maintained list these tests exist to avoid.
    /// </para>
    /// <para>
    /// Verified by mutation, twice. It is narrowed instead: the arity lives with
    /// its table as a two-line lookup, and <c>TypeChecker</c> holds only the call
    /// site, so the surviving hole is "someone adds a branch to a two-line
    /// accessor sitting directly beneath the table it reads" — visible in review
    /// in a way a six-case switch in another file is not, and unreachable
    /// without editing the lookup itself.
    /// </para>
    /// <para>
    /// Widening further means reading the accessor's IL for string literals,
    /// which is the textual-gate class <c>AliasWalkConvergenceTests</c> already
    /// documents the limits of. Narrow the claim, do not widen the mechanism.
    /// </para>
    /// </summary>
    [Fact]
    public void BuiltInGenericArityOf_AnswersFromTheSharedTable_ForEveryEntryAndNothingElse()
    {
        // Every entry, with its exact declared arity — not merely "> 0", so a
        // table entry the accessor disagrees with is visible.
        foreach (var (name, expected) in SymbolTable.BuiltInGenericArities)
        {
            Assert.Equal(expected, SymbolTable.BuiltInGenericArityOf(name));
        }

        // And nothing else carries one: the scalars, plus a name no set holds.
        foreach (var name in NameSets()["BuiltInTypeNames"])
        {
            Assert.Equal(0, SymbolTable.BuiltInGenericArityOf(name));
        }
        Assert.Equal(0, SymbolTable.BuiltInGenericArityOf("NotAContainerAnywhere"));
    }

    /// <summary>The set the resolver consults IS the arity table's key set —
    /// asserted, because the derivation is what replaced the mirror, and a
    /// future edit that reintroduces a literal set would silently restore the
    /// drift this closed.</summary>
    [Fact]
    public void TheGenericNameSet_IsExactlyTheArityTablesKeys()
    {
        Assert.Equal(
            SymbolTable.BuiltInGenericArities.Keys.OrderBy(n => n, StringComparer.Ordinal).ToArray(),
            NameSets()["BuiltInGenericNames"].OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// BOTH SIDES MUST NOT COME FROM ONE DERIVATION. Reading <c>expected</c>
    /// from <c>AllBuiltInTypeNames</c> and <c>offered</c> from
    /// <c>TypeNameCandidates</c>, which calls it, means an accessor that drops a
    /// set shrinks both sides together and the test stays green while the
    /// suggestions stop offering names the resolver accepts.
    /// <para>
    /// The expectation comes from the SETS THEMSELVES, reflected, and the
    /// actual from the subject. Reflection is the right source for one side of a
    /// correspondence and never for both.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypeNameCandidates_OffersEveryBuiltInName_ForItsMode(bool includeErrors)
    {
        var sets = NameSets();
        var expected = sets["BuiltInTypeNames"]
            .Concat(sets["BuiltInGenericNames"])
            .Concat(includeErrors ? sets["BuiltInErrorNames"] : [])
            .ToHashSet(StringComparer.Ordinal);

        var offered = new SymbolTable("Test.M").TypeNameCandidates(includeErrors)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(
            expected.OrderBy(n => n, StringComparer.Ordinal).ToArray(),
            offered.OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    /// <summary>The accessor is pinned against the sets independently, so a set
    /// it stops reading is visible here even though the candidate list above
    /// would also catch it. Two consumers, one expectation source.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AllBuiltInTypeNames_EnumeratesEveryBuiltInName_ForItsMode(bool includeErrors)
    {
        var sets = NameSets();
        var expected = sets["BuiltInTypeNames"]
            .Concat(sets["BuiltInGenericNames"])
            .Concat(includeErrors ? sets["BuiltInErrorNames"] : [])
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(
            expected.OrderBy(n => n, StringComparer.Ordinal).ToArray(),
            SymbolTable.AllBuiltInTypeNames(includeErrors)
                .OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    /// <summary>…and every name the suggestions offer really does resolve, which
    /// is the user-facing guarantee: a "did you mean?" can never name something
    /// the resolver would then refuse.</summary>
    [Fact]
    public void EveryOfferedCandidate_IsAcceptedByThePredicate()
    {
        var table = new SymbolTable("Test.M");
        foreach (var includeErrors in new[] { false, true })
        {
            Assert.All(
                table.TypeNameCandidates(includeErrors),
                n => Assert.True(SymbolTable.IsBuiltInTypeName(n, includeErrors)));
        }
    }
}
