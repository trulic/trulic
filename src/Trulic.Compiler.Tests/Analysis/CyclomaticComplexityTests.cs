using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class CyclomaticComplexityTests
{
    private static FunctionDecl ParseFunction(string source) => FunctionMeasures.Parse(source);

    [Fact]
    public void CC_TransitionValueIncludesNestedDecision()
    {
        var module = TrulicParser.Parse("""
            module Test.CC
            union State {
              Idle
              Ready
              transitions {
                init Idle
                Go: Idle => if (true) { Ready } else { Idle }
              }
            }
            """);
        var owner = Assert.Single(TransitionOwners.Of(module));
        Assert.Equal(2, owner.Complexity(ModuleAnalysis.Build(module)));
    }

    [Fact]
    public void CC_ChecksIncludeLeavesAndNestedDecisions()
    {
        var function = ParseFunction("""
            module Test.CC
            error E { Bad }
            pure Checked(x: Integer): Integer
              check (if (x > 0) { true } else { false }) && x < 10 rejects E.Bad
            { return x; }
            """);
        Assert.Equal(4, FunctionMeasures.Complexity(function));
    }

    [Fact]
    public void CC_LinearFunction_Returns1()
    {
        var func = ParseFunction("""
            module Test.CC
            pure Add(a: Integer, b: Integer): Integer
            {
              return a + b;
            }
            """);
        Assert.Equal(1, FunctionMeasures.Complexity(func));
    }

    [Fact]
    public void CC_IfElse_Returns2()
    {
        var func = ParseFunction("""
            module Test.CC
            pure Max(a: Integer, b: Integer): Integer
            {
              if (a > b) {
                return a;
              } else {
                return b;
              }
            }
            """);
        Assert.Equal(2, FunctionMeasures.Complexity(func));
    }

    [Fact]
    public void CC_NestedIf_Returns3()
    {
        var func = ParseFunction("""
            module Test.CC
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
        Assert.Equal(3, FunctionMeasures.Complexity(func));
    }

    [Fact]
    public void CC_MatchWith3Arms_Returns3()
    {
        var func = ParseFunction("""
            module Test.CC
            pure Describe(x: Integer): String
            {
              return match x {
                0 => "zero"
                1 => "one"
                _ => "many"
              };
            }
            """);
        // match with 3 arms: +(3-1) = +2, total CC = 3
        Assert.Equal(3, FunctionMeasures.Complexity(func));
    }

    [Fact]
    public void CC_MatchWithDeadArm_CountsOnlyLiveArms()
    {
        // #377: a statically-dead arm (a duplicate of an earlier unguarded total
        // variant) is dropped by the emitter, so it is no path of the program
        // and must not count toward CC. The duplicate `Active` arm is excluded, so CC
        // matches the 3-live-arm shape (+(3-1) = +2 → 3).
        var withDead = ParseFunction("""
            module Test.CC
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
            module Test.CC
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

        Assert.Equal(3, FunctionMeasures.Complexity(withDead));
        Assert.Equal(
            FunctionMeasures.Complexity(withoutDead),
            FunctionMeasures.Complexity(withDead));

        // The branch-site enumeration (which the Site_Count_Aligns_With_CyclomaticComplexity
        // invariant ties to CC) must drop the dead arm too, so the two stay
        // aligned: cc == 1 + nonTableSites + tableRowSites - tables.
        var matchArmSites = FunctionMeasures.Sites(withDead)
            .Count(s => s.Kind == BranchKind.MatchArm);
        Assert.Equal(2, matchArmSites); // 3 live arms → 2 MatchArm sites
    }

    [Fact]
    public void CC_MatchWithComparisonPredicates_CountsArmsLikeVariants()
    {
        // #289: predicate-pattern match arms contribute to CC exactly like
        // variant arms (+(arms-1)) — the construct is still single-input case
        // analysis, so it borrows CC rather than table's TableComplexity.
        var func = ParseFunction("""
            module Test.CC
            pure Classify(amount: Decimal): String
            {
              return match amount {
                > 100.00 => "high"
                > 10.00  => "medium"
                _        => "low"
              };
            }
            """);
        Assert.Equal(3, FunctionMeasures.Complexity(func));
    }

    [Fact]
    public void CC_ExternFunction_Returns1()
    {
        var func = ParseFunction("""
            module Test.CC
            extern Intrinsic(data: String): String
            """);
        Assert.Equal(1, FunctionMeasures.Complexity(func));
    }

    /// <summary>
    /// Strict McCabe (#302 R2): a table of n rows is an n-way decision, so it
    /// adds n − 1, as a match of n arms does. Before the rename a table added
    /// nothing; its rows were charged by a separate table complexity.
    /// </summary>
    [Fact]
    public void CC_TableExpression_AddsRowsMinusOne()
    {
        var func = ParseFunction("""
            module Test.CC
            pure Rate(tier: String): Integer
            {
              return table(tier) {
                ("gold")   => 10
                ("silver") => 5
                (_)        => 1
              };
            }
            """);
        // 3 rows: +(3-1) = 2, CC = 3
        Assert.Equal(3, FunctionMeasures.Complexity(func));
    }

    /// <summary>
    /// A row after the closing row is no path of the program (#377), as a dead
    /// match arm is not: the emitter drops it, so complexity and the branch
    /// sites count the live rows only. With and without the dead `(_)` the
    /// table is the same two-way decision. Measured on the analysed module,
    /// whose columns carry the domains the closing row is judged over.
    /// </summary>
    [Theory]
    [InlineData("\n    (_) => 99")]
    [InlineData("")]
    public void CC_TableExpression_CountsOnlyLiveRows(string deadRow)
    {
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.CC
            pure Pick(b: Boolean): Integer
            {
              return table (b) {
                (true) => 7
                (false) => 8{{deadRow}}
              };
            }
            """)]);
        var module = result.Analyses!.Modules.Single();
        var analysis = result.Analyses!.For(module);
        var func = module.Declarations.OfType<FunctionDecl>().Single();

        Assert.Equal(2, CyclomaticComplexity.Of(func, analysis));
        Assert.Equal(2, BranchSites.Enumerate(func, analysis).Count(site => site.Kind == BranchKind.TableRow));
    }

    /// <summary>
    /// The row rule counts per table and descends into a row's result: two
    /// tables of 2 and 3 rows, one nested in the other's result, add 1 + 2.
    /// A one-row table adds nothing, like a one-arm match.
    /// </summary>
    [Fact]
    public void CC_NestedAndOneRowTables_CountRowsMinusOneEach()
    {
        var nested = ParseFunction("""
            module Test.CC
            pure Rate(tier: String, n: Integer): Integer
            {
              return table(tier) {
                ("gold") => table(n) {
                  (0) => 1
                  (1) => 2
                  (_) => 3
                }
                (_) => 0
              };
            }
            """);
        var single = ParseFunction("""
            module Test.CC
            pure Rate(tier: String): Integer
            {
              return table(tier) {
                (_) => 1
              };
            }
            """);

        Assert.Equal((4, 1), (FunctionMeasures.Complexity(nested), FunctionMeasures.Complexity(single)));
    }

    [Fact]
    public void CC_MatchWithGuard_AddsGuardComplexity()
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

        // 3 arms: +(3-1) = 2, guard adds +1, total CC = 4
        Assert.True(FunctionMeasures.Complexity(func) >= 4);
    }

    [Fact]
    public void CC_MatchWithBooleanGuard_AddsBooleanOps()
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

        // 2 arms: +(2-1) = 1, guard: +1, && in guard: +1, total CC = 4
        Assert.True(FunctionMeasures.Complexity(func) >= 4);
    }

    [Fact]
    public void CC_IfWithBooleanOperators_AddsOperatorCount()
    {
        var func = ParseFunction("""
            module Test.CC
            pure Check(a: Integer, b: Integer): Boolean
            {
              if (a > 0 && b > 0 || a < 0) {
                return true;
              } else {
                return false;
              }
            }
            """);
        // if: +1, &&: +1, ||: +1, total CC = 4
        Assert.True(FunctionMeasures.Complexity(func) >= 4);
    }

}
