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
/// a member whose name starts with <c>Compare</c>, as a <c>Comparer</c>, or as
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
/// </list></para>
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
        new(@"Compare(To|Ordinal)?[<(]|Comparer<|Comparer\.|ComparerOf<|StringComparer\."
            + @"|\b(OrderBy|OrderByDescending|ThenBy|ThenByDescending|Sort|BinarySearch"
            + @"|Max|Min|MaxBy|MinBy)[<(]",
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
    private static readonly (string Fragment, string Reason)[] EmittedExceptions =
    [
        ("public int CompareTo(",
            "declares the alias wrapper's comparison member; its body is the seam call"),
        ("left.CompareTo(right)",
            "the alias wrapper's four ordering operators, which delegate to the member above"),
        ("System.Linq.Enumerable.OrderBy(",
            "the parsed map's key order, which is given CommonEmitter.OrderingComparer two "
            + "fragments later — one statement, and an interpolation splits it"),
    ];

    /// <summary>
    /// The runtime comparisons outside the seam, each with the reason it is not
    /// a text ordering.
    /// </summary>
    private static readonly (string Method, string Reason)[] RuntimeExceptions =
    [
        ("TrulicMath.RoundNearestIncrement",
            "orders two decimal distances by magnitude — no text, so no culture"),
        ("TrulicMath.RoundNearestIncrementHalfEven",
            "orders two decimal distances by magnitude — no text, so no culture"),
        ("ParseResult`1.ToErrorMap",
            "StringComparer.Ordinal as an EQUALITY comparer, for a dictionary's keys"),
        ("Zone.GetHashCode",
            "StringComparer.Ordinal as an EQUALITY comparer, for a hash"),
        ("ZoneDatabase.Load",
            "StringComparer.Ordinal as an EQUALITY comparer, for a dictionary's keys"),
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
                    var exception = Array.Find(EmittedExceptions,
                        e => literal.Contains(e.Fragment, StringComparison.Ordinal));
                    if (exception.Fragment is not null)
                    {
                        usedExceptions.Add(exception.Fragment);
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
            EmittedExceptions.Select(e => e.Fragment).OrderBy(f => f, StringComparer.Ordinal),
            usedExceptions.OrderBy(f => f, StringComparer.Ordinal));
    }

    [Fact]
    public void EveryOrderingTheRuntimeMakes_IsTheSeams()
    {
        var unclaimed = new List<string>();
        var usedExceptions = new HashSet<string>(StringComparer.Ordinal);

        foreach (var type in typeof(TrulicOrdering).Assembly.GetTypes())
        {
            foreach (var method in MethodIl.DeclaredMethodsDeep(type))
            {
                var owner = MethodIl.OutermostDeclaringType(method);
                if (owner == typeof(TrulicOrdering)) continue;
                var site = $"{owner.Name}.{method.Name}";
                foreach (var callee in MethodIl.Callees(method))
                {
                    // A call INTO the seam is the state this gate wants.
                    if (callee.DeclaringType == typeof(TrulicOrdering)) continue;
                    if (!IsComparison(callee)) continue;
                    var exception = Array.Find(RuntimeExceptions,
                        e => string.Equals(site, e.Method, StringComparison.Ordinal));
                    if (exception.Method is not null)
                    {
                        usedExceptions.Add(exception.Method);
                        continue;
                    }
                    unclaimed.Add($"{site} -> {callee.DeclaringType?.Name}.{callee.Name}");
                }
            }
        }

        Assert.True(unclaimed.Count == 0,
            "A runtime ordering runs outside TrulicOrdering, and is not a listed exception:\n"
            + string.Join("\n", unclaimed));
        Assert.Equal(
            RuntimeExceptions.Select(e => e.Method).OrderBy(m => m, StringComparer.Ordinal),
            usedExceptions.OrderBy(m => m, StringComparer.Ordinal));
    }

    [Fact]
    public void TheSeam_OrdersTextByCodeUnit_AndLeavesEveryOtherTypeToTheHost()
    {
        // The properties #896 will change one of: text orders by code unit, so
        // "B" (0x42) is below "a" (0x61) — the opposite of every culture — and
        // a number keeps the host's order.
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

    private static bool IsComparison(MethodBase callee)
    {
        var declaring = callee.DeclaringType?.Name ?? "";
        // Every comparison member, by stem: Compare, CompareTo, CompareOrdinal.
        if (callee.Name.StartsWith("Compare", StringComparison.Ordinal)) return true;
        if (declaring.StartsWith("StringComparer", StringComparison.Ordinal)) return true;
        if (declaring.StartsWith("Comparer`", StringComparison.Ordinal)
            && callee.Name == "get_Default")
        {
            return true;
        }
        // An ordering API given no comparer takes Comparer<T>.Default, which
        // for text reads the culture. Given one, the comparer's own origin is
        // what the rest of this gate reads. `System.Math` shares two of the
        // names and reaches no comparer: it takes numbers and returns the
        // arithmetic one.
        return ImplicitOrderingApis.Contains(callee.Name)
            && declaring is not ("Math" or "MathF")
            && !TakesAComparer(callee);
    }

    private static bool TakesAComparer(MethodBase callee) =>
        Array.Exists(callee.GetParameters(), p =>
            p.ParameterType.Name.StartsWith("IComparer", StringComparison.Ordinal));
}
