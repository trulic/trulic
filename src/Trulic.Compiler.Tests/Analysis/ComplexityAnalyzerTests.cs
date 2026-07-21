using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class ComplexityAnalyzerTests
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
        Assert.Equal(1, ComplexityAnalyzer.ComputeTCC(func));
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
        Assert.Equal(2, ComplexityAnalyzer.ComputeTCC(func));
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
        Assert.Equal(3, ComplexityAnalyzer.ComputeTCC(func));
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
        Assert.Equal(3, ComplexityAnalyzer.ComputeTCC(func));
    }

    [Fact]
    public void TCC_MatchWithDeadArm_CountsOnlyLiveArms()
    {
        // #377: a statically-dead arm (a duplicate of an earlier unguarded total
        // variant) is dropped by the emitter, so it must not count toward TCC —
        // otherwise RequiredDistinctTraces demands more distinct traces than the
        // emitted code can ever produce and TRULIC3005 becomes unsatisfiable for a
        // valid (warned) program. The duplicate `Active` arm is excluded, so TCC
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

        Assert.Equal(3, ComplexityAnalyzer.ComputeTCC(withDead));
        Assert.Equal(
            ComplexityAnalyzer.ComputeTCC(withoutDead),
            ComplexityAnalyzer.ComputeTCC(withDead));
        Assert.Equal(
            ComplexityAnalyzer.RequiredDistinctTraces(withoutDead),
            ComplexityAnalyzer.RequiredDistinctTraces(withDead));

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
        Assert.Equal(3, ComplexityAnalyzer.ComputeTCC(func));
    }

    [Fact]
    public void TCC_ExternFunction_Returns1()
    {
        var func = ParseFunction("""
            module Test.TCC
            extern Intrinsic(data: String): String
            """);
        Assert.Equal(1, ComplexityAnalyzer.ComputeTCC(func));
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
        Assert.Equal(1, ComplexityAnalyzer.ComputeTCC(func));
    }

    [Fact]
    public void RequiredDistinctTraces_Linear_Returns1()
    {
        var func = ParseFunction("""
            module Test.TCC
            pure Add(a: Integer, b: Integer): Integer
            {
              return a + b;
            }
            """);
        Assert.Equal(1, ComplexityAnalyzer.RequiredDistinctTraces(func));
    }

    [Fact]
    public void RequiredDistinctTraces_TCC5_Returns2()
    {
        // TCC=5: 1 + floor((5-1)/4) = 1 + 1 = 2
        var func = ParseFunction("""
            module Test.TCC
            pure Complex(a: Integer, b: Integer, c: Integer, d: Integer): Integer
            {
              if (a > 0) {
                if (b > 0) {
                  if (c > 0) {
                    if (d > 0) {
                      return a;
                    } else {
                      return b;
                    }
                  } else {
                    return c;
                  }
                } else {
                  return d;
                }
              } else {
                return 0;
              }
            }
            """);
        var tcc = ComplexityAnalyzer.ComputeTCC(func);
        Assert.True(tcc >= 5, $"Expected TCC >= 5, got {tcc}");
        Assert.Equal(1 + (tcc - 1) / 4, ComplexityAnalyzer.RequiredDistinctTraces(func));
    }

    [Fact]
    public void RequiredDistinctTraces_Extern_Returns0()
    {
        var func = ParseFunction("""
            module Test.TCC
            extern Intrinsic(data: String): String
            """);
        Assert.Equal(0, ComplexityAnalyzer.RequiredDistinctTraces(func));
    }

    [Fact]
    public void RequiredDistinctTraces_TableOnly_ReturnsDistinctValues()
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
        // TCC=1, table-only, 3 distinct RHS values
        Assert.Equal(3, ComplexityAnalyzer.RequiredDistinctTraces(func));
    }

    [Fact]
    public void TableComplexity_DistinctBinaryExprs_CountsSeparately()
    {
        var func = ParseFunction("""
            module Test.TCC
            pure Calc(x: Integer): Integer
            {
              return table(x) {
                (1) => x + 1
                (2) => x * 2
                (3) => x - 3
              };
            }
            """);
        // x+1, x*2, x-3 are 3 distinct RHS values
        Assert.Equal(3, ComplexityAnalyzer.RequiredDistinctTraces(func));
    }

    [Fact]
    public void TableComplexity_DuplicateBinaryExprs_Deduplicates()
    {
        var func = ParseFunction("""
            module Test.TCC
            pure Calc(x: Integer): Integer
            {
              return table(x) {
                (1) => x + 1
                (2) => x + 1
                (3) => x * 2
              };
            }
            """);
        // x+1 appears twice, x*2 once → 2 distinct
        Assert.Equal(2, ComplexityAnalyzer.RequiredDistinctTraces(func));
    }

    [Fact]
    public void TableComplexity_MixedExprTypes_CountsAllDistinct()
    {
        var func = ParseFunction("""
            module Test.TCC
            pure Calc(x: Integer): Integer
            {
              return table(x) {
                (1) => 10
                (2) => x + 1
                (3) => x
              };
            }
            """);
        // literal 10, binary x+1, identifier x → 3 distinct
        Assert.Equal(3, ComplexityAnalyzer.RequiredDistinctTraces(func));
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
        Assert.True(ComplexityAnalyzer.ComputeTCC(func) >= 4);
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
        Assert.True(ComplexityAnalyzer.ComputeTCC(func) >= 4);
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
        Assert.True(ComplexityAnalyzer.ComputeTCC(func) >= 4);
    }

    [Fact]
    public void TableComplexity_CallExprRHS_CountsDistinct()
    {
        var func = ParseFunction("""
            module Test.TCC
            pure Calc(x: Integer): Integer
            {
              return table(x) {
                (1) => Compute(x)
                (2) => Compute(x)
                (3) => Other(x)
              };
            }
            """);
        // Compute(x) twice (dedup), Other(x) once → 2 distinct
        Assert.Equal(2, ComplexityAnalyzer.RequiredDistinctTraces(func));
    }

    [Fact]
    public void TableComplexity_MemberAccessRHS_CountsDistinct()
    {
        var func = ParseFunction("""
            module Test.TCC
            pure Calc(x: Integer): Integer
            {
              return table(x) {
                (1) => x.Value
                (2) => x.Other
              };
            }
            """);
        Assert.Equal(2, ComplexityAnalyzer.RequiredDistinctTraces(func));
    }

    [Fact]
    public void TableComplexity_InsideMatchArm_IsCollected()
    {
        var func = ParseFunction("""
            module Test.TCC
            pure Route(mode: String, tier: String): Integer
            {
              return match mode {
                "a" => table(tier) {
                  ("gold")   => 10
                  ("silver") => 5
                  (_)        => 1
                }
                _ => 0
              };
            }
            """);
        // match with 2 arms: TCC = 1 + (2-1) = 2
        // table inside match arm has 3 distinct RHS values
        // mixed: max(1 + (2-1)/4, 3) = max(1, 3) = 3
        Assert.Equal(3, ComplexityAnalyzer.RequiredDistinctTraces(func));
    }
}
