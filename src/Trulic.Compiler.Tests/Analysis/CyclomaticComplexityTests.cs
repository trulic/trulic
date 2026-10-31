using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class CyclomaticComplexityTests
{
    private static FunctionDecl ParseFunction(string source)
    {
        var module = TrulicParser.Parse(source);
        return module.Declarations.OfType<FunctionDecl>().First();
    }

    [Fact]
    public void TCC_LinearFunction_Returns1()
    {
        var func = ParseFunction("""
            module Test.TCC
            pure Add(a: Integer, b: Integer): Integer
            {
              return a + b;
            }
            """);
        Assert.Equal(1, CyclomaticComplexity.ComputeTCC(func));
    }

    [Fact]
    public void TCC_IfElse_Returns2()
    {
        var func = ParseFunction("""
            module Test.TCC
            pure Max(a: Integer, b: Integer): Integer
            {
              if (a > b) {
                return a;
              } else {
                return b;
              }
            }
            """);
        Assert.Equal(2, CyclomaticComplexity.ComputeTCC(func));
    }

    [Fact]
    public void TCC_NestedIf_Returns3()
    {
        var func = ParseFunction("""
            module Test.TCC
            pure Clamp(x: Integer, lo: Integer, hi: Integer): Integer
            {
              if (x < lo) {
                return lo;
              } else {
                if (x > hi) {
                  return hi;
                } else {
                  return x;
                }
              }
            }
            """);
        Assert.Equal(3, CyclomaticComplexity.ComputeTCC(func));
    }

    [Fact]
    public void TCC_MatchWith3Arms_Returns3()
    {
        var func = ParseFunction("""
            module Test.TCC
            pure Describe(x: Integer): String
            {
              return match x {
                0 => "zero"
                1 => "one"
                _ => "many"
              };
            }
            """);
        // match with 3 arms: +(3-1) = +2, total TCC = 3
        Assert.Equal(3, CyclomaticComplexity.ComputeTCC(func));
    }

    [Fact]
    public void TCC_MatchWithDeadArm_CountsOnlyLiveArms()
    {
        // #377: a statically-dead arm (a duplicate of an earlier unguarded total
        // variant) is dropped by the emitter, so it is no path of the program
        // and must not count toward TCC. The duplicate `Active` arm is excluded, so TCC
        // matches the 3-live-arm shape (+(3-1) = +2 → 3).
        var withDead = ParseFunction("""
            module Test.TCC
            union Status { Draft, Active, Archived }
            pure Describe(s: Status): String
            {
              return match s {
                Draft    => "d"
                Active   => "a"
                Active   => "dup"
                Archived => "x"
              };
            }
            """);
        var withoutDead = ParseFunction("""
            module Test.TCC
            union Status { Draft, Active, Archived }
            pure Describe(s: Status): String
            {
              return match s {
                Draft    => "d"
                Active   => "a"
                Archived => "x"
              };
            }
            """);

        Assert.Equal(3, CyclomaticComplexity.ComputeTCC(withDead));
        Assert.Equal(
            CyclomaticComplexity.ComputeTCC(withoutDead),
            CyclomaticComplexity.ComputeTCC(withDead));

        // The branch-site enumeration (which the Site_Count_Aligns_With_ComputeTCC
        // invariant ties to TCC) must drop the dead arm too, so the two stay
        // aligned. (siteCount excluding TableRow) + 1 == TCC.
        var matchArmSites = BranchSites.Enumerate(withDead)
            .Count(s => s.Kind == BranchKind.MatchArm);
        Assert.Equal(2, matchArmSites); // 3 live arms → 2 MatchArm sites
    }

    [Fact]
    public void TCC_MatchWithComparisonPredicates_CountsArmsLikeVariants()
    {
        // #289: predicate-pattern match arms contribute to TCC exactly like
        // variant arms (+(arms-1)) — the construct is still single-input case
        // analysis, so it borrows TCC rather than table's TableComplexity.
        var func = ParseFunction("""
            module Test.TCC
            pure Classify(amount: Decimal): String
            {
              return match amount {
                > 100.00 => "high"
                > 10.00  => "medium"
                _        => "low"
              };
            }
            """);
        Assert.Equal(3, CyclomaticComplexity.ComputeTCC(func));
    }

    [Fact]
    public void TCC_ExternFunction_Returns1()
    {
        var func = ParseFunction("""
            module Test.TCC
            extern Intrinsic(data: String): String
            """);
        Assert.Equal(1, CyclomaticComplexity.ComputeTCC(func));
    }

    [Fact]
    public void TCC_TableExpression_DoesNotAddComplexity()
    {
        var func = ParseFunction("""
            module Test.TCC
            pure Rate(tier: String): Integer
            {
              return table(tier) {
                ("gold")   => 10
                ("silver") => 5
                (_)        => 1
              };
            }
            """);
        // Table does not add to TCC
        Assert.Equal(1, CyclomaticComplexity.ComputeTCC(func));
    }

    [Fact]
    public void TCC_MatchWithGuard_AddsGuardComplexity()
    {
        // Match arm guards aren't parsed from source — use AST construction
        var loc = new SourceLocation(0, 0);
        var matchExpr = new MatchExpr(
            new IdentifierExpr("x", loc),
            [
                new MatchArm(
                    new LiteralExpr(LiteralKind.Integer, "0", loc),
                    new BinaryExpr(
                        new IdentifierExpr("y", loc), ">",
                        new LiteralExpr(LiteralKind.Integer, "0", loc), loc),
                    new LiteralExpr(LiteralKind.String, "positive-zero", loc),
                    loc),
                new MatchArm(
                    new LiteralExpr(LiteralKind.Integer, "0", loc),
                    null,
                    new LiteralExpr(LiteralKind.String, "zero", loc),
                    loc),
                new MatchArm(
                    new IdentifierExpr("_", loc),
                    null,
                    new LiteralExpr(LiteralKind.String, "other", loc),
                    loc),
            ],
            loc);
        var body = new Block(
            [new ReturnStatement(matchExpr, loc)], null, loc);
        var func = new FunctionDecl(
            FunctionKind.Pure, "Describe", [], TypeRef.Simple("String"),
            null, [], [], [], body, null, [], loc);

        // 3 arms: +(3-1) = 2, guard adds +1, total TCC = 4
        Assert.True(CyclomaticComplexity.ComputeTCC(func) >= 4);
    }

    [Fact]
    public void TCC_MatchWithBooleanGuard_AddsBooleanOps()
    {
        var loc = new SourceLocation(0, 0);
        var guard = new BinaryExpr(
            new BinaryExpr(
                new IdentifierExpr("y", loc), ">",
                new LiteralExpr(LiteralKind.Integer, "0", loc), loc),
            "&&",
            new BinaryExpr(
                new IdentifierExpr("y", loc), "<",
                new LiteralExpr(LiteralKind.Integer, "10", loc), loc),
            loc);
        var matchExpr = new MatchExpr(
            new IdentifierExpr("x", loc),
            [
                new MatchArm(
                    new LiteralExpr(LiteralKind.Integer, "0", loc),
                    guard,
                    new LiteralExpr(LiteralKind.String, "range", loc),
                    loc),
                new MatchArm(
                    new IdentifierExpr("_", loc),
                    null,
                    new LiteralExpr(LiteralKind.String, "other", loc),
                    loc),
            ],
            loc);
        var body = new Block(
            [new ReturnStatement(matchExpr, loc)], null, loc);
        var func = new FunctionDecl(
            FunctionKind.Pure, "Describe", [], TypeRef.Simple("String"),
            null, [], [], [], body, null, [], loc);

        // 2 arms: +(2-1) = 1, guard: +1, && in guard: +1, total TCC = 4
        Assert.True(CyclomaticComplexity.ComputeTCC(func) >= 4);
    }

    [Fact]
    public void TCC_IfWithBooleanOperators_AddsOperatorCount()
    {
        var func = ParseFunction("""
            module Test.TCC
            pure Check(a: Integer, b: Integer): Boolean
            {
              if (a > 0 && b > 0 || a < 0) {
                return true;
              } else {
                return false;
              }
            }
            """);
        // if: +1, &&: +1, ||: +1, total TCC = 4
        Assert.True(CyclomaticComplexity.ComputeTCC(func) >= 4);
    }

}
