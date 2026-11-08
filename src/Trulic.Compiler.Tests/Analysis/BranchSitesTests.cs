using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="BranchSites"/>, the shared enumerator of
/// branch decision points used by both <see cref="CyclomaticComplexity"/>
/// (for the complexity count) and the emitter (for injecting
/// <c>ctx.RecordBranch</c> calls at the same points). Single source of
/// truth so the count and the recorded outcomes cannot drift (#42).
/// </summary>
public class BranchSitesTests
{
    private static FunctionDecl ParseFunction(string source)
    {
        var module = TrulicParser.Parse(source);
        return module.Declarations.OfType<FunctionDecl>().First();
    }

    [Fact]
    public void Pure_Function_With_No_Branches_Has_Zero_Sites()
    {
        var func = ParseFunction("""
            module Test.B
            pure Double(n: Integer): Integer { return n * 2; }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();

        Assert.Empty(sites);
    }

    [Fact]
    public void Single_If_Produces_One_If_Site()
    {
        var func = ParseFunction("""
            module Test.B
            pure Classify(n: Integer): Integer
            {
              if (n > 0) { return 1; }
              return 0;
            }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();

        Assert.Single(sites);
        Assert.Equal(BranchKind.If, sites[0].Kind);
        Assert.Equal(0, sites[0].Id);
    }

    [Fact]
    public void Else_If_Is_A_Separate_Site()
    {
        var func = ParseFunction("""
            module Test.B
            pure Classify(n: Integer): Integer
            {
              if (n > 0) { return 1; } else {
                if (n < 0) { return -1; }
                return 0;
              }
            }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();

        Assert.Equal(2, sites.Count);
        Assert.All(sites, s => Assert.Equal(BranchKind.If, s.Kind));
    }

    [Fact]
    public void And_Operator_In_Condition_Adds_AndOperator_Site()
    {
        var func = ParseFunction("""
            module Test.B
            pure Classify(a: Integer, b: Integer): Integer
            {
              if (a > 0 && b > 0) { return 1; }
              return 0;
            }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();

        // Expect 1 if + 1 && = 2 sites
        Assert.Equal(2, sites.Count);
        Assert.Contains(sites, s => s.Kind == BranchKind.AndOperator);
    }

    [Fact]
    public void Or_Operator_In_Condition_Adds_OrOperator_Site()
    {
        var func = ParseFunction("""
            module Test.B
            pure Classify(a: Integer, b: Integer): Integer
            {
              if (a > 0 || b > 0) { return 1; }
              return 0;
            }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();

        Assert.Equal(2, sites.Count);
        Assert.Contains(sites, s => s.Kind == BranchKind.OrOperator);
    }

    [Fact]
    public void Match_Expression_Produces_One_Site_Per_Arm_Beyond_First()
    {
        var func = ParseFunction("""
            module Test.B
            pure Describe(n: Integer): Integer
            {
              return match n {
                0 => 0
                1 => 1
                _ => -1
              };
            }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();

        // 3 arms → 2 MatchArm sites (CC counts arms - 1)
        Assert.Equal(2, sites.Count);
        Assert.All(sites, s => Assert.Equal(BranchKind.MatchArm, s.Kind));
    }

    [Fact]
    public void Branch_Ids_Are_Sequential_And_Stable()
    {
        var func = ParseFunction("""
            module Test.B
            pure Classify(a: Integer, b: Integer): Integer
            {
              if (a > 0 && b > 0) { return 1; }
              if (a < 0) { return -1; }
              return 0;
            }
            """);

        var first = FunctionMeasures.Sites(func).ToList();
        var second = FunctionMeasures.Sites(func).ToList();

        Assert.Equal(first.Select(s => s.Id), Enumerable.Range(0, first.Count));
        Assert.Equal(first.Count, second.Count);
        for (int i = 0; i < first.Count; i++)
        {
            Assert.Equal(first[i].Id, second[i].Id);
            Assert.Equal(first[i].Kind, second[i].Kind);
        }
    }

    /// <summary>
    /// BranchSites and the complexity count must agree at every shape, so
    /// every decision the count charges is one whose outcomes are recorded
    /// (#42): <c>cc == 1 + nonTableSites + tableRowSites − tables</c>, a
    /// table charging (rows − 1) as a match charges (arms − 1). Each fixture
    /// also pins the exact CC, so two walks that skip the same subtree cannot
    /// satisfy the equality by both measuring nothing there (#659): the lambda
    /// fixture holds all of its branching inside <c>LambdaExpr.Body</c>.
    /// </summary>
    [Theory]
    [InlineData("statements", 5, """
        module Test.B
        pure Classify(a: Integer, b: Integer, c: Integer): Integer
        {
          if (a > 0 && b > 0) { return 1; }
          if (c < 0) { return -1; } else {
            if (c == 0) { return 0; }
            return 2;
          }
        }
        """)]
    [InlineData("lambda", 5, """
        module Test.B
        pure Classify(xs: List<Integer>, b: Boolean): List<Integer>
        {
          return xs.map(x => match x {
            0 => x
            1 when b => x + 1
            _ => if (x > 9) { x } else { 0 - x }
          });
        }
        """)]
    [InlineData("tables", 5, """
        module Test.B
        pure Bucket(n: Integer, m: Integer): Integer
        {
          let a = table (n) {
            (0) => 0
            (1) => 1
            (_) => -1
          };
          if (m > 0) { return a; }
          return table (m) {
            (0) => 5
            (_) => 6
          };
        }
        """)]
    public void Site_Count_Aligns_With_CyclomaticComplexity(string shape, int expectedCc, string source)
    {
        var func = ParseFunction(source);

        var sites = FunctionMeasures.Sites(func).ToList();
        var nonTableSites = sites.Count(s => s.Kind != BranchKind.TableRow);
        var tableRowSites = sites.Count(s => s.Kind == BranchKind.TableRow);
        var cc = FunctionMeasures.Complexity(func);

        Assert.Equal(
            (shape, expectedCc, expectedCc),
            (shape, cc, 1 + nonTableSites + tableRowSites - Tables(func.Body!)));
    }

    /// <summary>The tables in evaluated positions under <paramref name="node"/>.</summary>
    private static int Tables(AstNode node) =>
        (node is TableExpr ? 1 : 0) + AstWalk.EvaluatedChildren(node).Sum(Tables);

    [Fact]
    public void Table_Expression_Produces_One_Site_Per_Row()
    {
        var func = ParseFunction("""
            module Test.B
            pure Bucket(n: Integer): Integer
            {
              return table (n) {
                (0)  => 0
                (1)  => 1
                (_)  => -1
              };
            }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();

        // 3 rows → 3 TableRow sites: every row is an outcome. CC counts
        // (rows - 1), the first row being the natural through-path.
        Assert.Equal(3, sites.Count);
        Assert.All(sites, s => Assert.Equal(BranchKind.TableRow, s.Kind));
    }

    [Fact]
    public void Let_Statement_Recurses_Into_Initialiser_For_Branch_Sites()
    {
        // The initialiser of a `let` can itself contain a match expression;
        // those arms must contribute branch sites to the function's count.
        var func = ParseFunction("""
            module Test.B
            pure Pick(n: Integer): Integer
            {
              let bucket = match n {
                0 => 100
                _ => 0
              };
              return bucket;
            }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();

        // 2 arms → 1 MatchArm site (arms - 1).
        Assert.Single(sites);
        Assert.Equal(BranchKind.MatchArm, sites[0].Kind);
    }

    [Fact]
    public void Match_Guard_On_Arm_Adds_MatchGuard_Site()
    {
        // The parser does not yet surface guard syntax (`when` on match
        // arms), so we build the AST directly to exercise the MatchGuard
        // branch in BranchSites.Enumerate. Guards the contract: if the
        // parser ever wires guards up, the enumerator already counts them.
        var loc = new SourceLocation(1, 1);
        var subject = new IdentifierExpr("n", loc);
        var guard = new BinaryExpr(
            new IdentifierExpr("n", loc), "&&", new IdentifierExpr("n", loc), loc);
        var lit1 = new LiteralExpr(LiteralKind.Integer, "1", loc);
        var lit0 = new LiteralExpr(LiteralKind.Integer, "0", loc);
        var arm1 = new MatchArm(new IdentifierExpr("_", loc), Guard: guard, Body: lit1, Location: loc);
        var arm2 = new MatchArm(new IdentifierExpr("_", loc), Guard: null, Body: lit0, Location: loc);
        var matchExpr = new MatchExpr(subject, new[] { arm1, arm2 }, loc);
        var body = new Block(
            Statements: System.Array.Empty<AstNode>(),
            TrailingExpr: new ReturnStatement(matchExpr, loc),
            Location: loc);
        var func = new FunctionDecl(
            Kind: FunctionKind.Pure,
            Name: "Synth",
            Params: System.Array.Empty<ParamDecl>(),
            ReturnType: new TypeRef("Integer", System.Array.Empty<TypeRef>(), loc),
            Rejects: null,
            Capabilities: System.Array.Empty<string>(),
            Checks: System.Array.Empty<CheckClause>(),
            VerifyBlocks: System.Array.Empty<VerifyBlock>(),
            Body: body,
            Doc: null,
            Fulfills: System.Array.Empty<string>(),
            Location: loc);

        var sites = FunctionMeasures.Sites(func).ToList();

        // 2 arms → 1 MatchArm site; arm1's guard → 1 MatchGuard site;
        // guard contains an `&&` → 1 AndOperator site.
        Assert.Contains(sites, s => s.Kind == BranchKind.MatchGuard);
        Assert.Contains(sites, s => s.Kind == BranchKind.MatchArm);
        Assert.Contains(sites, s => s.Kind == BranchKind.AndOperator);
    }

    [Fact]
    public void Match_Nested_In_Call_Argument_Is_Counted()
    {
        // Regression for the Gemini-flagged traversal gap: a match
        // expression passed as a call argument must contribute its arms
        // to the caller's branch site count (and to CyclomaticComplexity.Of).
        var func = ParseFunction("""
            module Test.B
            pure Pick(n: Integer): Option<Integer>
            {
              return Some(match n {
                0 => 0
                1 => 1
                _ => -1
              });
            }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();
        var cc = FunctionMeasures.Complexity(func);

        // 3 arms → 2 MatchArm sites
        Assert.Equal(2, sites.Count(s => s.Kind == BranchKind.MatchArm));
        // Invariant must still hold: CC == sites + 1
        Assert.Equal(cc, sites.Count + 1);
    }

    [Fact]
    public void Match_Inside_If_Condition_Is_Counted()
    {
        // A match expression that evaluates to Boolean and appears as the
        // condition of an if must contribute its arms. The old walker
        // only handled BinaryExpr inside CollectFromCondition; everything
        // else (including a match) was silently dropped.
        var func = ParseFunction("""
            module Test.B
            pure Classify(n: Integer): Integer
            {
              if (match n {
                  0 => true
                  _ => false
                }) { return 1; }
              return 0;
            }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();
        var cc = FunctionMeasures.Complexity(func);

        // 1 If site + 1 MatchArm site (2 arms - 1) = 2 total.
        Assert.Contains(sites, s => s.Kind == BranchKind.If);
        Assert.Contains(sites, s => s.Kind == BranchKind.MatchArm);
        Assert.Equal(cc, sites.Count + 1);
    }

    [Fact]
    public void Match_Inside_With_Update_Field_Is_Counted()
    {
        // `record with { Field: match … }` — value inside a with-update
        // must be walked. Previously dropped because WithExpr wasn't in
        // CollectFromNode's switch.
        var func = ParseFunction("""
            module Test.B

            shape Order {
              Id: Integer
              Status: Integer
            }

            pure UpdateStatus(o: Order, n: Integer): Order
            {
              return o with {
                Status: match n {
                  0 => 0
                  _ => 1
                }
              };
            }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();
        var cc = FunctionMeasures.Complexity(func);

        Assert.Equal(1, sites.Count(s => s.Kind == BranchKind.MatchArm));
        Assert.Equal(cc, sites.Count + 1);
    }

    [Fact]
    public void Site_Count_Aligns_With_CyclomaticComplexity_For_Nested_Container_Shapes()
    {
        // Invariant: the equality `cc == branchSites + 1` must hold even
        // after extending traversal to container expressions. If either
        // walker drifts (one walks a node the other doesn't), the report's
        // decisions stop matching the branch ids the runtime records.
        var func = ParseFunction("""
            module Test.B
            pure Mix(a: Integer, b: Integer): Option<Integer>
            {
              if (a > 0 && (match b {
                  0 => true
                  _ => false
                })) {
                return Some(match a {
                  1 => 1
                  2 => 2
                  _ => -1
                });
              }
              return None;
            }
            """);

        var siteCount = FunctionMeasures.Sites(func).Count();
        var cc = FunctionMeasures.Complexity(func);

        Assert.Equal(cc, siteCount + 1);
    }

    [Fact]
    public void Walker_Handles_All_Common_Container_Shapes_Without_Drift()
    {
        // Exercise as many of the container-expression cases as possible in
        // one realistic shape: emit statement, member access, index, list,
        // construct, with-update, unary, rounded division. None of these
        // introduce branch sites on their own; the test is here as a smoke
        // guard so adding new container kinds isn't silently dropped.
        var func = ParseFunction("""
            module Test.B

            shape Order {
              Id: Integer
              Total: Decimal
              Items: List<Integer>
            }

            union OrderEvent {
              Paid(Total: Decimal)
            }

            contextual Touch(o: Order): Order
              using [Moment]
            {
              let avg = o.Total / 4;
              let neg = -o.Id;
              let first = o.Items[0];
              let evt = OrderEvent.Paid(avg);
              emit evt;
              return o with { Total: avg };
            }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();
        var cc = FunctionMeasures.Complexity(func);

        // No branching constructs → 0 sites and CC=1. The test exists to
        // exercise the container-recursion code paths; if any container
        // case throws or under-walks, this fails or drifts.
        Assert.Empty(sites);
        Assert.Equal(1, cc);
    }

    [Fact]
    public void Walker_Handles_If_Expression_And_Branching_Containers()
    {
        // Combine an IfExpr (value-producing ternary form) with a nested
        // MatchExpr inside the with-update assignment value. Confirms both
        // the IfExpr branch case and the with-recursion find nested decisions.
        var func = ParseFunction("""
            module Test.B

            shape Box { Id: Integer }

            pure Pick(box: Box, flag: Boolean): Box
            {
              return box with {
                Id: if (flag) {
                  match box.Id {
                    0 => 100
                    _ => box.Id + 1
                  }
                } else {
                  0
                }
              };
            }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();
        var cc = FunctionMeasures.Complexity(func);

        // IfExpr (+1) + MatchExpr 2 arms (+1) = 2 branch sites.
        Assert.Equal(2, sites.Count);
        Assert.Contains(sites, s => s.Kind == BranchKind.If);
        Assert.Contains(sites, s => s.Kind == BranchKind.MatchArm);
        Assert.Equal(cc, sites.Count + 1);
    }

    [Fact]
    public void Walker_Handles_Indexed_Field_Assignment_And_Lists()
    {
        // IndexedFieldAssignment (`o with { Items[0]: x }`) and ListExpr
        // are both container shapes the walker must recurse through.
        // Coverage gap regression: the foreach loops in those cases were
        // never visited because no test exercised either AST shape.
        var func = ParseFunction("""
            module Test.B

            shape Order {
              Id: Integer
              Items: List<Integer>
            }

            pure Update(o: Order, n: Integer): Order
              verify "two-element list" {
                (Order { Id: 1, Items: [1, 2] }, 99)
                  == Order { Id: 1, Items: [99, 2] }
              }
            {
              return o with { Items[0]: n };
            }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();
        var cc = FunctionMeasures.Complexity(func);

        // No branching constructs → 0 sites, CC=1. The test exists to
        // exercise the recursion paths for IndexedFieldAssignment and
        // ListExpr; if either is missed (no recursion into the segment
        // index or list elements), the walker silently drops nested
        // branches in real code.
        Assert.Empty(sites);
        Assert.Equal(1, cc);
    }

    [Fact]
    public void Walker_Handles_Reject_And_Emit_Statement_Children()
    {
        // RejectStatement.Error and EmitStatement.Event can themselves
        // contain nested branching (e.g. reject (match status { … }) ).
        // Walker must recurse to count those arms.
        var func = ParseFunction("""
            module Test.B

            error E {
              Bad(Reason: Integer)
            }

            pure Throw(n: Integer): Integer
              rejects E
            {
              reject E.Bad(match n {
                0 => 1
                _ => 2
              });
            }
            """);

        var sites = FunctionMeasures.Sites(func).ToList();
        var cc = FunctionMeasures.Complexity(func);

        // 2 arms → 1 MatchArm site. Confirms RejectStatement walked into.
        Assert.Equal(1, sites.Count(s => s.Kind == BranchKind.MatchArm));
        Assert.Equal(cc, sites.Count + 1);
    }

    [Fact]
    public void Function_Calls_Are_Not_Traced()
    {
        // Per the 2026-05-27 grilling Q5: function calls into other
        // Trulic functions are explicitly excluded from trace
        // fingerprinting (trace explosion, modular reasoning). The
        // caller's branch site count must not change when its callee
        // grows branches.
        var module = TrulicParser.Parse("""
            module Test.B
            pure Helper(n: Integer): Integer
            {
              if (n > 0) { return n; }
              return 0;
            }
            pure Caller(n: Integer): Integer { return Helper(n) * 2; }
            """);

        var caller = module.Declarations.OfType<FunctionDecl>()
            .First(f => f.Name == "Caller");
        var sites = FunctionMeasures.Sites(caller).ToList();

        Assert.Empty(sites);
    }
}
