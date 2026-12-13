using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Lsp;

/// <summary>The <c>Ast/</c> record that a construct of the tree was parsed from, for an Analysis or Verification API
/// that still takes one. A handler finds and reads what it works on through the tree and its views, and asks this
/// class only to pass the record to such an API. Phase 3 of #1651 moves those APIs, and this class goes with
/// <c>Ast/</c>. A view's location follows the Ast rule, so it names the record.</summary>
internal static class AstBridge
{
    /// <summary>The Ast record of <paramref name="declaration"/>. A miss means that the view and the Ast disagree on a
    /// location, which is a defect, so it throws.</summary>
    public static T Declaration<T>(ModuleDecl module, DeclarationSyntax declaration) where T : AstNode =>
        module.Declarations.OfType<T>().FirstOrDefault(candidate => candidate.Location == declaration.Location)
            ?? throw Drift(typeof(T).Name, declaration.Location);

    /// <summary>The condition of the function check <paramref name="check"/>. A miss throws, as for
    /// <see cref="Declaration{T}"/>.</summary>
    public static AstNode Condition(ModuleDecl module, CheckClauseSyntax check) =>
        module.Declarations.OfType<FunctionDecl>().SelectMany(function => function.Checks)
            .FirstOrDefault(candidate => candidate.Location == check.Location)?.Condition
            ?? throw Drift(nameof(CheckClause), check.Location);

    private static InvalidOperationException Drift(string kind, SourceLocation at) =>
        new($"No {kind} of the Ast starts at {at.Line}:{at.Column}, where the view puts it.");
}
