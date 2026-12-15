using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Ast;

/// <summary>A parsed Trulic module backed directly by its lossless <see cref="SyntaxTree"/>.</summary>
public sealed record ModuleDecl(
    string Name,
    SyntaxTree SyntaxTree,
    SourceLocation Location,
    bool IsExtern = false)
{
    public IReadOnlyList<string> ImplPaths { get; init; } = Array.Empty<string>();

    public ModuleSyntax Syntax => ModuleSyntax.Of(SyntaxTree)!;

    public IReadOnlyList<ImportSyntax> Imports => Syntax.Imports;

    public IReadOnlyList<DeclarationSyntax> Declarations => Syntax.Declarations;

    public RationaleSyntax? Rationale => Syntax.Rationale;
}
