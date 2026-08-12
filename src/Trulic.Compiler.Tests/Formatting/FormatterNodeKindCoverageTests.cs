using System.Collections;
using System.IO;
using System.Reflection;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The convergence gate behind #440. The formatter's mutation shard scored
/// 46.88% with 296 of ~400 undetected mutants classified <c>NoCoverage</c> —
/// whole node kinds were never formatted by any test, so nothing about their
/// output could be wrong. A fixture list would fix that once; this gate fixes
/// it for every node kind added afterwards.
/// <para>
/// The axis is DERIVED from the AST catalog: every concrete
/// <see cref="AstNode"/> subtype must appear in the formatter's snapshot
/// corpus, or carry a reason in <see cref="NotProducedByTheParser"/>. Only one
/// side comes from reflection — the other is read out of the fixtures the
/// parser actually builds, so the two cannot drift together. A new declaration
/// kind, expression kind or statement kind fails this gate on the day it lands
/// rather than joining the untested majority.
/// </para>
/// <para>
/// Presence in the corpus means the builder WALKED the node; that its output
/// is right is pinned by the per-rule goldens
/// (<see cref="FormatterSnapshotTests"/>) and the round-trip
/// (<see cref="FormatterCorpusRoundTripTests"/>). The third member of the pair
/// is <see cref="NoCorpusOutput_FallsBackToTheUnsupportedNodeMarker"/>: a kind
/// present in the corpus but missing from the builder's switch renders as a
/// comment marker rather than source, and that must never reach a formatted
/// file.
/// </para>
/// </summary>
public class FormatterNodeKindCoverageTests
{
    /// <summary>
    /// AST node kinds no parse can produce, so no fixture can exercise them
    /// through <see cref="Formatter.Format(string, FormattingOptions?)"/>. Each
    /// entry names the reason, and
    /// <see cref="Residual_NamesOnlyKindsTheParserStillCannotProduce"/> asserts
    /// the reason is still true — an entry that starts being parseable stops
    /// being an excuse.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> NotProducedByTheParser =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BuiltInMarker"] = "synthesised by SymbolTable for a built-in type name; no source declares "
                + "one, so it never reaches a ModuleDecl the formatter prints",
        };

    [Fact]
    public void EveryAstNodeKind_IsExercisedByTheFormatterCorpus()
    {
        var covered = CorpusNodeKinds();

        // Non-vacuity: the walk must actually see the corpus. If the fixture
        // sweep or the reflective walk breaks, the covered set collapses and
        // this fails loudly instead of passing every kind vacuously.
        Assert.Contains("ModuleDecl", covered);
        Assert.Contains("MatchExpr", covered);
        Assert.Contains("TransitionArrow", covered);

        var unaccounted = ConcreteAstNodeTypes()
            .Select(t => t.Name)
            .Where(name => !covered.Contains(name) && !NotProducedByTheParser.ContainsKey(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(unaccounted.Count == 0,
            "AST node kind(s) never reach the formatter's snapshot corpus, so every character the "
            + "formatter would print for them is free to mutate undetected (#440). Add a fixture under "
            + "Formatting/Snapshots/ that contains one, or add an entry to NotProducedByTheParser with "
            + "the reason no parse can build it: " + string.Join(", ", unaccounted));
    }

    [Fact]
    public void Residual_NamesOnlyKindsTheParserStillCannotProduce()
    {
        var covered = CorpusNodeKinds();
        var known = ConcreteAstNodeTypes().Select(t => t.Name).ToHashSet(StringComparer.Ordinal);

        var stale = NotProducedByTheParser.Keys
            .Where(name => covered.Contains(name) || !known.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(stale.Count == 0,
            "Residual names AST node kind(s) that no longer need excusing — the corpus now covers them, "
            + "or they no longer exist: " + string.Join(", ", stale));
    }

    /// <summary>
    /// The builder answers an unknown node kind with a comment marker rather
    /// than source text (<c>/* unsupported expr: … */</c>). That is the right
    /// shape for a fallback — it cannot be mistaken for a formatted construct —
    /// but a marker in a formatted FILE is source the compiler will not read
    /// back, so no corpus fixture may produce one at any layout.
    /// </summary>
    [Fact]
    public void NoCorpusOutput_FallsBackToTheUnsupportedNodeMarker()
    {
        foreach (var relative in FormatterCorpus.RelativeInputs())
        {
            var source = File.ReadAllText(FormatterCorpus.InputPath(relative));
            foreach (var style in Enum.GetValues<IndentStyle>())
            {
                var output = Formatter.FormatOrThrow(source, new FormattingOptions(40, style));
                Assert.DoesNotContain("/* unsupported", output, StringComparison.Ordinal);
            }
        }
    }

    // ---- The corpus side: node kinds the parser builds from the fixtures ----

    private static HashSet<string> CorpusNodeKinds()
    {
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        var fixtures = FormatterCorpus.RelativeInputs().ToList();
        Assert.NotEmpty(fixtures);

        foreach (var relative in fixtures)
        {
            var source = File.ReadAllText(FormatterCorpus.InputPath(relative));
            Collect(FormatterCorpus.Parse(source, relative), kinds, new HashSet<AstNode>(ReferenceComparer.Instance));
        }
        return kinds;
    }

    // A reflective walk over every AST-typed property, so a node kind reachable
    // only through a newly added edge is seen without teaching this test the
    // edge. AstWalk.Children is deliberately not used: it enumerates the
    // expression/statement interior a BINDER cares about, while the formatter
    // prints declarations, trivia holders and specification blocks too.
    private static void Collect(AstNode node, HashSet<string> kinds, HashSet<AstNode> seen)
    {
        if (!seen.Add(node))
            return;
        kinds.Add(node.GetType().Name);

        foreach (var property in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0)
                continue;
            var value = property.GetValue(node);
            switch (value)
            {
                case AstNode child:
                    Collect(child, kinds, seen);
                    break;
                case IEnumerable items and not string:
                    foreach (var item in items)
                        if (item is AstNode element)
                            Collect(element, kinds, seen);
                    break;
                default:
                    break;
            }
        }
    }

    private static IEnumerable<Type> ConcreteAstNodeTypes() =>
        typeof(AstNode).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(AstNode).IsAssignableFrom(t));

    // Reference identity, not record value equality: two structurally equal
    // nodes are two nodes, and a value-equality visited-set would prune the
    // second one's subtree.
    private sealed class ReferenceComparer : IEqualityComparer<AstNode>
    {
        public static readonly ReferenceComparer Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
