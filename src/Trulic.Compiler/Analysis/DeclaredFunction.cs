using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

/// <summary>A function of a module an analysis reads, with the facts a caller of it needs.</summary>
internal sealed record DeclaredFunction(ModuleDecl Module, FunctionDeclarationSyntax Declaration)
{
    public string Name => Declaration.Name ?? "";

    public FunctionKind Kind => Declaration.FunctionKind;

    public Visibility Visibility => Declaration.Visibility;

    public IReadOnlyList<string> Capabilities => Declaration.Capabilities;

    public int ParameterCount => Declaration.Params.Count;

    /// <summary>The rejection channels the function declares, resolved in <paramref name="domains"/>.</summary>
    public ChannelSet ChannelsIn(VariantDomainIndex domains) => RejectionChannels.Of(Declaration, domains);
}
