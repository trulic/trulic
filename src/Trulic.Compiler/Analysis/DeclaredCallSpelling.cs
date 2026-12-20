using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class DeclaredCallSpelling
{
    internal static Diagnostic OnSelf(string name, SourceLocation at) =>
        new(DiagnosticCodes.DeclaredMethodCall, $"Call '{name}' by name. A transition cannot pass 'self' as a value.",
            DiagnosticSeverity.Error, at)
        {
            Length = name.Length,
            Help = "Change the helper to take the fields it needs. For example, a helper that reads only Note can take that field in Summarize(self.Note).",
        };

    internal static Diagnostic? Diagnose(BoundCall call, BoundDeclarationSymbol function, BoundModule hir)
    {
        if (call.View is not CallExpressionSyntax { Target: { } target } written
            || target.Node.LastToken() is not { } name || name.Text != function.Name
            || Previous(name) is not { Kind: TokenKind.Dot } dot
            || written.Node.ChildNode(SyntaxKind.ArgumentList)?.ChildToken(TokenKind.LParen) is not { } open)
            return null;
        return new Diagnostic(DiagnosticCodes.DeclaredMethodCall,
            $"Call '{function.Name}' by name and pass the value before the dot as the first argument.",
            DiagnosticSeverity.Error, name.Location)
        {
            Length = name.Span.Length,
            Fix = Plan(),
        };

        SourceFix? Plan()
        {
            var analysis = hir.Analysis;
            if (written.Node.Span.Start != target.Node.Span.Start || Previous(open)?.Span.Start != name.Span.Start
                || hir.ScopeAt(call)?.Binders.Contains(function.Name) == true
                || ModuleVisibility.VisibleDeclarations(analysis.Module, analysis.BuiltOver, null)
                    .Where(pair => pair.Decl is FunctionDeclarationSyntax f && f.Name == function.Name)
                    .Select(pair => pair.Owner.Name).Take(2).ToArray() is not [var owner] || owner != function.Module)
                return null;

            // Replace the head as one span. Nested heads overlap, so the next pass binds the rest of a chain.
            var text = written.Node.Tree.Text;
            var start = written.Node.Span.Start;
            var trivia = text.Substring(dot.Span.End, name.Span.Start - dot.Span.End)
                + text.Substring(name.Span.End, open.Span.Start - name.Span.End);
            var separator = call.Arguments.Length == 0 ? "" : trivia.Length == 0 ? ", " : ",";
            var replacement = function.Name + "(" + text.Substring(start, dot.Span.Start - start) + separator + trivia;
            return new SourceFix($"Call `{function.Name}` by name",
                [new SourceChange(written.Node.Location, open.EndLocation, replacement)]);
        }
    }

    private static SyntaxToken? Previous(SyntaxToken token)
    {
        var previous = token.PreviousToken();
        while (previous is { Kind: TokenKind.Newline }) previous = previous.PreviousToken();
        return previous;
    }
}
