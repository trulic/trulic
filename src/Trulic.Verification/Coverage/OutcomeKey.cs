using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification.Coverage;

/// <summary>
/// One decision outcome, named the way the emitter's branch table names it:
/// the decision's source position and kind (<see cref="EmittedBranchSite"/>)
/// and the outcome id its <c>RecordBranch</c> call reports. The proof tier and
/// the sampler, which never see a runtime branch id, report the outcomes they
/// reach in this form, so <see cref="TrulicCoverage"/> joins them to the same
/// sites the rows are joined to.
/// </summary>
public readonly record struct OutcomeKey(int Line, int Column, BranchSiteKind Kind, int OutcomeId)
{
    /// <summary>The key of outcome <paramref name="outcomeId"/> of the decision at <paramref name="site"/>.</summary>
    public static OutcomeKey At(SourceLocation site, BranchSiteKind kind, int outcomeId) =>
        new(site.Line, site.Column, kind, outcomeId);
}
