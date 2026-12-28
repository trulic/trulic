using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Syntax;

public class DecisionSyntaxTests
{
    [Fact]
    public void FormattingPreservesTheTargetOfEachMarker()
    {
        const string input = """
            module Orders [#Policy]
            pure Cost(xs: List<Int>): Int
                check xs.Count > 0 rejects Empty because "Need an item." [#1]
            [#Policy] {
                let x = xs[0] [
                    #Policy, #"Which item?",]
                if (x > 0) [#Policy] {
                    return x [#Policy]
                } else [#Policy] {
                    reject Empty [#Policy]
                }
                verify "cost" [#Policy] {
                    ([1]) == 1 [#Policy]
                    ([2]) == 2
                }
            }
            [#1]: "Is empty valid?" { reference [#Policy] }
            @Secret
            [#Policy]: "Charge?" { context "Policy" reference [#1] }
            """;
        Check(input,
            SyntaxKind.ModuleHeader, SyntaxKind.CheckClause, SyntaxKind.FunctionDeclaration,
            SyntaxKind.LetStatement, SyntaxKind.LetStatement, SyntaxKind.IfStatement, SyntaxKind.ReturnStatement,
            SyntaxKind.ElseClause, SyntaxKind.RejectStatement, SyntaxKind.VerifyBlock, SyntaxKind.VerifyRow);
    }

    [Fact]
    public void UnbracedArmOwnsTheTrailingMarker()
    {
        Check("""
            module Orders
            pure Cost(x: Int): Int {
                match x {
                    1 => return 0 [#Policy]
                    _ => { return x [#Policy] } [#Policy]
                }
            }
            pure Pair(x: Int): Int {
                return match (x, x) {
                    (_, _) => 1 [#Policy]
                }
            }
            [#Policy]: "Charge?"
            """, SyntaxKind.MatchArm, SyntaxKind.ReturnStatement, SyntaxKind.MatchArm, SyntaxKind.TableRow);
    }

    [Fact]
    public void ATransitionMarkerStaysOnTheTransitionWhenTheArrowEndsInACheck() =>
        Check("""
            module Publishing
            union Status {
                Draft
                Published
                transitions {
                    Publish(ok: Boolean) [#"Final?"] { Draft => Published check ok rejects Denied.No }
                }
            }
            """, SyntaxKind.Transition);

    [Fact]
    public void NegativeClaimsKeepTheirOwnQuestions() =>
        Check("""
            module Publishing
            union Status {
                Draft
                Published
                transitions {
                    Publish: Draft => Published
                    never Published => Draft because "audit" [#"Final?"]
                    never ever Published => Draft [#"Reissue?"]
                }
            }
            """, SyntaxKind.NeverClaim, SyntaxKind.NeverClaim);

    [Fact]
    public void QualifiedMarkersKeepLowercaseModulePathsAndDefinitionComments() =>
        Check("""
            module Orders [#pricing.Fees.Rate]
            @Secret // keep internal
            [#Limit]: "How much?" { reference [#pricing.Fees.Rate] }
            """, SyntaxKind.ModuleHeader);

    private static void Check(string input, params SyntaxKind[] expected)
    {
        var before = TrulicParser.Parse(input);
        var formatted = Formatter.FormatOrThrow(input);
        var after = TrulicParser.Parse(formatted);
        Assert.Equal(formatted, Formatter.FormatOrThrow(formatted));
        Assert.Equal(expected, Markers(before).Where(m => m.Node.Parent!.Kind == SyntaxKind.DecisionGroup)
            .Select(m => m.Node.Parent!.Parent!.Kind));
        Assert.Equal(Contents(before), Contents(after));

        static IEnumerable<DecisionMarkerSyntax> Markers(ParsedModule m) =>
            m.SyntaxTree.Root.DescendantNodes().Select(SyntaxView.Of).OfType<DecisionMarkerSyntax>();

        static IEnumerable<(SyntaxKind?, string?, string?, string?)> Contents(ParsedModule m) =>
            Markers(m).Select(marker => (marker.Node.Parent?.Parent?.Kind, marker.Qualifier, marker.Name, marker.Question));
    }
}
