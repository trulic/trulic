using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Coverage;

public readonly record struct OutcomeKey(int Line, int Column, BranchSiteKind Kind, int OutcomeId)
{
    public static OutcomeKey At(SourceLocation site, BranchSiteKind kind, int outcomeId) =>
        new(site.Line, site.Column, kind, outcomeId);
}
