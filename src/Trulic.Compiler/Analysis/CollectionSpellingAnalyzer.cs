using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Suggests the Trulic spelling of two collection shapes a LINQ author writes
/// (#745): the first match taken by index (<see cref="DiagnosticCodes.FirstMatchByIndex"/>)
/// and a count taken as the length of a filtered list
/// (<see cref="DiagnosticCodes.CountByFilteredLength"/>). Both are valid code,
/// so both are band-6 suggestions at <c>Info</c>. Runs on the original AST, so
/// the suggestion repeats the author's own receiver and predicate.
/// </summary>
internal static class CollectionSpellingAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
            Visit(root.Node, diagnostics);
        return diagnostics;
    }

    private static void Visit(AstNode node, List<Diagnostic> diagnostics)
    {
        switch (node)
        {
            case IndexExpr { Index: LiteralExpr { Kind: LiteralKind.Integer, RawValue: "0" } } index
                when Filter(index.Collection) is not null:
            {
                var filtered = TrulicExpressionFormatter.Format(index.Collection);
                diagnostics.Add(Suggestion(
                    DiagnosticCodes.FirstMatchByIndex,
                    $"`{filtered}[0]` throws when no element matches (§3.11); "
                    + $"`{filtered}.Head` gives an `Option` the rule can match.",
                    $"write `{filtered}.Head` and match its `Some` and `None`",
                    index));
                break;
            }
            case MemberAccessExpr { MemberName: "Length" } length
                when Filter(length.Object) is var (receiver, predicate):
            {
                var counted = $"{TrulicExpressionFormatter.Format(receiver)}.count({TrulicExpressionFormatter.Format(predicate)})";
                diagnostics.Add(Suggestion(
                    DiagnosticCodes.CountByFilteredLength,
                    $"`{TrulicExpressionFormatter.Format(length)}` builds a list only to count it; "
                    + $"`{counted}` counts the matches.",
                    $"write `{counted}`",
                    length));
                break;
            }
        }
        foreach (var child in AstWalk.EvaluatedChildren(node))
            Visit(child, diagnostics);
    }

    /// <summary>The receiver and predicate of a one-argument <c>filter</c>
    /// call, or null. <c>filter</c> is reserved, so no function shares the
    /// name.</summary>
    private static (AstNode Receiver, AstNode Predicate)? Filter(AstNode node) => node switch
    {
        CallExpr { Target: MemberAccessExpr { MemberName: "filter" } member, Arguments: [var predicate] } =>
            (member.Object, predicate),
        CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: >= 2 } path, Arguments: [var predicate] }
            when path.Parts[^1] == "filter" =>
            (path.Parts.Count == 2
                ? new IdentifierExpr(path.Parts[0], path.Location)
                : new QualifiedIdentifierExpr([.. path.Parts.Take(path.Parts.Count - 1)], path.Location), predicate),
        _ => null,
    };

    private static Diagnostic Suggestion(string code, string message, string help, AstNode at) =>
        new(code, message, DiagnosticSeverity.Info, at.Location) { Help = help };
}
