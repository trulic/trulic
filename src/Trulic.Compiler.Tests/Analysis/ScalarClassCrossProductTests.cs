using System.Reflection;
using Trulic.Compiler.Analysis.MatchPatternPolicy;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #673 review (Codex P1) — <c>ClassifyLiteralPattern</c>'s <c>verify</c> block
/// listed 26 of the 36 <c>ScalarClass × ScalarClass</c> pairs. Enough to look
/// thorough; not enough to notice a catch-all row moving a bucket, and blind by
/// construction to a case added to the union, which would land silently in
/// <c>(_, _)</c>. That is the same incomplete-enumeration defect the subject
/// vocabulary had one level down, one level up.
/// <para>
/// The block now lists all 36. This is the half a `verify` block cannot state:
/// the axis is DERIVED from the union's own variants by reflection, so a new
/// case makes the cross 49 and fails here; and the per-outcome totals are
/// asserted as EXACT counts, so a row that moves a pair from one bucket to
/// another fails even though every individual pair still has an answer.
/// </para>
/// <para>
/// Both sides are not read from the same place: the axis comes from the
/// generated union, the expected shape from the table written here, and the
/// actual outcome from the policy function.
/// </para>
/// </summary>
public class ScalarClassCrossProductTests
{
    /// <summary>Every <c>ScalarClass</c> variant, by reflection over the
    /// generated union's backing records — not a hand-written list, which is
    /// exactly what was wrong one level down.</summary>
    private static ScalarClass[] Axis()
    {
        var variants = typeof(ScalarClass)
            .GetNestedType("Variants", BindingFlags.Public)!
            .GetNestedTypes(BindingFlags.Public)
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        var singletons = typeof(ScalarClass)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(ScalarClass))
            .ToDictionary(f => f.Name, f => (ScalarClass)f.GetValue(null)!, StringComparer.Ordinal);

        // The two derivations must agree, or one of them is not seeing the
        // union: a backing record with no factory (or the reverse) means the
        // cross below is over the wrong set.
        Assert.Equal(variants, singletons.Keys.OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.NotEmpty(variants);

        return variants.Select(n => singletons[n]).ToArray();
    }

    [Fact]
    public void EveryPair_HasAnOutcome_AndTheBucketTotalsAreExact()
    {
        var axis = Axis();

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var literal in axis)
        {
            foreach (var subject in axis)
            {
                var fit = MatchPatternPolicyFunctions.ClassifyLiteralPattern(literal, subject);
                var name = fit.GetType().Name;
                counts[name] = counts.TryGetValue(name, out var n) ? n + 1 : 1;
            }
        }

        // The cross itself, so a case added to ScalarClass fails here rather
        // than being absorbed by the `(_, _)` row.
        Assert.Equal(36, axis.Length * axis.Length);
        Assert.Equal(36, counts.Values.Sum());

        // EXACT totals, not "contains". `Assert.Contains("Incompatible", …)`
        // passes just as happily when a pair has moved between buckets, which
        // is the failure this test exists for.
        Assert.Equal(5, counts.GetValueOrDefault("Compatible"));
        Assert.Equal(20, counts.GetValueOrDefault("Incompatible"));
        Assert.Equal(11, counts.GetValueOrDefault("Undetermined"));
        Assert.Equal(3, counts.Count);
    }

    [Fact]
    public void TheUndeterminedBucket_IsExactlyTheUnclassifiedRowAndColumn()
    {
        // The count alone would pass if eleven OTHER pairs declined. The
        // decline's shape is the actual contract: total on both axes, so
        // widening the vocabulary can only turn declines into answers.
        var axis = Axis();

        foreach (var literal in axis)
        {
            foreach (var subject in axis)
            {
                var declined = MatchPatternPolicyFunctions
                    .ClassifyLiteralPattern(literal, subject)
                    is LiteralPatternFit.Variants.Undetermined;
                var touchesUnclassified =
                    literal is ScalarClass.Variants.Unclassified
                    || subject is ScalarClass.Variants.Unclassified;

                Assert.True(
                    declined == touchesUnclassified,
                    $"({literal}, {subject}): declined={declined}, "
                    + $"touches Unclassified={touchesUnclassified}");
            }
        }
    }

    [Fact]
    public void TheVerifyBlock_ListsTheWholeCross()
    {
        // The dogfooded pin and this one must cover the same set: `compile
        // verify` runs the block's rows, and a row deleted there would leave
        // the C# counts as the only gate — which cannot see WHICH pair moved.
        var source = File.ReadAllText(PolicyModulePath());
        var block = source[source.IndexOf("pure ClassifyLiteralPattern", StringComparison.Ordinal)..];
        block = block[..block.IndexOf("\n{", StringComparison.Ordinal)];

        var rows = block.Split('\n').Count(l => l.Contains("== LiteralPatternFit.", StringComparison.Ordinal));
        Assert.Equal(36, rows);
    }

    private static string PolicyModulePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(
            dir!.FullName, "src", "Trulic.Compiler", "Analysis", "MatchPatternPolicy.trulic");
    }
}
