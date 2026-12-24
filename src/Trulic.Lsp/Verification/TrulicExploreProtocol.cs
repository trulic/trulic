using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using MediatR;
using OmniSharp.Extensions.JsonRpc;

namespace Trulic.Lsp.Verification;

public static class TrulicExploreMethod
{
    public const string Name = "trulic/explore";
}

[Parallel]
[Method(TrulicExploreMethod.Name, Direction.ClientToServer)]
[ExcludeFromCodeCoverage(Justification = "Wire DTO constructed only by the LSP glue; ExplorationStatus.ExploreRuleAt is tested directly.")]
public sealed record TrulicExploreRequest(string Uri, int Line, int Character, int? Budget = null)
    : IRequest<TrulicExploreResponse?>;

[ExcludeFromCodeCoverage(Justification = "Wire DTO constructed only by the LSP glue; ExplorationStatus.ExploreRuleAt is tested directly.")]
public sealed record TrulicExploreResponse(
    string Target,
    string FunctionName,
    string Summary,
    string Stop,
    int Checked,
    int Excluded,
    int Lost,
    bool Withheld,
    string? Defect,
    string? SampleInput,
    string? Reason,
    double ElapsedMs,
    IReadOnlyList<string> BuildFindings);
