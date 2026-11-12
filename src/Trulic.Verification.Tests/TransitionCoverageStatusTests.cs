using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.VerificationPolicy;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The status map the doc emitters read carries a guarded arrow's refused
/// reachability row as an "uncertified" cell of the coverage matrix (#744
/// R3.4): the solver could not state the chain's guards, so which arrow an
/// input takes is not certified. A row the solver answered adds nothing, and
/// no module-VC row reaches the claim badges or the module rollup.
/// </summary>
public class TransitionCoverageStatusTests
{
    private static (ModuleDecl Module, TransitionArrow Arrow) Machine()
    {
        var module = TrulicParser.Parse("""
            module T

            union Door {
              Open
              Closed

              transitions {
                Shut(at: Date) {
                  Open => Closed when at > Date(2020, 1, 1)
                  Open => unchanged
                }
              }
            }
            """);
        var arrow = module.Declarations.OfType<UnionDecl>().Single().Transitions!.Entries.Single().Arrows[0];
        return (module, arrow);
    }

    private static VerificationResult ArrowRow(TransitionArrow arrow, VerificationState state) =>
        new("vc.arrow.Door.Shut.Open.0", "T.trulic", arrow.Location.Line, arrow.Location.Column,
            state, TargetFunction: "T.Door.Shut", Claim: ModuleVcClaim.TransitionArrowReachability);

    [Fact]
    public void ARefusedArrowRow_KeysAnUncertifiedCell_AtTheArrow()
    {
        var (module, arrow) = Machine();

        var map = DocClaimStatusMap.Build([module], [ArrowRow(arrow, VerificationState.Refused)]);

        var key = DocVerificationStatus.KeyFor("T.Door.Shut", DocVerificationStatus.Arrow, arrow.Location.Line, arrow.Location.Column);
        Assert.Equal(key, Assert.Single(map.UncertifiedArrows));
        Assert.Empty(map.Results);
    }

    [Theory]
    [InlineData(VerificationState.Verified)]
    [InlineData(VerificationState.Failed)]
    public void AnAnsweredArrowRow_AddsNothing(VerificationState state)
    {
        var (module, arrow) = Machine();

        var map = DocClaimStatusMap.Build([module], [ArrowRow(arrow, state)]);
        Assert.Empty(map.UncertifiedArrows);
        Assert.Empty(map.Results);
    }

    [Fact]
    public void ARefusedArrowRow_StaysOutOfTheModuleRollup()
    {
        var (module, arrow) = Machine();

        Assert.Empty(DocClaimStatusMap.BuildModuleRollup([module], [ArrowRow(arrow, VerificationState.Refused)]));
    }
}
