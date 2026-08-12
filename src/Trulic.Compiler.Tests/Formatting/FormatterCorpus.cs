using System.Collections;
using System.IO;
using System.Reflection;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The formatter's snapshot corpus: every <c>*.input.trulic</c> under
/// <c>Formatting/Snapshots/</c>, plus the parse of each one. Three gates read
/// this same corpus: the per-rule golden
/// (<see cref="FormatterSnapshotTests"/>), the round-trip
/// (<see cref="FormatterCorpusRoundTripTests"/>) and the node-kind convergence
/// gate (<see cref="FormatterNodeKindCoverageTests"/>). A fixture added for one
/// gate is thus exercised by all three.
/// </summary>
internal static class FormatterCorpus
{
    public static string SnapshotsDir =>
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Formatting", "Snapshots");

    /// <summary>Every fixture's path, relative to <see cref="SnapshotsDir"/>.</summary>
    public static IEnumerable<string> RelativeInputs()
    {
        var dir = SnapshotsDir;
        if (!Directory.Exists(dir))
            yield break;
        foreach (var input in Directory.GetFiles(dir, "*.input.trulic", SearchOption.AllDirectories)
                     .OrderBy(f => f, StringComparer.Ordinal))
        {
            yield return Path.GetRelativePath(dir, input);
        }
    }

    public static string InputPath(string relativeInput) => Path.Combine(SnapshotsDir, relativeInput);

    public static string ExpectedPath(string relativeInput)
    {
        var input = InputPath(relativeInput);
        return string.Concat(input.AsSpan(0, input.Length - ".input.trulic".Length), ".expected.trulic");
    }

    /// <summary>
    /// Parses a fixture, failing the calling test on any lex/parse error — a
    /// fixture the parser cannot read would silently contribute no node kinds
    /// to the convergence gate.
    /// </summary>
    public static ModuleDecl Parse(string source, string what)
    {
        var lex = Lexer.Tokenize(source);
        Assert.True(lex.Diagnostics.Count == 0,
            $"{what} does not lex cleanly: "
            + (lex.Diagnostics.Count > 0 ? lex.Diagnostics[0].Message : string.Empty));

        var (module, diagnostics) = Compiler.Syntax.Parsing.Parser.ParseModule(lex.Tokens);
        Assert.True(module is not null && diagnostics.Count == 0,
            $"{what} does not parse cleanly: "
            + (diagnostics.Count > 0 ? diagnostics[0].Message : string.Empty));
        return module!;
    }

    /// <summary>
    /// One parsed node of each AST kind the corpus contains, keyed by the
    /// kind's type name. <see cref="FormatterNodeKindCoverageTests"/> gates that
    /// this covers every concrete <see cref="AstNode"/> subtype. A caller that
    /// needs a specimen of a kind can thus take it from here.
    /// </summary>
    public static IReadOnlyDictionary<string, AstNode> NodesByKind()
    {
        var specimens = new Dictionary<string, AstNode>(StringComparer.Ordinal);
        var fixtures = RelativeInputs().ToList();
        Assert.NotEmpty(fixtures);

        foreach (var relative in fixtures)
        {
            var source = File.ReadAllText(InputPath(relative));
            foreach (var node in Walk(Parse(source, relative)))
                specimens.TryAdd(node.GetType().Name, node);
        }
        return specimens;
    }

    /// <summary>
    /// Every node of a tree, the root included. This is a reflective walk over
    /// the AST-typed properties. A node reachable only through a newly added
    /// edge is thus seen, without teaching the caller the edge.
    /// </summary>
    public static IEnumerable<AstNode> Walk(AstNode root)
    {
        // Reference identity, not record value equality: two structurally equal
        // nodes are two nodes, and a value-equality visited set would prune the
        // second one's subtree.
        var seen = new HashSet<AstNode>(ReferenceComparer.Instance);
        var pending = new Stack<AstNode>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (!seen.Add(node))
                continue;
            yield return node;

            foreach (var property in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetIndexParameters().Length != 0)
                    continue;
                switch (property.GetValue(node))
                {
                    case AstNode child:
                        pending.Push(child);
                        break;
                    case IEnumerable items and not string:
                        foreach (var item in items)
                            if (item is AstNode element)
                                pending.Push(element);
                        break;
                    default:
                        break;
                }
            }
        }
    }

    /// <summary>Reference identity, not record value equality. Two structurally
    /// equal nodes are two nodes.</summary>
    public sealed class ReferenceComparer : IEqualityComparer<AstNode>
    {
        public static readonly ReferenceComparer Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
