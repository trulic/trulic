using System.IO;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The convergence gate for formatter node-kind coverage. A fixture list covers
/// the node kinds that exist today. This gate covers each node kind added
/// afterwards.
/// <para>
/// The axis is DERIVED from the AST catalog. Every concrete
/// <see cref="AstNode"/> subtype must appear in the formatter's snapshot
/// corpus, or carry a reason in <see cref="NotProducedByTheParser"/>. Only one
/// side comes from reflection. The other side is read from the fixtures the
/// parser builds, thus the two cannot drift together. A new declaration,
/// expression or statement kind fails this gate on the day it lands.
/// </para>
/// <para>
/// Presence in the corpus means a PARSE of a fixture builds the node. The
/// formatter is thus given one. The per-rule goldens
/// (<see cref="FormatterSnapshotTests"/>) and the round-trip
/// (<see cref="FormatterCorpusRoundTripTests"/>) pin that the builder walks it,
/// and prints it correctly.
/// <see cref="NoCorpusOutput_FallsBackToTheUnsupportedNodeMarker"/> covers the
/// last case. A kind in the corpus, but missing from the builder's switch,
/// renders as a comment marker. That marker must never reach a formatted file.
/// </para>
/// </summary>
public class FormatterNodeKindCoverageTests
{
    /// <summary>
    /// AST node kinds no parse can produce, so no fixture can exercise them
    /// through <see cref="Formatter.Format(string, FormattingOptions?)"/>. Each
    /// entry names the reason.
    /// <see cref="Residual_NamesOnlyKindsTheParserStillCannotProduce"/> asserts
    /// the reason is still true. An entry that starts being parseable stops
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

        // Non-vacuity: the walk must actually see the corpus. A broken fixture
        // sweep, or a broken reflective walk, collapses the covered set. This
        // then fails loudly, rather than passing every kind vacuously.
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
    /// shape for a fallback. Nobody can mistake it for a formatted construct.
    /// But a marker in a formatted FILE is source the compiler will not read
    /// back. No corpus fixture may thus produce one at any layout.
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

    // FormatterCorpus.NodesByKind walks every AST-typed property. A node kind
    // reachable only through a newly added edge is thus seen, without teaching
    // this test the edge. AstWalk.Children is deliberately not used. It
    // enumerates the expression and statement interior a BINDER cares about.
    // The formatter also prints declarations, trivia holders and specification
    // blocks.
    private static HashSet<string> CorpusNodeKinds() =>
        FormatterCorpus.NodesByKind().Keys.ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<Type> ConcreteAstNodeTypes() =>
        typeof(AstNode).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(AstNode).IsAssignableFrom(t));
}
