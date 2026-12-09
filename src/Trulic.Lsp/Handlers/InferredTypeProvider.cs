
namespace Trulic.Lsp.Handlers;

public sealed record LetTypeHint(int Line, int Column, string Label);

public sealed record RedundantAnnotation(int Line, int Column, int EndLine, int EndColumn, string Type);

public static class InferredTypeProvider
{
    public static HoverResult? HoverAt(TrulicWorkspace workspace, string uri, int line, int column) =>
        workspace.ReadHir<HoverResult>(uri, module =>
        {
            var found = Innermost(module, line, column);
            if (found is null || BoundModule.TypeOf(found) is not { } type) return null;
            var text = HirInferredTypes.Spell(type);
            return new HoverResult(found switch
            {
                BoundLet let => $"```trulic\nlet {Written(workspace, uri, let.Written) ?? let.Name}: {text}\n```",
                BoundLambda lambda when type.TypeArguments.Count == 2 =>
                    $"```trulic\n({TokenAt(workspace.GetTokens(uri), lambda.Location)?.Value ?? lambda.Parameter}: "
                    + $"{HirInferredTypes.Spell(type.TypeArguments[0])}) => {HirInferredTypes.Spell(type.TypeArguments[1])}\n```",
                _ => $"```trulic\n{text}\n```",
            });
        });

    public static IReadOnlyList<LetTypeHint> LetHints(TrulicWorkspace workspace, string uri) =>
        workspace.ReadHir(uri, module =>
        {
            var tokens = workspace.GetTokens(uri);
            var hints = new List<LetTypeHint>();
            foreach (var let in module.UnannotatedLets())
                if (NameToken(tokens, let.Written) is { } name)
                    hints.Add(new LetTypeHint(name.Line, name.EndColumn, ": " + HirInferredTypes.Spell(let.Type!)));
            return hints;
        }) ?? [];

    public static IReadOnlyList<RedundantAnnotation> RedundantAnnotations(TrulicWorkspace workspace, string uri) =>
        workspace.ReadHir(uri, module =>
        {
            var tokens = workspace.GetTokens(uri);
            var spans = new List<RedundantAnnotation>();
            foreach (var let in module.RedundantAnnotations())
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

    /// <summary>The innermost typed value, pattern or <c>let</c> whose span holds the position. A name counts even
    /// untyped, so a call head with no type does not show the call's type.</summary>
    private static BoundNode? Innermost(BoundModule module, int line, int column)
    {
        BoundNode? found = null;
        foreach (var node in module.AllNodes())
        {
            if (node is not (BoundExpr or BoundPattern or BoundLet) || node is BoundConversion or BoundLanding
                || BoundModule.TypeOf(node) is null && node.Syntax is not (IdentifierExpr or QualifiedIdentifierExpr)
                || !Contains(node.Syntax, line, column))
                continue;
            if (found is null || Within(node.Syntax, found.Syntax))
                found = node;
        }
        return found;
    }

    private static bool Within(AstNode inner, AstNode outer) =>
        Compare(inner.Location, outer.Location) >= 0 && Compare(inner.End!, outer.End!) <= 0;

    private static int Compare(SourceLocation a, SourceLocation b) =>
        a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column);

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
