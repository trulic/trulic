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

    private static bool IsBefore(SourceLocation loc, int line, int column) =>
        loc.Line < line || (loc.Line == line && loc.Column <= column);
}
