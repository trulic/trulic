namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Samples a grid's rows on a pull request and keeps every row on main. CI sets
/// <see cref="Variable"/> to <see cref="SampledMode"/> on a pull-request run; any other
/// value, or none, runs every row, so a local run is the full grid unless asked otherwise.
/// <para>
/// A sample keeps the grid's CORE crossed in full and covers its contexts pairwise. The
/// core is the columns the rule under test is a function of (a receiver kind and a member,
/// a type pair, an element and its slot), and it counts as one axis. Every other column is
/// a context: each context value then meets every core value and every value of each other
/// context in at least one row, but not every combination of contexts. The rows are chosen
/// greedily in a fixed order, so the sample of one population is always the same.
/// </para>
/// </summary>
internal static class GridSample
{
    /// <summary>The environment variable that picks the mode.</summary>
    public const string Variable = "TRULIC_GRIDS";

    /// <summary>The value of <see cref="Variable"/> that samples.</summary>
    public const string SampledMode = "sampled";

    /// <summary>Whether this run samples.</summary>
    public static bool Sampled => SamplesIn(Environment.GetEnvironmentVariable(Variable));

    /// <summary>Whether <paramref name="mode"/>, the value of <see cref="Variable"/>, samples:
    /// only <see cref="SampledMode"/> does.</summary>
    public static bool SamplesIn(string? mode) => string.Equals(mode, SampledMode, StringComparison.Ordinal);

    /// <summary>The rows this run takes: every row, or the sample when <see cref="Sampled"/>.</summary>
    public static IEnumerable<object[]> Of(IEnumerable<object[]> rows, Axes axes) =>
        Of(rows, axes, Environment.GetEnvironmentVariable(Variable));

    /// <summary>The rows a run in <paramref name="mode"/> takes.</summary>
    internal static IEnumerable<object[]> Of(IEnumerable<object[]> rows, Axes axes, string? mode) =>
        SamplesIn(mode) ? Cover(rows.ToList(), axes) : rows;

    /// <summary>
    /// A greedy covering of <paramref name="rows"/>: the fewest rows it finds such that every
    /// pair of axis values that some row holds is held by a chosen row. Ties go to the earlier
    /// row, and the chosen rows keep their order.
    /// </summary>
    public static List<object[]> Cover(IReadOnlyList<object[]> rows, Axes axes)
    {
        var pairsOf = rows.Select(row => Pairs(row, axes)).ToList();
        var uncovered = new HashSet<string>(pairsOf.SelectMany(pairs => pairs), StringComparer.Ordinal);
        var queue = new PriorityQueue<int, (int Gain, int Index)>();
        for (var index = 0; index < rows.Count; index++)
            queue.Enqueue(index, (-pairsOf[index].Count, index));

        // Lazy greedy: a row's gain only falls as rows are chosen, so a stale gain is an
        // upper bound. A row whose fresh priority (gain, then index) still comes before the
        // next row's bound is the best; otherwise it goes back with its fresh priority.
        var chosen = new List<int>();
        while (uncovered.Count > 0 && queue.TryDequeue(out var index, out _))
        {
            var gain = pairsOf[index].Count(uncovered.Contains);
            if (gain == 0) continue;
            var fresh = (-gain, index);
            if (queue.TryPeek(out _, out var next) && fresh.CompareTo(next) > 0)
            {
                queue.Enqueue(index, fresh);
                continue;
            }
            chosen.Add(index);
            uncovered.ExceptWith(pairsOf[index]);
        }
        return chosen.Order().Select(index => rows[index]).ToList();
    }

    /// <summary>Every pair of axis values one row holds, each written as one key.</summary>
    internal static List<string> Pairs(object[] row, Axes axes)
    {
        if (row.Length != axes.Width)
            throw new ArgumentException($"A row of {row.Length} columns against axes over {axes.Width}.", nameof(row));
        var values = axes.All.Select(axis => string.Join("\u001f", axis.Select(column => Convert.ToString(row[column], System.Globalization.CultureInfo.InvariantCulture)))).ToList();
        var pairs = new List<string>();
        for (var i = 0; i < values.Count; i++)
            for (var j = i + 1; j < values.Count; j++)
                pairs.Add($"{i}\u001e{values[i]}\u001e{j}\u001e{values[j]}");
        return pairs;
    }

    /// <summary>
    /// A grid's columns, split into its core and its contexts. Every column is in exactly
    /// one of them, so no column can drop out of the sample unnoticed.
    /// </summary>
    internal sealed class Axes
    {
        public Axes(int[] core, params int[] contexts)
        {
            if (contexts.Length == 0)
                throw new ArgumentException("A grid with no context samples nothing; run it whole.", nameof(contexts));
            Core = core;
            Contexts = contexts;
            var columns = core.Concat(contexts).Order().ToList();
            if (!columns.SequenceEqual(Enumerable.Range(0, columns.Count)))
                throw new ArgumentException(
                    $"The axes must name each column once: core [{string.Join(", ", core)}], "
                    + $"contexts [{string.Join(", ", contexts)}].");
        }

        public int[] Core { get; }

        public int[] Contexts { get; }

        public int Width => Core.Length + Contexts.Length;

        /// <summary>The core as one axis, then each context as its own.</summary>
        public IEnumerable<int[]> All => Contexts.Select(column => new[] { column }).Prepend(Core);
    }
}
