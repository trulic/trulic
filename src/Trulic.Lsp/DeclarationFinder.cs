namespace Trulic.Lsp;

/// <summary>
/// Finds the enclosing declaration at a given source position using declaration ordering.
/// Since <see cref="SourceLocation"/> only stores start position, the heuristic is:
/// the enclosing declaration is the last one starting at-or-before the cursor,
/// provided the cursor is before the next declaration's start.
/// </summary>
public static class DeclarationFinder
{
    /// <summary>
    /// Returns the top-level declaration that encloses the given 1-based line/column,
    /// or null if the position is outside all declarations.
    /// </summary>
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

    /// <summary>
    /// Returns the enclosing <see cref="FunctionDecl"/> with a body at the given position,
    /// or null if the position is not inside a function body.
    /// </summary>
    public static FunctionDecl? FindEnclosingFunction(ModuleDecl module, int line, int column)
    {
        if (FindEnclosingDeclaration(module, line, column) is FunctionDecl { Body: { } body } func
            && IsBefore(body.Location, line, column))
        {
            return func;
        }

        return null;
    }

    /// <summary>Returns true when the declaration location is at or before the cursor.</summary>
    private static bool IsBefore(SourceLocation loc, int line, int column) =>
        loc.Line < line || (loc.Line == line && loc.Column <= column);
}
