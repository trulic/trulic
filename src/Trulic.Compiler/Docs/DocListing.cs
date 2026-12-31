using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Docs;

internal readonly record struct DocLexeme(TokenKind Kind, string Text, int Lines, int Spaces, bool Verification);

internal static class DocListing
{
    // A whole declaration can name a protected value in another declaration, including a verify input.
    // Until every token has a disclosure decision, withhold listings across that import closure.
    public static HashSet<string> Withheld(IReadOnlyList<BoundModule> modules, DocRedaction redaction, DecisionIndex? decisions = null)
    {
        var available = new HashSet<string>(modules.Select(m => m.Name), StringComparer.Ordinal);
        var blocked = new HashSet<string>(StringComparer.Ordinal);
        var importers = modules.SelectMany(m => m.Imports.Select(i => (i.Module, m.Name)))
            .ToLookup(item => item.Module, item => item.Name, StringComparer.Ordinal);
        var pending = new Queue<string>();
        foreach (var module in modules)
        {
            var tree = module.Syntax.SyntaxTree;
            if (tree.Diagnostics.Count > 0 || module.Imports.Any(i => !available.Contains(i.Module)) ||
                redaction.HasProtectedImplementation(module) ||
                tree.Root.DescendantNodesAndSelf().Any(node =>
                node.Kind == SyntaxKind.DecisionMarker && decisions?.Resolve(node) is not { Restricted: false } ||
                node.Kind == SyntaxKind.TagApplication &&
                (node.ChildToken(TokenKind.TypeIdentifier) is not { } name || redaction.Tags.Contains(TagBindings.Site(node, name.Value)))))
                pending.Enqueue(module.Name);
        }
        while (pending.Count > 0)
        {
            var name = pending.Dequeue();
            if (blocked.Add(name))
                foreach (var user in importers[name]) pending.Enqueue(user);
        }
        return blocked;
    }

    public static IReadOnlyList<DocLexeme>? Of(BoundDecl declaration)
    {
        if (declaration.Synthesized) return null;
        var tokens = new List<DocLexeme>();
        var end = 0;
        var verificationEnd = 0;
        var source = declaration.Syntax.Tree.Text;
        foreach (var token in declaration.Syntax.DescendantTokens())
        {
            if (token.Parent?.Kind is SyntaxKind.DecisionGroup or SyntaxKind.DecisionMarker) continue;
            if (token.Kind is TokenKind.DocComment or TokenKind.Newline or TokenKind.Eof) continue;
            var lines = 0;
            var spaces = 0;
            for (var i = end == 0 ? token.Span.Start : end; i < token.Span.Start; i++)
            {
                if (source[i] == '\n') { lines++; spaces = 0; }
                else if (source[i] is ' ' or '\t') spaces += source[i] == '\t' ? 4 : 1;
            }
            if (token.Parent is { Kind: SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock } block)
                verificationEnd = block.Span.End;
            tokens.Add(new DocLexeme(token.Kind, token.Text, Math.Min(lines, 2), spaces, token.Span.Start < verificationEnd));
            end = token.Span.End;
        }
        return tokens.Count == 0 ? null : tokens;
    }
}
