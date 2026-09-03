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
/// <para>The axis is DERIVED from the subject on both sides. C# orders two
/// values in two ways: an operator, or a member named <c>Compare</c> /
/// <c>CompareTo</c> / a <c>Comparer</c>. No operator orders two
/// <c>string</c>s — that is CS0019, and #907 is what it cost — so an ordering
/// over text must name one of those members. Reading the emitters' own
/// <c>ldstr</c> operands therefore sees every ordering they can WRITE, and
/// reading the runtime's call edges sees every ordering it can MAKE, without
/// either side predicting a spelling.</para>
///
/// <para>Each gate below carries an exception list, and every entry states
/// why the site is not a second ordering. A dead entry fails too: an
/// exception that matches nothing is a rule that stopped applying.</para>
/// </summary>
public class OrderingSeamConvergenceTests
{
    /// <summary>
    /// The comparison members a C# ordering can name. <c>IComparable&lt;T&gt;</c>
    /// and the word "compare" in a sentence do not match: the stem must be
    /// followed by a call or a type argument.
    /// </summary>
    private static readonly Regex ComparisonSpelling =
        new(@"Compare(To)?[<(]|Comparer<|Comparer\.|ComparerOf<|StringComparer\.",
            RegexOptions.Compiled);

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

    private static bool IsComparison(MethodBase callee)
    {
        var declaring = callee.DeclaringType?.Name ?? "";
        if (callee.Name is "Compare" or "CompareTo") return true;
        if (declaring.StartsWith("StringComparer", StringComparison.Ordinal)) return true;
        return declaring.StartsWith("Comparer`", StringComparison.Ordinal)
            && callee.Name == "get_Default";
    }
}
