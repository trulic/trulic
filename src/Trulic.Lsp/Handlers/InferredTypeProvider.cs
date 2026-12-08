using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Lsp.Handlers;

public sealed record LetTypeHint(int Line, int Column, string Label);

public sealed record RedundantAnnotation(int Line, int Column, int EndLine, int EndColumn, string Type);

public static class InferredTypeProvider
{
    public static HoverResult? HoverAt(TrulicWorkspace workspace, string uri, int line, int column) =>
        workspace.ReadTyped<HoverResult>(uri, (module, analysis) =>
        {
            var typed = analysis.Typed;
            AstNode? found = null;
            foreach (var root in ExpressionRootEnumerator.Enumerate(module))
                found = Innermost(root.Node, typed, line, column) ?? found;
            foreach (var pattern in module.Declarations.SelectMany(TransitionPatterns.AllPatterns))
                found = Innermost(pattern, typed, line, column) ?? found;
            if (found is null || typed.TypeOf(found) is not { } type) return null;
            var text = InferredTypes.Spell(type);
            return new HoverResult(found switch
            {
                LetStatement let => $"```trulic\nlet {Written(workspace, uri, let) ?? let.Name}: {text}\n```",
                LambdaExpr lambda when type.TypeArguments.Count == 2 =>
                    $"```trulic\n({TokenAt(workspace.GetTokens(uri), lambda.Location)?.Value ?? lambda.Parameter}: "
                    + $"{InferredTypes.Spell(type.TypeArguments[0])}) => {InferredTypes.Spell(type.TypeArguments[1])}\n```",
                _ => $"```trulic\n{text}\n```",
            });
        });

    public static IReadOnlyList<LetTypeHint> LetHints(TrulicWorkspace workspace, string uri) =>
        workspace.ReadTyped(uri, (module, analysis) =>
        {
            var tokens = workspace.GetTokens(uri);
            var hints = new List<LetTypeHint>();
            foreach (var (let, type) in InferredTypes.Unannotated(module, analysis.Typed))
                if (NameToken(tokens, let) is { } name)
                    hints.Add(new LetTypeHint(name.Line, name.EndColumn, ": " + InferredTypes.Spell(type)));
            return hints;
        }) ?? [];

    public static IReadOnlyList<RedundantAnnotation> RedundantAnnotations(TrulicWorkspace workspace, string uri) =>
        workspace.ReadTyped(uri, (module, analysis) =>
        {
            var tokens = workspace.GetTokens(uri);
            var spans = new List<RedundantAnnotation>();
            foreach (var let in InferredTypes.RedundantAnnotations(module, analysis))
            {
                if (NameToken(tokens, let) is not { } name) continue;
                var index = IndexOf(tokens, name) + 1;
                if (index >= tokens.Count || tokens[index].Kind != TokenKind.Colon) continue;
                var last = index;
                while (last + 1 < tokens.Count && tokens[last + 1].Kind is not (TokenKind.Equals or TokenKind.Newline or TokenKind.Eof))
                    last++;
                spans.Add(new RedundantAnnotation(
                    tokens[index].Line, tokens[index].Column, tokens[last].EndLine, tokens[last].EndColumn,
                    let.TypeAnnotation!.Format()));
            }
            return spans;
        }) ?? [];

    private static AstNode? Innermost(AstNode node, TypedModule typed, int line, int column)
    {
        var contains = Contains(node, line, column);
        if (node.End is not null && !contains) return null;
        foreach (var child in AstWalk.Children(node))
            if (Innermost(child, typed, line, column) is { } inner)
                return inner;
        // A call head can have no type entry; its missing answer must not inherit the call's type.
        return contains && (typed.TryGetType(node, out _) || node is IdentifierExpr or QualifiedIdentifierExpr)
            ? node : null;
    }

    private static bool Contains(AstNode node, int line, int column)
    {
        if (node.End is not { } end) return false;
        var start = node.Location;
        var afterStart = line > start.Line || (line == start.Line && column >= start.Column);
        var beforeEnd = line < end.Line || (line == end.Line && column < end.Column);
        return afterStart && beforeEnd;
    }

    private static string? Written(TrulicWorkspace workspace, string uri, LetStatement let) =>
        NameToken(workspace.GetTokens(uri), let)?.Value;

    private static Token? NameToken(IReadOnlyList<Token> tokens, LetStatement let)
    {
        for (var i = 0; i + 1 < tokens.Count; i++)
            if (tokens[i].Kind == TokenKind.Let && tokens[i].Line == let.Location.Line && tokens[i].Column == let.Location.Column)
                return tokens[i + 1].Kind == TokenKind.Identifier ? tokens[i + 1] : null;
        return null;
    }

    private static Token? TokenAt(IReadOnlyList<Token> tokens, SourceLocation at) =>
        tokens.FirstOrDefault(token => token.Line == at.Line && token.Column == at.Column);

    private static int IndexOf(IReadOnlyList<Token> tokens, Token token)
    {
        for (var i = 0; i < tokens.Count; i++)
            if (ReferenceEquals(tokens[i], token)) return i;
        return -1;
    }
}
