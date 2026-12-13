using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Coverage;
using Xunit;

namespace Trulic.Verification.Tests.Coverage;

/// <summary>
/// The typed IR forms of the owner and site analyses the outcome rules read give what their written forms give, over
/// every module of the workspace bound the way the verification engine binds it: the same owners, inputs and checks,
/// the same decision sites in the same order (and so the same outcome keys), the same guard leaves, the same
/// fall-off points, and the same transition owners with their arrows at the same sites.
/// </summary>
public class TypedOwnerParityTests
{
    public static TheoryData<string> Members => new()
    {
        "examples", "patterns", "stdlib", "src/Trulic.Compiler", "src/Trulic.Verification",
        "src/Trulic.Verification.Execution", "src/Trulic.Lsp", "src/Trulic.Cli",
    };

    [Theory]
    [MemberData(nameof(Members))]
    public void EachTypedForm_GivesWhatItsWrittenFormGives(string member)
    {
        var root = Trulic.Testing.GoldenFile.RepoRoot();
        var modules = Directory.EnumerateFiles(Path.Combine(root, member), "*.trulic", SearchOption.AllDirectories)
            .Where(path => !path.Contains("/bin/", StringComparison.Ordinal) && !path.Contains("/obj/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(path => TrulicParser.Parse(File.ReadAllText(path).ReplaceLineEndings("\n")))
            .ToArray();
        Assert.NotEmpty(modules);
        var expanded = TransitionDecoration.Expand(modules);
        var (owners, sites, transitions) = (0, 0, 0);
        for (var i = 0; i < expanded.Count; i++)
        {
            var hir = ProofClaimKeys.Bind(expanded, i);
            var (checkOwners, decisionSites) = CheckOwnersAgree(hir);
            owners += checkOwners;
            sites += decisionSites;
            transitions += TransitionOwnersAgree(hir);
        }
        Assert.True(owners > 0 && sites > 0, $"{member} has no owner or decision site to compare");
        if (member == "examples")
            Assert.True(transitions > 0, "the examples hold transition owners to compare");
    }

    private static (int Owners, int Sites) CheckOwnersAgree(BoundModule hir)
    {
        var compared = 0;
        var written = CheckOwners.Of(hir.Syntax).ToList();
        var typed = BoundCheckOwner.Of(hir).ToList();
        Assert.Equal(written.Select(owner => owner.Target), typed.Select(owner => owner.Target));
        foreach (var (owner, bound) in written.Zip(typed))
        {
            Assert.Same(owner.Declaration, bound.Declaration.Syntax);
            Assert.Equal((owner.Name, owner.Visibility, owner.Evaluates, owner.IsCheckedType, owner.Location),
                (bound.Name, bound.Visibility, bound.Evaluates, bound.IsCheckedType, bound.Location));
            Assert.Equal(owner.Inputs.Select(input => (input.Name, (AstNode)input.Type, input.Location)),
                bound.Inputs.Select(input => (input.Name, input.Type.Syntax, input.Location)));
            Assert.Equal(owner.Checks.Cast<AstNode>(), bound.Checks.Select(check => check.Syntax));
            Assert.Equal(owner.VerifyBlocks.Cast<AstNode>(), bound.VerifyBlocks.Select(block => block.Syntax));
            Assert.Same(owner.Body, bound.Body?.Syntax);

            var sites = DecisionSites.Of(owner);
            var boundSites = BoundDecisionSites.Of(bound);
            Assert.Equal(sites.Ordered, boundSites.Ordered);
            compared += sites.Ordered.Count;
            Assert.Equal(Keyed(sites.Checks), Keyed(boundSites.Checks));
            Assert.Equal(Keyed(sites.Conditions), Keyed(boundSites.Conditions));
            Assert.Equal(Keyed(sites.Ifs), Keyed(boundSites.Ifs));
            Assert.Equal(Keyed(sites.Matches), Keyed(boundSites.Matches));
            Assert.Equal(sites.Guards.Select(guard => (guard.Key, (AstNode)guard.Value.Match, guard.Value.Arm)).OrderBy(At),
                boundSites.Guards.Select(guard => (guard.Key, guard.Value.Match.Syntax, guard.Value.Arm)).OrderBy(At));
            Assert.Equal(sites.Following.Select(pair => ((AstNode)pair.Key, pair.Value)).OrderBy(pair => (pair.Item1.Location.Line, pair.Item1.Location.Column)),
                boundSites.Following.Select(pair => (pair.Key.Syntax, pair.Value?.Syntax)).OrderBy(pair => (pair.Item1.Location.Line, pair.Item1.Location.Column)));

            foreach (var (location, condition) in sites.Checks.Concat(sites.Conditions))
                LeavesAgree(condition, location, boundSites.Checks.Concat(boundSites.Conditions));
            foreach (var (location, guarded) in sites.Guards)
                Assert.Equal(GuardLeaves.Of(guarded.Match.Arms[guarded.Arm].Guard!),
                    GuardLeaves.Of(boundSites.Guards[location].Match.Arms[guarded.Arm].Guard!).Select(leaf => leaf.Syntax));

            if (owner.Body is { } body)
            {
                FallOffAgrees(body, bound.Body!, hir);
                foreach (var (statement, boundStatement) in body.Statements.Zip(bound.Body!.Statements))
                    FallOffAgrees(statement, boundStatement, hir);
            }
        }
        return (written.Count, compared);
    }

    private static void LeavesAgree(
        AstNode condition, SourceLocation location, IEnumerable<KeyValuePair<SourceLocation, BoundExpr>> typed)
    {
        var bound = typed.First(pair => pair.Key == location).Value;
        Assert.Equal(GuardLeaves.Of(condition), GuardLeaves.Of(bound).Select(leaf => leaf.Syntax));
    }

    private static void FallOffAgrees(AstNode written, BoundNode typed, BoundModule hir)
    {
        foreach (var literal in new[] { false, true })
        {
            var expected = BodyFlow.FallOff(written, hir.Analysis, literalConditions: literal);
            var actual = BodyFlow.FallOff(typed, hir, literalConditions: literal);
            Assert.Same(expected, actual?.Syntax);
            Assert.Same(BodyFlow.FallOff(written, analysis: null, literalConditions: literal),
                BodyFlow.FallOff(typed, hir: null, literalConditions: literal)?.Syntax);
        }
    }

    private static int TransitionOwnersAgree(BoundModule hir)
    {
        var written = TransitionOwners.Of(hir.Syntax).ToList();
        var typed = BoundTransitionOwner.Of(hir).ToList();
        Assert.Equal(written.Select(owner => (owner.Target, owner.Host)), typed.Select(owner => (owner.Target, owner.Host)));
        foreach (var (owner, bound) in written.Zip(typed))
        {
            Assert.Same(owner.Block, bound.Block.Syntax);
            Assert.Same(owner.Command, bound.Command?.Syntax);
            Assert.Same(owner.Facts, bound.Facts?.Syntax);
            var arrows = owner.Arrows.ToList();
            var boundArrows = bound.Arrows.ToList();
            Assert.Equal(arrows.Select(arrow => (arrow.Location, arrow.End)), boundArrows.Select(bound.SiteOf));
            Assert.Equal(arrows.Select(arrow => (arrow.Guard, arrow.TargetVariant)),
                boundArrows.Select(arrow => (arrow.Guard?.Syntax, arrow.Target?.Syntax)));
            Assert.Equal(arrows.Select(arrow => arrow.Checks.Cast<AstNode>().ToList()),
                boundArrows.Select(arrow => arrow.Checks.Select(check => check.Syntax).ToList()));
            Assert.Equal(arrows.Select(arrow => arrow.Guard is null ? [] : GuardLeaves.Of(arrow.Guard)),
                boundArrows.Select(arrow => arrow.Guard is null ? [] : GuardLeaves.Of(arrow.Guard).Select(leaf => leaf.Syntax).ToList()));
        }
        return written.Count;
    }

    private static (int, int) At((SourceLocation Key, AstNode, int) guard) => (guard.Key.Line, guard.Key.Column);

    private static IEnumerable<(SourceLocation, AstNode)> Keyed<T>(Dictionary<SourceLocation, T> sites) where T : AstNode =>
        sites.Select(pair => (pair.Key, (AstNode)pair.Value)).OrderBy(pair => pair.Key.Line).ThenBy(pair => pair.Key.Column);

    private static IEnumerable<(SourceLocation, AstNode)> Keyed<T>(Dictionary<SourceLocation, T> sites, bool typed = true)
        where T : BoundNode =>
        sites.Select(pair => (pair.Key, pair.Value.Syntax)).OrderBy(pair => pair.Key.Line).ThenBy(pair => pair.Key.Column);
}
