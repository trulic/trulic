using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Lowering;

/// <summary>One outcome of a lowered branch site: the id the coverage table records it by and the source it covers.</summary>
public sealed record BranchOutcome(int OutcomeId, SourceLocation Location, SourceLocation? End);

public sealed record EmittedBranchSite(int BranchId, BranchSiteKind Kind, SourceLocation Location, IReadOnlyList<BranchOutcome> Outcomes);

public enum BranchSiteKind
{
    If,

    Match,

    Guard,

    Table,

    Condition,

    Check,

    Arrow,

    Otherwise,
}
