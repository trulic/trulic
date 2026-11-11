using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Tests.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// One ordering, one implementation (#906). Four sites ordered text
/// independently and the fourth drifted to a culture-sensitive comparer; this
/// gate exists so a fifth cannot arrive unread.
///
/// <para>The axis is DERIVED from the subject on both sides: the emitters'
/// own <c>ldstr</c> operands for every ordering they WRITE, and the runtime's
/// call edges for every ordering it MAKES. A C# ordering reaches the reader as
/// a member whose name contains <c>Compare</c>, as a <c>Comparer</c>, or as
/// a host API that orders through a comparer it is not given
/// (<see cref="ImplicitOrderingApis"/>). No operator orders two
/// <c>string</c>s — that is CS0019, and #907 is what it cost.</para>
///
/// <para><b>What this gate does not see</b>, named rather than claimed away:
/// <list type="number">
/// <item>A spelling assembled from pieces (<c>"Compar" + "e("</c>): the scan
/// reads one literal per constant run of an interpolated string.</item>
/// <item>A host ordering API outside <see cref="ImplicitOrderingApis"/>. The
/// list is a list, and a new name is not on it until someone adds it.</item>
/// <item>The ROLE of a comparer. <c>StringComparer.Ordinal</c> serves equality
/// as often as order, so the runtime half reads every use and each equality
/// use costs an exception line.</item>
/// <item>Whether an ordering the emitters write is CORRECT. This gate reads
/// which implementation a site names; <c>StringOrderingSeamE2ETests</c> runs
/// the emitted code under three cultures.</item>
/// <item>Where a comparer GOES, on the RUNTIME half. A sorted collection built
/// with no comparer is claimed by any comparer-taking call on such a
/// collection in the same method, which is the <c>Empty.WithComparers(…)</c>
/// shape; neither the order of the two nor which collection receives the
/// comparer is read. The emitter half reads the SPELLING of a sorted
/// collection and stops there: nothing emits one today, and a first one would
/// have to say which comparer it carries.</item>
/// </list>
/// Equality-only comparer factories do not supply ordering; see
/// <see cref="ReturnsEqualityOnlyComparer"/>. <c>System.Math</c>'s <c>Min</c>
/// and <c>Max</c> take numbers and return the arithmetic one.</para>
///
/// <para>Each gate below carries an exception list, and every entry states
/// why the site is not a second ordering. A dead entry fails too: an
/// exception that matches nothing is a rule that stopped applying.</para>
/// </summary>
public class OrderingSeamConvergenceTests
{
    /// <summary>
    /// The comparison members a C# ordering can name, plus the host ordering
    /// APIs that take a comparer they are not given.
    /// <c>IComparable&lt;T&gt;</c> and the word "compare" in a sentence do not
    /// match: the stem must be followed by a call or a type argument.
    /// </summary>
    private static readonly Regex ComparisonSpelling =
        new(@"Compare(To|Ordinal)?[<(]|(?<!Equality)Comparer[<.]|ComparerOf<|StringComparer\."
            + @"|(?<!MathF?\.)\b(OrderBy|OrderByDescending|ThenBy|ThenByDescending|Sort"
            + @"|BinarySearch|Max|Min|MaxBy|MinBy)[<(]"
            + @"|(Immutable)?Sorted(Dictionary|Set|List)<",
            RegexOptions.Compiled);

    /// <summary>
    /// The host APIs that ORDER, and that fall back to
    /// <c>Comparer&lt;T&gt;.Default</c> when no comparer reaches them. A call
    /// to one is a comparison the runtime half must claim, unless the overload
    /// takes an <c>IComparer</c> — then the comparer's own origin is what the
    /// rest of this gate reads.
    /// </summary>
    private static readonly HashSet<string> ImplicitOrderingApis =
        new(StringComparer.Ordinal)
        {
            "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending",
            "Sort", "BinarySearch", "Max", "Min", "MaxBy", "MinBy",
        };

    /// <summary>
    /// The emitted comparisons that are not the seam's call, each with the
    /// reason it is not a second ordering. Matched against a literal fragment,
    /// because an interpolated string reaches IL as one literal per constant
    /// run.
    /// </summary>
    private static readonly (string Emitter, string Fragment, string Reason)[] EmittedExceptions =
    [
        ("TypeEmitter", "public int CompareTo(",
            "declares the alias wrapper's comparison member; its body is the seam call"),
        ("TypeEmitter", "left.CompareTo(right)",
            "the alias wrapper's four ordering operators, which delegate to the member above"),
        ("ShapeEmitter", ">.CompareTo(",
            "declares the shape comparison member; each field uses CommonEmitter.OrderingCall"),
        ("UnionEmitter", ">.CompareTo(",
            "declares the union comparison member; each payload uses CommonEmitter.OrderingCall"),
        ("TypeEmitter", "<Rejection>.CompareTo(",
            "declares an alias's rejection comparison member; it orders by declaration rank, "
            + "an integer, and no rejection carries a payload (#751)"),
        ("ParserEmitter", "System.Linq.Enumerable.OrderBy<string, string>(",
            "the parsed map's key order, which is given CommonEmitter.OrderingComparer two "
            + "fragments later — one statement, and an interpolation splits it"),
    ];

    /// <summary>
    /// The runtime comparisons outside the seam, each with the reason it is not
    /// a text ordering.
    /// </summary>
    private static readonly (string Method, string Callee, string Reason)[] RuntimeExceptions =
    [
        ("Rational.Round", "BigInteger.CompareTo", "compares exact grid distances; no text or culture"),
        ("Rational.CompareTo", "BigInteger.CompareTo", "the primitive exact numeric comparison used by the ordering seam"),
        ("Rational.op_LessThan", "Rational.CompareTo", "primitive relational operator delegates to exact numeric comparison"),
        ("Rational.op_GreaterThan", "Rational.CompareTo", "primitive relational operator delegates to exact numeric comparison"),
        ("Rational.op_LessThanOrEqual", "Rational.CompareTo", "primitive relational operator delegates to exact numeric comparison"),
        ("Rational.op_GreaterThanOrEqual", "Rational.CompareTo", "primitive relational operator delegates to exact numeric comparison"),
        ("ParseResult`1.ToErrorMap", "StringComparer.get_Ordinal",
            "StringComparer.Ordinal as an EQUALITY comparer, for a dictionary's keys"),
        ("Zone.GetHashCode", "StringComparer.get_Ordinal",
            "StringComparer.Ordinal as an EQUALITY comparer, for a hash"),
        ("Zone.GetHashCode", "StringComparer.GetHashCode",
            "the hash that comparer computes, which no order reads"),
        ("ZoneDatabase.Load", "StringComparer.get_Ordinal",
            "StringComparer.Ordinal as an EQUALITY comparer, for a dictionary's keys"),
        ("HostIcu.Load", "CultureInfo.get_CompareInfo",
            "forces the runtime to load its host ICU module before the loader discovers that module"),
        ("HostIcu.Load", "CompareInfo.Compare",
            "forces the runtime to load its host ICU module; the result does not order a domain value"),
    ];

    [Fact]
    public void EveryOrderingTheEmittersWrite_IsTheSeamsCall()
    {
        var seamHelpers = new[] { "OrderingCall", "OrderingComparer" };
        var unclaimed = new List<string>();
        var usedExceptions = new HashSet<string>(StringComparer.Ordinal);
        var seamHelpersSeen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var type in typeof(CommonEmitter).Assembly.GetTypes())
        {
            foreach (var method in MethodIl.DeclaredMethodsDeep(type))
            {
                var declaring = $"{MethodIl.OutermostDeclaringType(method).Name}.{method.Name}";
                foreach (var literal in MethodIl.Strings(method))
                {
                    if (!ComparisonSpelling.IsMatch(literal)) continue;
                    if (Array.Exists(seamHelpers, h => method.Name == h))
                    {
                        seamHelpersSeen.Add(method.Name);
                        continue;
                    }
                    var owner = MethodIl.OutermostDeclaringType(method).Name;
                    var exception = Array.Find(EmittedExceptions,
                        e => string.Equals(owner, e.Emitter, StringComparison.Ordinal)
                            && literal.Contains(e.Fragment, StringComparison.Ordinal));
                    if (exception.Fragment is not null)
                    {
                        usedExceptions.Add($"{exception.Emitter}: {exception.Fragment}");
                        continue;
                    }
                    unclaimed.Add($"{declaring}: {literal}");
                }
            }
        }

        Assert.True(unclaimed.Count == 0,
            "An emitted comparison does not come from CommonEmitter.OrderingCall / "
            + "OrderingComparer, and is not a listed exception:\n" + string.Join("\n", unclaimed));
        // The seam's own helpers must still write a comparison, or the gate
        // above reads a population the emitters have stopped writing into and
        // passes on an empty set.
        Assert.Equal(
            seamHelpers.OrderBy(h => h, StringComparer.Ordinal),
            seamHelpersSeen.OrderBy(h => h, StringComparer.Ordinal));
        Assert.Equal(
            EmittedExceptions.Select(e => $"{e.Emitter}: {e.Fragment}")
                .OrderBy(f => f, StringComparer.Ordinal),
            usedExceptions.OrderBy(f => f, StringComparer.Ordinal));
    }

    [Fact]
    public void EveryOrderingTheRuntimeMakes_IsTheSeams()
    {
        var unclaimed = new List<string>();
        var usedExceptions = new HashSet<string>(StringComparer.Ordinal);
        var sortedBuilt = new HashSet<string>(StringComparer.Ordinal);

        foreach (var type in typeof(TrulicOrdering).Assembly.GetTypes())
        {
            foreach (var method in MethodIl.DeclaredMethodsDeep(type))
            {
                var owner = MethodIl.OutermostDeclaringType(method);
                if (owner == typeof(TrulicOrdering)) continue;
                var site = $"{owner.Name}.{method.Name}";
                // A sorted collection built with no comparer takes the host's
                // default order. One built that way must be handed a comparer
                // by some comparer-taking call on such a collection in the
                // same method, which is the `Empty.WithComparers(…)` shape;
                // where that comparer comes from is what the rest of this gate
                // reads.
                var awaitingAComparer = new List<string>();
                // `ImmutableSortedDictionary.Empty` is a FIELD, so the call
                // edges alone do not see the collection it hands over.
                foreach (var field in MethodIl.FieldsRead(method))
                {
                    if (IsSortedCollectionType(field.DeclaringType?.Name)
                        && string.Equals(field.Name, "Empty", StringComparison.Ordinal))
                    {
                        awaitingAComparer.Add($"{field.DeclaringType?.Name}.Empty");
                        sortedBuilt.Add($"{site} -> {field.DeclaringType?.Name}.Empty");
                    }
                }
                foreach (var callee in MethodIl.Callees(method))
                {
                    // A call INTO the seam is the state this gate wants.
                    if (callee.DeclaringType == typeof(TrulicOrdering)) continue;
                    var edge = $"{callee.DeclaringType?.Name}.{callee.Name}";
                    if (!IsComparison(callee))
                    {
                        if (IsSortedCollectionMember(callee)
                            && SortedCollectionFactories.Contains(callee.Name))
                        {
                            sortedBuilt.Add($"{site} -> {edge}");
                        }
                        if (BuildsASortedCollection(callee)) awaitingAComparer.Add(edge);
                        else if (IsSortedCollectionMember(callee) && TakesAComparer(callee)
                            && awaitingAComparer.Count > 0)
                        {
                            awaitingAComparer.RemoveAt(awaitingAComparer.Count - 1);
                        }
                        continue;
                    }
                    var exception = Array.Find(RuntimeExceptions,
                        e => string.Equals(site, e.Method, StringComparison.Ordinal)
                            && string.Equals(edge, e.Callee, StringComparison.Ordinal));
                    if (exception.Method is not null)
                    {
                        usedExceptions.Add($"{exception.Method} -> {exception.Callee}");
                        continue;
                    }
                    unclaimed.Add($"{site} -> {edge}");
                }
                foreach (var edge in awaitingAComparer)
                    unclaimed.Add($"{site} -> {edge} (no comparer reaches it)");
            }
        }

        Assert.True(unclaimed.Count == 0,
            "A runtime ordering runs outside TrulicOrdering, and is not a listed exception:\n"
            + string.Join("\n", unclaimed));
        Assert.Equal(
            RuntimeExceptions.Select(e => $"{e.Method} -> {e.Callee}")
                .OrderBy(m => m, StringComparer.Ordinal),
            usedExceptions.OrderBy(m => m, StringComparer.Ordinal));
        // The sorted-collection axis must still be reading the collections the
        // runtime builds. Without this the axis can stop matching and the
        // check above passes on an empty population.
        Assert.Equal(
            SortedCollectionsBuilt.OrderBy(m => m, StringComparer.Ordinal),
            sortedBuilt.OrderBy(m => m, StringComparer.Ordinal));
    }

    [Fact]
    public void TheSeam_OrdersTextByCodePoint_AndLeavesEveryOtherTypeToTheHost()
    {
        // The dispatch, not the unit: text reaches the seam's own comparison,
        // so "B" (0x42) is below "a" (0x61) — the opposite of every culture —
        // and a number keeps the host's order. The unit itself is stated in
        // TextCodePointOrderTests, which is where a supplementary character
        // separates the two candidate answers.
        Assert.True(TrulicOrdering.Compare("B", "a") < 0);
        Assert.True(TrulicOrdering.Compare("a", "B") > 0);
        Assert.Equal(0, TrulicOrdering.Compare("a", "a"));
        Assert.True(TrulicOrdering.Compare(2, 10) < 0);

        // The boxed form the manifest's `object?` rows take reaches the same
        // answer as the typed one.
        Assert.True(TrulicOrdering.Compare<object?>("B", "a") < 0);

        // A comparer answers as the comparison does, and sorts a null below
        // every string.
        var comparer = TrulicOrdering.ComparerOf<string>();
        Assert.True(comparer.Compare("B", "a") < 0);
        Assert.True(comparer.Compare(null, "a") < 0);
        Assert.Equal(0, comparer.Compare(null, null));
        Assert.True(TrulicOrdering.ComparerOf<int>().Compare(2, 10) < 0);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("sv-SE")]
    [InlineData("")]
    public void TheComparer_AnswersAsTheComparison_ForABoxedPairToo(string culture)
    {
        // One dispatch rule. The comparison reads the VALUES, and the comparer
        // must not read the static type argument instead: a map or a sort over
        // `object` keys carries boxed text, and a second rule orders it by the
        // machine's locale.
        var previous = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = culture.Length == 0
                ? CultureInfo.InvariantCulture
                : CultureInfo.GetCultureInfo(culture);

            foreach (var (left, right) in new[] { ("B", "a"), ("a", "B"), ("a", "a") })
            {
                Assert.Equal(
                    Math.Sign(TrulicOrdering.Compare<object>(left, right)),
                    Math.Sign(TrulicOrdering.ComparerOf<object>().Compare(left, right)));
            }
            Assert.True(TrulicOrdering.ComparerOf<object>().Compare("B", "a") < 0);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    [Fact]
    public void ComparerFactories_DistinguishEqualityFromOrdering()
    {
        var expected = new Dictionary<string, bool>
        {
            [nameof(ComparerFactoryFixtures.EqualityComparer)] = false,
            [nameof(ComparerFactoryFixtures.EqualityInterfaceComparer)] = false,
            [nameof(ComparerFactoryFixtures.UntypedEqualityComparer)] = false,
            [nameof(ComparerFactoryFixtures.OrderingComparer)] = true,
            [nameof(ComparerFactoryFixtures.UntypedOrderingComparer)] = true,
            [nameof(ComparerFactoryFixtures.MixedComparer)] = true,
            [nameof(ComparerFactoryFixtures.CompareValues)] = true,
            [nameof(ComparerFactoryFixtures.UnknownComparer)] = true,
        };
        var methods = typeof(ComparerFactoryFixtures).GetMethods(
            BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal),
            methods.Select(method => method.Name).Order(StringComparer.Ordinal));
        foreach (var method in methods)
            Assert.Equal(expected[method.Name], IsComparison(method));
        Assert.Equal(5, methods.Count(IsComparison));
        Assert.Equal(3, methods.Count(method => !IsComparison(method)));
    }

    private static class ComparerFactoryFixtures
    {
        public static EqualityComparer<int> EqualityComparer() =>
            System.Collections.Generic.EqualityComparer<int>.Default;

        public static IEqualityComparer<int> EqualityInterfaceComparer() =>
            throw new InvalidOperationException("This fixture is inspected through reflection.");

        public static IComparer<int> OrderingComparer() =>
            throw new InvalidOperationException("This fixture is inspected through reflection.");
        public static System.Collections.IEqualityComparer UntypedEqualityComparer() =>
            throw new InvalidOperationException("This fixture is inspected through reflection.");
        public static System.Collections.IComparer UntypedOrderingComparer() =>
            throw new InvalidOperationException("This fixture is inspected through reflection.");
        public static StringComparer MixedComparer() => StringComparer.Ordinal;
        public static int CompareValues() => 1.CompareTo(2);
        public static object UnknownComparer() => new();
    }

    private static bool IsComparison(MethodBase callee)
    {
        var declaring = callee.DeclaringType?.Name ?? "";
        // A member HANDED a comparer supplies the order rather than choosing
        // one, and where that comparer comes from is read separately.
        if (TakesAComparer(callee)) return false;
        // Every comparison member carrying the stem: Compare, CompareTo,
        // CompareOrdinal, SequenceCompareTo. CompareExchange is an atomic
        // write rather than an order, and it is the one member of that shape
        // in the framework.
        if (callee.Name.Contains("Compare", StringComparison.Ordinal)
            && !callee.Name.Contains("CompareExchange", StringComparison.Ordinal))
        {
            return !ReturnsEqualityOnlyComparer(callee);
        }
        if (declaring.StartsWith("StringComparer", StringComparison.Ordinal)) return true;
        if (declaring.StartsWith("Comparer`", StringComparison.Ordinal)
            && callee.Name == "get_Default")
        {
            return true;
        }
        // An ordering API given no comparer takes Comparer<T>.Default, which
        // for text reads the culture. `System.Math` shares two of the names
        // and reaches no comparer: it takes numbers and returns the
        // arithmetic one.
        return ImplicitOrderingApis.Contains(callee.Name)
            && declaring is not ("Math" or "MathF");
    }

    private static bool ReturnsEqualityOnlyComparer(MethodBase callee)
    {
        if (callee is not MethodInfo method) return false;
        var contracts = method.ReturnType.GetInterfaces().Append(method.ReturnType).ToArray();
        return contracts.Any(type => IsContract(type, typeof(IEqualityComparer<>), typeof(System.Collections.IEqualityComparer)))
            && !contracts.Any(type => IsContract(type, typeof(IComparer<>), typeof(System.Collections.IComparer)));

        static bool IsContract(Type type, Type generic, Type nonGeneric) =>
            type == nonGeneric || (type.IsGenericType && type.GetGenericTypeDefinition() == generic);
    }

    /// <summary>
    /// Whether the callee builds a SORTED collection without being handed a
    /// comparer. Such a collection orders its keys with
    /// <c>Comparer&lt;T&gt;.Default</c>, which for text reads the culture, and
    /// it names no comparison member for the check above to see.
    /// </summary>
    private static bool BuildsASortedCollection(MethodBase callee) =>
        // Only the members that CREATE one. Every other member reads the
        // comparer the instance already carries.
        IsSortedCollectionMember(callee)
        && SortedCollectionFactories.Contains(callee.Name)
        && !TakesAComparer(callee);

    private static bool IsSortedCollectionMember(MethodBase callee) =>
        IsSortedCollectionType(callee.DeclaringType?.Name);

    private static bool IsSortedCollectionType(string? name) =>
        name is not null
        && (name.StartsWith("Sorted", StringComparison.Ordinal)
            || name.StartsWith("ImmutableSorted", StringComparison.Ordinal));

    /// <summary>
    /// The sorted collections the runtime builds, each named where it is
    /// built. The axis that reads them has one live instance, so a rename, a
    /// factory this gate does not list, or a static member other than
    /// <c>Empty</c> would leave it reading nothing and passing on an empty
    /// population — the same way a dead exception entry would.
    /// </summary>
    private static readonly string[] SortedCollectionsBuilt =
    [
        "TrulicMap`2..cctor -> ImmutableSortedDictionary`2.Empty",
        "TrulicMap`2..cctor -> ImmutableSortedDictionary`2.WithComparers",
        "TrulicMap`2.CreateFrom -> ImmutableSortedDictionary.CreateBuilder",
    ];

    /// <summary>The members that make a new sorted collection, and so decide
    /// which comparer it keeps.</summary>
    private static readonly HashSet<string> SortedCollectionFactories =
        new(StringComparer.Ordinal)
        {
            ".ctor", "get_Empty", "Create", "CreateRange", "CreateBuilder", "WithComparers",
            "ToImmutableSortedDictionary", "ToImmutableSortedSet",
        };

    private static bool TakesAComparer(MethodBase callee) =>
        Array.Exists(callee.GetParameters(), p =>
            p.ParameterType.Name.StartsWith("IComparer", StringComparison.Ordinal));
}
