using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Lsp;

/// <summary>The <c>Ast/</c> record that a construct of the tree was parsed from, for an Analysis or Verification API
/// that still takes one. A handler finds and reads what it works on through the tree and its views, and asks this
/// class only to pass the record to such an API. Phase 3 of #1651 moves those APIs, and this class goes with
/// <c>Ast/</c>. A view's location follows the Ast rule, so it names the record.</summary>
internal static class AstBridge
{
    public static T? Declaration<T>(ModuleDecl module, DeclarationSyntax declaration) where T : AstNode =>
        module.Declarations.OfType<T>().FirstOrDefault(candidate => candidate.Location == declaration.Location);

    /// <summary>The condition of the function check <paramref name="check"/>.</summary>
    public static AstNode? Condition(ModuleDecl module, CheckClauseSyntax check) =>
        module.Declarations.OfType<FunctionDecl>().SelectMany(function => function.Checks)
            .FirstOrDefault(candidate => candidate.Location == check.Location)?.Condition;
}
