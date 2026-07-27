using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Characterization and equivalence tests for the transitive fold behind
/// <see cref="LogicHasher.ComputeTargetHashes"/> (#362).
/// <para>
/// The fold condenses the reference graph into strongly-connected components
/// and evaluates each component's closure once instead of re-walking the graph
/// per declaration. Its output keys the #207 proof cache and #276's
/// affected-target selection, so it is an ABI surface: the values must not
/// move. These tests hold that bar three ways —
/// </para>
/// <list type="number">
///   <item>exact golden hashes for representative graph shapes (chain, diamond,
///   cycle, self-loop, disconnected, dense, single, empty), so any drift in
///   closure membership or fold order is a literal-value failure;</item>
///   <item><see cref="NaiveTransitiveHashes"/>, a per-node reachability walk
///   kept here as the reference definition of the hash, asserted equal to the
///   shipped fold over every shape, over deterministically-generated random DAGs
///   and cyclic graphs, and end-to-end over real Trulic module sets;</item>
///   <item>scale guards that are structural rather than timed — a 50k-node
///   cycle proves the SCC pass is iterative (a recursive Tarjan overflows), and
///   a deep chain proves the pass is tractable at a size where the per-node walk
///   is not.</item>
/// </list>
/// </summary>
public class LogicHasherTransitiveFoldTests
{
    // -----------------------------------------------------------------
    // Reference implementation: the per-node transitive walk. This is the
    // *definition* of a declaration's transitive Logic Hash — collect the
    // reachable closure (including the node itself), then fold the closure's
    // own-hashes in Ordinal name order seeded from 0. The shipped fold shares
    // work across the graph but must agree with this value for value.
    // -----------------------------------------------------------------
    private static Dictionary<string, ulong> NaiveTransitiveHashes(
        Dictionary<string, ulong> ownHash,
        Dictionary<string, HashSet<string>> refs)
    {
        var result = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var start in ownHash.Keys)
        {
            var reachable = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<string>();
            stack.Push(start);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (!reachable.Add(node)) continue;
                if (refs.TryGetValue(node, out var edges))
                    foreach (var edge in edges)
                        stack.Push(edge);
            }

            var acc = 0UL;
            foreach (var node in reachable.OrderBy(n => n, StringComparer.Ordinal))
                if (ownHash.TryGetValue(node, out var h))
                    acc = LogicHasher.Combine(acc, h);
            result[start] = acc;
        }
        return result;
    }

    // Own-hashes are derived from the node name so the goldens below depend
    // only on the fold (closure membership + order), never on AST shape.
    private static ulong OwnHashOf(string name) =>
        LogicHasher.XxHash64(Encoding.UTF8.GetBytes(name));

    /// <summary>
    /// Build the (ownHash, refs) pair the fold consumes from an adjacency
    /// description. Every edge target is also a node, mirroring the invariant
    /// <see cref="LogicHasher.BuildReferenceGraph"/> guarantees.
    /// <para>
    /// Nodes are inserted in reverse of the order written below, so dictionary
    /// enumeration order never coincides with Ordinal name order. The fold has
    /// to sort to reach the goldens — dropping that sort is then a test failure
    /// rather than a coincidence.
    /// </para>
    /// </summary>
    private static (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs)
        Graph(params (string Node, string[] Edges)[] adjacency)
    {
        var ownHash = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var refs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (node, edges) in adjacency.Reverse())
        {
            ownHash[node] = OwnHashOf(node);
            refs[node] = new HashSet<string>(edges, StringComparer.Ordinal);
        }
        return (ownHash, refs);
    }

    private static Dictionary<string, ulong> Fold(
        (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs) graph) =>
        LogicHasher.TransitiveHashes(graph.OwnHash, graph.Refs);

    // -----------------------------------------------------------------
    // Golden shapes. Each literal is the value the per-node reference walk
    // produces; `..._MatchesNaiveReference` below re-derives every one of them
    // from NaiveTransitiveHashes, so the two never silently drift together.
    // -----------------------------------------------------------------

    private static (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs)
        ShapeOf(string shape) => shape switch
        {
            "empty" => Graph(),
            "single" => Graph(("A", [])),
            "self-loop" => Graph(("A", ["A"])),
            "chain" => Graph(("A", ["B"]), ("B", ["C"]), ("C", ["D"]), ("D", [])),
            "diamond" => Graph(("A", ["B", "C"]), ("B", ["D"]), ("C", ["D"]), ("D", [])),
            "two-cycle" => Graph(("A", ["B"]), ("B", ["A"])),
            "cycle-with-tail" => Graph(("A", ["B"]), ("B", ["C"]), ("C", ["A", "D"]), ("D", [])),
            "disconnected" => Graph(("A", ["B"]), ("B", []), ("C", ["D"]), ("D", [])),
            "dense" => Graph(
                ("A", ["B", "C", "D", "E"]),
                ("B", ["A", "C", "D", "E"]),
                ("C", ["A", "B", "D", "E"]),
                ("D", ["A", "B", "C", "E"]),
                ("E", ["A", "B", "C", "D"])),
            "into-cycle" => Graph(
                ("A", ["B", "C"]), ("B", ["D"]), ("C", ["D"]), ("D", ["E"]), ("E", ["D"])),
            _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "unknown shape"),
        };

    [Fact]
    public void EmptyGraph_YieldsEmptyMap()
    {
        Assert.Empty(Fold(ShapeOf("empty")));
    }

    [Theory]
    // Single node: closure is {A}, so the hash is Combine(0, own(A)).
    [InlineData("single", "A", 0x6ACF88C2DCBF75F6UL)]
    // A self-edge adds nothing: the closure is still {A}, so the value is
    // identical to "single".
    [InlineData("self-loop", "A", 0x6ACF88C2DCBF75F6UL)]
    // Chain A->B->C->D: each node folds its own suffix of the chain.
    [InlineData("chain", "A", 0x6830C5535DB1A161UL)]
    [InlineData("chain", "B", 0xF23A6A20703B2CCDUL)]
    [InlineData("chain", "C", 0x6969BAA549F95AEBUL)]
    [InlineData("chain", "D", 0xCB0CAF402F1138A8UL)]
    // Diamond A->{B,C}->D: A folds all four (== chain/A, same closure), B and C
    // each fold themselves plus the shared sink D.
    [InlineData("diamond", "A", 0x6830C5535DB1A161UL)]
    [InlineData("diamond", "B", 0x4E78F0BD9D813EA7UL)]
    [InlineData("diamond", "C", 0x6969BAA549F95AEBUL)]
    [InlineData("diamond", "D", 0xCB0CAF402F1138A8UL)]
    // A<->B is one SCC: both members share the closure {A, B} and one value.
    [InlineData("two-cycle", "A", 0xF9A5B87705AAEF54UL)]
    [InlineData("two-cycle", "B", 0xF9A5B87705AAEF54UL)]
    // A->B->C->A with C->D: the cycle members all fold {A,B,C,D}; D folds {D}.
    [InlineData("cycle-with-tail", "A", 0x6830C5535DB1A161UL)]
    [InlineData("cycle-with-tail", "B", 0x6830C5535DB1A161UL)]
    [InlineData("cycle-with-tail", "C", 0x6830C5535DB1A161UL)]
    [InlineData("cycle-with-tail", "D", 0xCB0CAF402F1138A8UL)]
    // Two disjoint components: neither sees the other.
    [InlineData("disconnected", "A", 0xF9A5B87705AAEF54UL)]
    [InlineData("disconnected", "B", 0xE2DFAF030F325793UL)]
    [InlineData("disconnected", "C", 0x6969BAA549F95AEBUL)]
    [InlineData("disconnected", "D", 0xCB0CAF402F1138A8UL)]
    // Complete digraph on five nodes: one SCC, every member folds all five.
    [InlineData("dense", "A", 0xC7849ADB36120990UL)]
    [InlineData("dense", "C", 0xC7849ADB36120990UL)]
    [InlineData("dense", "E", 0xC7849ADB36120990UL)]
    // A DAG feeding a cycle: A absorbs the whole D<->E component, so it folds
    // all five (== dense); D and E share the component's value.
    [InlineData("into-cycle", "A", 0xC7849ADB36120990UL)]
    [InlineData("into-cycle", "B", 0xF64CE72FBB9BC342UL)]
    [InlineData("into-cycle", "D", 0x77C1EC41CC6CA713UL)]
    [InlineData("into-cycle", "E", 0x77C1EC41CC6CA713UL)]
    public void GraphShape_ProducesGoldenHash(string shape, string node, ulong expected)
    {
        var actual = Fold(ShapeOf(shape))[node];
        Assert.True(expected == actual, $"{shape}/{node}: expected 0x{expected:X16}, got 0x{actual:X16}");
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("single")]
    [InlineData("self-loop")]
    [InlineData("chain")]
    [InlineData("diamond")]
    [InlineData("two-cycle")]
    [InlineData("cycle-with-tail")]
    [InlineData("disconnected")]
    [InlineData("dense")]
    [InlineData("into-cycle")]
    public void GraphShape_MatchesNaiveReference(string shape)
    {
        var graph = ShapeOf(shape);
        AssertMapsEqual(NaiveTransitiveHashes(graph.OwnHash, graph.Refs), Fold(graph));
    }

    // -----------------------------------------------------------------
    // Randomized equivalence. Deterministic seeds only — the generated graph
    // set is identical on every machine and every run.
    // -----------------------------------------------------------------

    /// <summary>
    /// Deterministic 64-bit xorshift. <see cref="Random"/> is avoided so the
    /// generated corpus cannot shift with a runtime change to its algorithm.
    /// </summary>
    private sealed class Xorshift(ulong seed)
    {
        private ulong _state = seed == 0 ? 0x9E3779B97F4A7C15UL : seed;

        public ulong Next()
        {
            _state ^= _state << 13;
            _state ^= _state >> 7;
            _state ^= _state << 17;
            return _state;
        }

        public int Next(int exclusiveUpperBound) => (int)(Next() % (ulong)exclusiveUpperBound);

        /// <summary>True with probability <paramref name="percent"/>/100.</summary>
        public bool Chance(int percent) => Next(100) < percent;
    }

    private static (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs)
        RandomGraph(ulong seed, int nodeCount, int edgePercent, bool acyclic)
    {
        var rng = new Xorshift(seed);
        // Zero-padded so Ordinal name order matches numeric order, keeping the
        // generated graphs readable when a failure prints them.
        var names = Enumerable.Range(0, nodeCount).Select(i => "N" + i.ToString("D4")).ToArray();

        var ownHash = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var refs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        // Inserted descending, so enumeration order never matches Ordinal order.
        for (var i = nodeCount - 1; i >= 0; i--)
        {
            ownHash[names[i]] = OwnHashOf(names[i]);
            refs[names[i]] = new HashSet<string>(StringComparer.Ordinal);
        }

        for (var i = 0; i < nodeCount; i++)
            for (var j = 0; j < nodeCount; j++)
            {
                // An acyclic graph only admits forward edges; the cyclic corpus
                // admits every pair, self-edges included.
                if (acyclic && j <= i) continue;
                if (rng.Chance(edgePercent)) refs[names[i]].Add(names[j]);
            }

        return (ownHash, refs);
    }

    public static TheoryData<ulong, int, int, bool> RandomGraphCases()
    {
        var data = new TheoryData<ulong, int, int, bool>();
        // A fixed sweep: sizes spanning the bitset word boundary (64), sparse
        // through dense edge densities, both DAG and cycle-admitting.
        int[] sizes = [1, 2, 5, 17, 63, 64, 65, 100];
        int[] densities = [2, 10, 35, 80];
        ulong seed = 0x1234_5678_9ABC_DEF0UL;
        foreach (var size in sizes)
            foreach (var density in densities)
                foreach (var acyclic in new[] { true, false })
                {
                    data.Add(seed, size, density, acyclic);
                    seed = seed * 6364136223846793005UL + 1442695040888963407UL;
                }
        return data;
    }

    [Theory]
    [MemberData(nameof(RandomGraphCases))]
    public void RandomGraph_MatchesNaiveReference(ulong seed, int nodeCount, int edgePercent, bool acyclic)
    {
        var graph = RandomGraph(seed, nodeCount, edgePercent, acyclic);
        AssertMapsEqual(NaiveTransitiveHashes(graph.OwnHash, graph.Refs), Fold(graph));
    }

    // -----------------------------------------------------------------
    // End-to-end equivalence over real module sets.
    // -----------------------------------------------------------------

    private static List<ModuleDecl> Parse(params string[] sources) =>
        sources.Select(TrulicParser.Parse).ToList();

    /// <summary>
    /// A mutually-referencing type pair (the cycle the condensation exists for),
    /// a cross-module reference chain, a shared type sink, and an unrelated
    /// island — the closure shapes expressed in real Trulic.
    /// </summary>
    private static List<ModuleDecl> Corpus() => Parse(
        """
        module Corpus.Core
        shape Money {
          Amount: Integer
        }
        entity Account {
          Id: Uuid
          Balance: Integer
          check Balance >= 0 rejects AccountError
        }
        error AccountError { Negative }
        pure Origin(): Integer { return 0; }
        """,
        """
        module Corpus.Graph
        shape Parent {
          Label: String
          Child: Child
        }
        shape Child {
          Label: String
          Owner: Parent
        }
        """,
        """
        module Corpus.Rules
        import Corpus.Core
        pure Balance(a: Account): Integer { return a.Balance; }
        pure Baseline(): Integer { return Origin(); }
        """,
        """
        module Corpus.Report
        import Corpus.Rules
        import Corpus.Core
        pure Summarize(a: Account): Integer { return Balance(a) + Baseline(); }
        pure Island(n: Integer): Integer { return n; }
        """);

    [Fact]
    public void ComputeTargetHashes_MatchesNaiveReference_OverMultiModuleCorpus()
    {
        var modules = Corpus();
        var (ownHash, refs) = LogicHasher.BuildReferenceGraph(modules);

        // Materialized rather than downcast: ComputeTargetHashes is declared to
        // return IReadOnlyDictionary, so a cast would couple this test to the
        // concrete type it happens to return today.
        var actual = LogicHasher.ComputeTargetHashes(modules)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

        AssertMapsEqual(NaiveTransitiveHashes(ownHash, refs), actual);
    }

    [Fact]
    public void BuildReferenceGraph_OwnHashAndRefs_CoverTheSameDeclarations()
    {
        // The fold drops an edge whose target has no own-hash, while the
        // reference walk would traverse through it. The two agree only because
        // BuildReferenceGraph keys both maps identically and every edge target
        // is itself a declaration — pinned here so a future change to the graph
        // builder cannot quietly break that precondition.
        var (ownHash, refs) = LogicHasher.BuildReferenceGraph(Corpus());

        Assert.Equal(
            ownHash.Keys.OrderBy(k => k, StringComparer.Ordinal),
            refs.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var (source, edges) in refs)
            foreach (var edge in edges)
                Assert.True(ownHash.ContainsKey(edge), $"{source} -> {edge} has no own-hash");
    }

    [Fact]
    public void ComputeTargetHashes_MutuallyReferencingTypes_ShareOneClosure()
    {
        var hashes = LogicHasher.ComputeTargetHashes(Corpus());

        // Parent and Child reference each other, so they are one SCC and fold
        // the identical closure {Parent, Child}.
        Assert.Equal(hashes["Corpus.Graph.Parent"], hashes["Corpus.Graph.Child"]);
        // Island reaches nothing, so it cannot collide with the SCC's value.
        Assert.NotEqual(hashes["Corpus.Graph.Parent"], hashes["Corpus.Report.Island"]);
        // Summarize reaches across two modules into Core; it is not in the SCC.
        Assert.NotEqual(hashes["Corpus.Report.Summarize"], hashes["Corpus.Rules.Balance"]);
    }

    [Fact]
    public void BuildReferenceGraph_NullModules_Throws()
    {
        var ex = Assert.Throws<ArgumentNullException>(() => LogicHasher.BuildReferenceGraph(null!));
        Assert.Equal("modules", ex.ParamName);
    }

    [Fact]
    public void ComputeTargetHashes_NullModules_ThrowsThroughBuildReferenceGraph()
    {
        // ComputeTargetHashes carries no null guard of its own — it delegates to
        // BuildReferenceGraph, whose guard must therefore surface the same
        // exception and parameter name at the public entry point.
        var ex = Assert.Throws<ArgumentNullException>(() => LogicHasher.ComputeTargetHashes(null!));
        Assert.Equal("modules", ex.ParamName);
    }

    // -----------------------------------------------------------------
    // Scale guards. Structural, not timed: they assert the pass survives sizes
    // the per-declaration walk could not, without asserting a wall clock.
    // -----------------------------------------------------------------

    [Fact]
    public void LargeCycle_IsOneComponent_AndDoesNotOverflowTheStack()
    {
        // One 50k-node cycle drives the SCC pass to depth 50000. A recursive
        // Tarjan overflows here; the iterative one must not. Every member shares
        // the single closure, so the whole graph folds once.
        const int n = 50_000;
        var names = Enumerable.Range(0, n).Select(i => "N" + i.ToString("D5")).ToArray();
        var ownHash = new Dictionary<string, ulong>(StringComparer.Ordinal);
        var refs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        for (var i = 0; i < n; i++)
        {
            ownHash[names[i]] = OwnHashOf(names[i]);
            refs[names[i]] = new HashSet<string>(StringComparer.Ordinal) { names[(i + 1) % n] };
        }

        var actual = LogicHasher.TransitiveHashes(ownHash, refs);

        // The expected value is the closure fold in Ordinal order — here, every
        // node exactly once, ascending.
        var expected = 0UL;
        for (var i = 0; i < n; i++) expected = LogicHasher.Combine(expected, ownHash[names[i]]);

        Assert.Equal(n, actual.Count);
        Assert.All(actual.Values, v => Assert.Equal(expected, v));
    }

    [Fact]
    public void DeepChain_MatchesNaiveReference_AndScalesPastIt()
    {
        // At n=400 the per-node walk is still affordable, so equivalence is
        // checked directly against it.
        var small = Chain(400);
        AssertMapsEqual(NaiveTransitiveHashes(small.OwnHash, small.Refs), Fold(small));

        // At n=8000 the per-node walk would re-traverse and re-sort ~32M nodes;
        // the shared fold must still complete. The tail of the chain is checked
        // against its closed form (the last node folds only itself).
        var large = Chain(8000);
        var hashes = Fold(large);
        Assert.Equal(8000, hashes.Count);
        Assert.Equal(
            LogicHasher.Combine(0UL, large.OwnHash["N7999"]),
            hashes["N7999"]);

        static (Dictionary<string, ulong> OwnHash, Dictionary<string, HashSet<string>> Refs) Chain(int n)
        {
            var names = Enumerable.Range(0, n).Select(i => "N" + i.ToString("D4")).ToArray();
            var ownHash = new Dictionary<string, ulong>(StringComparer.Ordinal);
            var refs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            for (var i = 0; i < n; i++)
            {
                ownHash[names[i]] = OwnHashOf(names[i]);
                refs[names[i]] = i + 1 < n
                    ? new HashSet<string>(StringComparer.Ordinal) { names[i + 1] }
                    : new HashSet<string>(StringComparer.Ordinal);
            }
            return (ownHash, refs);
        }
    }

    private static void AssertMapsEqual(
        Dictionary<string, ulong> expected,
        Dictionary<string, ulong> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (key, value) in expected)
        {
            Assert.True(actual.TryGetValue(key, out var got), $"missing key '{key}'");
            Assert.True(value == got, $"'{key}': expected 0x{value:X16}, got 0x{got:X16}");
        }
    }
}
