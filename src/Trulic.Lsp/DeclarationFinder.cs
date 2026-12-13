using Trulic.Compiler.Syntax.Views;
// The Ast overloads serve completion until it reads the views.
using Trulic.Compiler.Ast;

namespace Trulic.Lsp;

public static class DeclarationFinder
{
    public static AstNode? FindEnclosingDeclaration(ModuleDecl module, int line, int column)
    {
        var declarations = module.Declarations;
        if (declarations.Count == 0)
            return null;

        AstNode? candidate = null;

        for (var i = 0; i < declarations.Count; i++)
        {
            var decl = declarations[i];
            if (IsBefore(decl.Location, line, column))
            {
                candidate = decl;
            }
            else
            {
                // This declaration starts after the cursor, so the previous one (if any) encloses it
                break;
            }
        }

        return candidate;
    }

    public static FunctionDecl? FindEnclosingFunction(ModuleDecl module, int line, int column)
    {
        if (FindEnclosingDeclaration(module, line, column) is FunctionDecl { Body: { } body } func
            && IsBefore(body.Location, line, column))
        {
            return func;
        }

        return null;
    }

    /// <summary>The last declaration of <paramref name="module"/> that starts at or before the position.</summary>
    internal static DeclarationSyntax? FindEnclosingDeclaration(ModuleSyntax module, int line, int column) =>
        module.Declarations.TakeWhile(declaration => IsBefore(declaration.Location, line, column)).LastOrDefault();

    /// <summary>The function whose body starts at or before the position and that no later declaration follows.</summary>
    internal static FunctionDeclarationSyntax? FindEnclosingFunction(ModuleSyntax module, int line, int column) =>
        FindEnclosingDeclaration(module, line, column) is FunctionDeclarationSyntax { Body: { } body } function
            && IsBefore(body.Location, line, column)
            ? function
            : null;

    private static bool IsBefore(SourceLocation loc, int line, int column) =>
        loc.Line < line || (loc.Line == line && loc.Column <= column);
}
