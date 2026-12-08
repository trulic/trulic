using System.Diagnostics.CodeAnalysis;
using MediatR;
using OmniSharp.Extensions.JsonRpc;

namespace Trulic.Lsp.Refactoring;

public static class TrulicReferencesMethod
{
    public const string Name = "trulic/references";
}

[Parallel]
[Method(TrulicReferencesMethod.Name, Direction.ClientToServer)]
[ExcludeFromCodeCoverage(Justification = "Wire DTO constructed only by the LSP glue; ReferencesResolver is tested directly.")]
public sealed record TrulicReferencesRequest(string Uri, int Line, int Character)
    : IRequest<TrulicReferencesResponse?>;

[ExcludeFromCodeCoverage(Justification = "Wire DTO constructed only by the LSP glue; ReferencesResolver is tested directly.")]
public sealed record TrulicReferenceDto(string Uri, int Line, int Character, int Length, string Usage);

[ExcludeFromCodeCoverage(Justification = "Wire DTO constructed only by the LSP glue; ReferencesResolver is tested directly.")]
public sealed record TrulicReferencesResponse(
    string Name,
    string Kind,
    string Module,
    string Container,
    TrulicReferenceDto? Definition,
    IReadOnlyList<TrulicReferenceDto> References);
