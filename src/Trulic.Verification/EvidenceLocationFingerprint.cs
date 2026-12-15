using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Verification;

internal static class EvidenceLocationFingerprint
{
    public static ulong Compute(IReadOnlyList<ModuleDecl> modules) =>
        Compute(HirBinder.Bind(modules));

    public static ulong Compute(IReadOnlyList<BoundModule> modules)
    {
        var text = new StringBuilder();
        foreach (var module in modules)
        {
            text.Append(module.Name).Append('{');
            var spans = new SortedSet<(int Line, int Column, int EndLine, int EndColumn)>();
            if (module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax)
                Add(syntax.Location, null, spans);
            foreach (var import in module.Imports)
                Collect(import, spans);
            foreach (var declaration in module.Declarations)
                Collect(declaration, spans);
            Write(spans, text);
            text.Append('}');
        }
        return LogicHasher.XxHash64(Encoding.UTF8.GetBytes(text.ToString()));
    }

    public static ulong Of(BoundNode node)
    {
        var spans = new SortedSet<(int Line, int Column, int EndLine, int EndColumn)>();
        Collect(node, spans);
        var text = new StringBuilder();
        Write(spans, text);
        return LogicHasher.XxHash64(Encoding.UTF8.GetBytes(text.ToString()));
    }

    private static void Collect(BoundNode root, SortedSet<(int Line, int Column, int EndLine, int EndColumn)> spans)
    {
        var pending = new Stack<BoundNode>();
        var scratch = new List<BoundNode>(8);
        pending.Push(root);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (!node.Synthesized && node is not (BoundConversion or BoundLanding or BoundPresentRead))
                Add(node.Location, node.End, spans);
            if (node is BoundTransitions transitions)
                Add(transitions.InitSite, null, spans);
            scratch.Clear();
            HirWalk.AppendChildren(node, scratch);
            if (node is BoundCall { Receiver: { } receiver })
                scratch.Add(receiver);
            for (var i = scratch.Count - 1; i >= 0; i--)
                pending.Push(scratch[i]);
        }
    }

    private static void Add(
        SourceLocation start, SourceLocation? end,
        SortedSet<(int Line, int Column, int EndLine, int EndColumn)> spans)
    {
        if (start.Line <= 0 && start.Column <= 0)
            return;
        spans.Add((start.Line, start.Column, end?.Line ?? 0, end?.Column ?? 0));
    }

    private static void Write(SortedSet<(int Line, int Column, int EndLine, int EndColumn)> spans, StringBuilder text)
    {
        foreach (var (line, col, endLine, endCol) in spans)
            text.Append(line).Append(':').Append(col).Append('-').Append(endLine).Append(':').Append(endCol).Append(';');
    }
}
