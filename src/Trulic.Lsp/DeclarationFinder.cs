using Trulic.Compiler.Syntax.Views;

namespace Trulic.Lsp;

internal static class DeclarationFinder
{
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
