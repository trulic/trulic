using System.Diagnostics;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Lsp;

/// <summary>The <c>Ast/</c> record that a construct of the tree was parsed from, for an Analysis or Verification API
/// that still takes one. A handler finds and reads what it works on through the tree and its views, and asks this
/// class only to pass the record to such an API. Phase 3 of #1651 moves those APIs, and this class goes with
/// <c>Ast/</c>. A view's location follows the Ast rule, so it names the record.</summary>
internal static class AstBridge
{
    /// <summary>The Ast record of <paramref name="declaration"/>, or null when no record starts where the view does.
    /// The module and the view come from one version, so a miss is a defect: it asserts in a debug build and fails
    /// closed in a release build.</summary>
    public static T? Declaration<T>(ModuleDecl module, DeclarationSyntax declaration) where T : AstNode =>
        module.Declarations.OfType<T>().FirstOrDefault(candidate => candidate.Location == declaration.Location)
            ?? Drift<T>(typeof(T).Name, declaration.Location);

    /// <summary>The condition of the function check <paramref name="check"/>, or null on a miss, as for
    /// <see cref="Declaration{T}"/>.</summary>
    public static AstNode? Condition(ModuleDecl module, CheckClauseSyntax check) =>
        module.Declarations.OfType<FunctionDecl>().SelectMany(function => function.Checks)
            .FirstOrDefault(candidate => candidate.Location == check.Location)?.Condition
            ?? Drift<AstNode>(nameof(CheckClause), check.Location);

    private static T? Drift<T>(string kind, SourceLocation at) where T : class
    {
        Debug.Assert(false, $"No {kind} of the Ast starts at {at.Line}:{at.Column}, where the view puts it.");
        return null;
    }
}
