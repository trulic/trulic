using System.Diagnostics.CodeAnalysis;
using MediatR;
using OmniSharp.Extensions.JsonRpc;

namespace Trulic.Lsp.Refactoring;

/// <summary>
/// Custom LSP request <c>trulic/references</c>: like textDocument/references
/// but returns the usage kind of every reference plus the resolved symbol's
/// identity, so clients can group results (the VS Code "Trulic References"
/// tree view groups by usage kind).
/// </summary>
public static class TrulicReferencesMethod
{
    public const string Name = "trulic/references";
}

/// <summary>Request parameters. Positions use LSP convention (0-based).</summary>
[Parallel]
[Method(TrulicReferencesMethod.Name, Direction.ClientToServer)]
[ExcludeFromCodeCoverage(Justification = "Wire DTO constructed only by the LSP glue; ReferencesResolver is tested directly.")]
public sealed record TrulicReferencesRequest(string Uri, int Line, int Character)
    : IRequest<TrulicReferencesResponse?>;

/// <summary>One reference on the wire. Positions use LSP convention (0-based).</summary>
[ExcludeFromCodeCoverage(Justification = "Wire DTO constructed only by the LSP glue; ReferencesResolver is tested directly.")]
public sealed record TrulicReferenceDto(string Uri, int Line, int Character, int Length, string Usage);

/// <summary>
/// Response: the symbol's identity, its definition (null for informational
/// symbols like fulfills IDs), and all references with usage kinds.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Wire DTO constructed only by the LSP glue; ReferencesResolver is tested directly.")]
public sealed record TrulicReferencesResponse(
    string Name,
    string Kind,
    string Module,
    string Container,
    TrulicReferenceDto? Definition,
    IReadOnlyList<TrulicReferenceDto> References);
