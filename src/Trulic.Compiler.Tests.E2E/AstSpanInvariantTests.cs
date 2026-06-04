using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Span invariants checked across the whole example + stdlib corpus (#335).
///
/// <para>
/// End-spans are populated at 100+ parser construction sites but only a handful
/// are individually asserted; a wrong <see cref="AstNode.Location"/> or
/// <see cref="AstNode.End"/> on a less-common node kind is invisible to
/// behavioural tests because nothing consumes that node's span yet. This walks
/// every node of every file and checks structural invariants plus a leaf-text
/// round-trip, so a mis-stamped span on <em>any</em> node kind fails here — the
/// class of bug review kept catching that hand-picked span tests missed.
/// </para>
/// </summary>
public class AstSpanInvariantTests
{
    private static readonly string ExamplesDir = Path.Combine(AppContext.BaseDirectory, "examples");
    private static readonly string StdlibDir = Path.Combine(AppContext.BaseDirectory, "stdlib");

    // A bare, simple identifier (not the `_` wildcard) whose source text must
    // equal the node's name exactly.
    private static readonly Regex SimpleName = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    [Fact]
    public void EveryParsedNode_HasAConsistentSpan()
    {
        var files = CorpusFiles();
        Assert.NotEmpty(files); // guard against a broken copy hiding a vacuous pass

        var violations = new List<string>();
        var filesChecked = 0;
        var nodesChecked = 0;

        foreach (var path in files)
        {
            var source = File.ReadAllText(path);
            var (module, diagnostics, _) = TrulicParser.TryParseWithLex(source);
            // Only assert over files that parse cleanly; parse-error coverage lives
            // in the negative/diagnostic suites.
            if (module is null || diagnostics.Any(d => d.Severity == Diagnostics.DiagnosticSeverity.Error))
                continue;

            filesChecked++;
            var name = Path.GetFileName(path);
            var lineStarts = LineStartOffsets(source);

            foreach (var node in Walk(module))
            {
                nodesChecked++;
                if (node.End is null)
                    continue; // sourceless synthetic nodes legitimately carry no end

                CheckNode(node, source, lineStarts, name, violations);
            }
        }

        Assert.True(filesChecked >= 3, $"expected to parse several corpus files, parsed {filesChecked}");
        Assert.True(nodesChecked > 500, $"expected to walk a substantial AST, walked {nodesChecked} nodes");
        Assert.True(
            violations.Count == 0,
            $"{violations.Count} span violation(s):\n  " + string.Join("\n  ", violations.Take(40)));
    }

    private static void CheckNode(
        AstNode node, string source, int[] lineStarts, string file, List<string> violations)
    {
        var start = node.Location;
        var end = node.End!;

        // 1. End is never positionally before the start.
        if (end.Line < start.Line || (end.Line == start.Line && end.Column < start.Column))
        {
            violations.Add($"{file}: {node.GetType().Name} end {Pos(end)} precedes start {Pos(start)}");
            return;
        }

        // 2. Both endpoints land inside the source.
        if (!InBounds(start, lineStarts, source.Length) || !InBounds(end, lineStarts, source.Length))
        {
            violations.Add($"{file}: {node.GetType().Name} span {Pos(start)}..{Pos(end)} out of bounds");
            return;
        }

        // 3. Leaf-text round-trip: the source the span covers must equal the
        //    lexeme the node was built from. This is what catches a start at the
        //    wrong token (table inputs) or an end past the token (a call's callee).
        var expected = LeafText(node);
        if (expected is null)
            return;

        var actual = Slice(source, lineStarts, start, end);
        if (!string.Equals(actual, expected, System.StringComparison.Ordinal))
        {
            violations.Add(
                $"{file}: {node.GetType().Name} at {Pos(start)}..{Pos(end)} spans \"{actual}\" but lexeme is \"{expected}\"");
        }
    }

    /// <summary>The exact source text a leaf node must span, or null if it isn't a checkable leaf.</summary>
    private static string? LeafText(AstNode node) => node switch
    {
        IdentifierExpr id when id.Name != "_" && SimpleName.IsMatch(id.Name) => id.Name,
        LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal or LiteralKind.HexByte or LiteralKind.Boolean } lit => lit.RawValue,
        // Non-generic type references span just the (possibly dotted) name; generic
        // ones include `<...>` whose source spacing the formatter may differ on.
        TypeRef { TypeArgs.Count: 0 } t => t.Name,
        _ => null,
    };

    // -------------------------------------------------------------------------
    // AST traversal (reflection over AstNode-typed children)
    // -------------------------------------------------------------------------

    private static IEnumerable<AstNode> Walk(AstNode root)
    {
        var stack = new Stack<AstNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            foreach (var child in ChildNodes(node))
                stack.Push(child);
        }
    }

    private static readonly Dictionary<System.Type, PropertyInfo[]> ChildProps = new();

    private static IEnumerable<AstNode> ChildNodes(AstNode node)
    {
        PropertyInfo[] props;
        lock (ChildProps)
        {
            if (!ChildProps.TryGetValue(node.GetType(), out props!))
            {
                props = node.GetType()
                    .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => typeof(AstNode).IsAssignableFrom(p.PropertyType) ||
                                typeof(IEnumerable<AstNode>).IsAssignableFrom(p.PropertyType))
                    .ToArray();
                ChildProps[node.GetType()] = props;
            }
        }

        foreach (var p in props)
        {
            var value = p.GetValue(node);
            if (value is AstNode child)
                yield return child;
            else if (value is IEnumerable<AstNode> children)
                foreach (var c in children)
                    yield return c;
        }
    }

    // -------------------------------------------------------------------------
    // Source-position helpers
    // -------------------------------------------------------------------------

    private static List<string> CorpusFiles()
    {
        var files = new List<string>();
        foreach (var dir in new[] { ExamplesDir, StdlibDir })
            if (Directory.Exists(dir))
                files.AddRange(Directory.GetFiles(dir, "*.trulic", SearchOption.AllDirectories));
        files.Sort(System.StringComparer.Ordinal);
        return files;
    }

    private static int[] LineStartOffsets(string source)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n')
                starts.Add(i + 1);
        return starts.ToArray();
    }

    private static bool InBounds(SourceLocation loc, int[] lineStarts, int length) =>
        loc.Line >= 1 && loc.Line <= lineStarts.Length && loc.Column >= 1 &&
        lineStarts[loc.Line - 1] + (loc.Column - 1) <= length;

    private static string Slice(string source, int[] lineStarts, SourceLocation start, SourceLocation end)
    {
        var startIdx = lineStarts[start.Line - 1] + (start.Column - 1);
        var endIdx = lineStarts[end.Line - 1] + (end.Column - 1);
        startIdx = System.Math.Clamp(startIdx, 0, source.Length);
        endIdx = System.Math.Clamp(endIdx, startIdx, source.Length);
        return source.Substring(startIdx, endIdx - startIdx);
    }

    private static string Pos(SourceLocation loc) => $"({loc.Line},{loc.Column})";
}
