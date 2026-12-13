using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>A function of a module an analysis reads, with the facts a caller of it needs. A reader outside
/// <c>Analysis/</c> reads these facts, not <see cref="Declaration"/>, which stays the written node until <c>Ast/</c>
/// goes (#1651).</summary>
internal sealed record DeclaredFunction(ModuleDecl Module, FunctionDecl Declaration)
{
    public string Name => Declaration.Name;

    public FunctionKind Kind => Declaration.Kind;

    public Visibility Visibility => Declaration.Visibility;

    public IReadOnlyList<string> Capabilities => Declaration.Capabilities;

    public int ParameterCount => Declaration.Params.Count;

    /// <summary>The rejection channels the function declares, resolved in <paramref name="domains"/>.</summary>
    public ChannelSet ChannelsIn(VariantDomainIndex domains) => RejectionChannels.Of(Declaration, domains);
}
