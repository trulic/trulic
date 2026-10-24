using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="BranchSites"/>, the shared enumerator of
/// branch decision points used by both <see cref="ComplexityAnalyzer"/>
/// (for TCC-derived <c>RequiredDistinctTraces</c> counting) and the
/// emitter (for injecting <c>ctx.RecordBranch</c> calls at the same
/// points). Single source of truth so the analyzer's required count
/// and the runtime's trace recording cannot drift (#42).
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

        var sites = BranchSites.Enumerate(func).ToList();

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

        var sites = BranchSites.Enumerate(func).ToList();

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

        var sites = BranchSites.Enumerate(func).ToList();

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

        var sites = BranchSites.Enumerate(func).ToList();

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

        var sites = BranchSites.Enumerate(func).ToList();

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

        var sites = BranchSites.Enumerate(func).ToList();

        // 3 arms → 2 MatchArm sites (TCC counts arms - 1)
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

        var first = BranchSites.Enumerate(func).ToList();
        var second = BranchSites.Enumerate(func).ToList();

        Assert.Equal(first.Select(s => s.Id), Enumerable.Range(0, first.Count));
        Assert.Equal(first.Count, second.Count);
        for (int i = 0; i < first.Count; i++)
        {
            Assert.Equal(first[i].Id, second[i].Id);
            Assert.Equal(first[i].Kind, second[i].Kind);
        }
    }

    /// <summary>
    /// BranchSites and ComputeTCC must agree at every shape so that
    /// RequiredDistinctTraces derived from TCC is satisfiable by trace
    /// recording (#42): <c>tcc == nonTableSites + 1</c>. Each fixture also pins
    /// the exact TCC, so two walks that skip the same subtree cannot satisfy
    /// the equality by both measuring nothing there (#659): the lambda fixture
    /// holds all of its branching inside <c>LambdaExpr.Body</c>.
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
    public void Site_Count_Aligns_With_ComputeTCC(string shape, int expectedTcc, string source)
    {
        var func = ParseFunction(source);

        var siteCount = BranchSites.Enumerate(func).Count(s => s.Kind != BranchKind.TableRow);
        var tcc = ComplexityAnalyzer.ComputeTCC(func);

        Assert.Equal((shape, expectedTcc, expectedTcc), (shape, tcc, siteCount + 1));
    }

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

        var sites = BranchSites.Enumerate(func).ToList();

        // 3 rows → 3 TableRow sites. Unlike match, table counts every row
        // (no "natural through-path" deduction).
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

        var sites = BranchSites.Enumerate(func).ToList();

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

        var sites = BranchSites.Enumerate(func).ToList();

        // 2 arms → 1 MatchArm site; arm1's guard → 1 MatchGuard site;
        // guard contains an `&&` → 1 AndOperator site.
        Assert.Contains(sites, s => s.Kind == BranchKind.MatchGuard);
        Assert.Contains(sites, s => s.Kind == BranchKind.MatchArm);
        Assert.Contains(sites, s => s.Kind == BranchKind.AndOperator);
    }

    // -------------------------------------------------------------------------
    // #403: achievable distinct traces vs the TCC-derived requirement.
    // -------------------------------------------------------------------------

    [Fact]
    public void Guard_Heavy_Match_Can_Produce_The_Required_Distinct_Traces()
    {
        // The issue's exact shape: a 2-arm match whose first arm carries a
        // guard with six `&&`. TCC = 1 + 1 (second arm) + 1 (guard) + 6 (&&)
        // = 9 → 3 required distinct traces. Arm-index recording alone yields
        // 2 fingerprints — unsatisfiable. Recording the guard's outcome path
        // yields 8: the all-true path selects arm 0, and each of the seven
        // conjuncts can veto the guard into arm 1.
        var func = ParseFunction("""
            module Test.B
            pure Pick(a: Boolean, b: Boolean, c: Boolean, d: Boolean, e: Boolean, f: Boolean, g: Boolean): Integer
            {
              return match a {
                _ when a && b && c && d && e && f && g => 1
                _ => 0
              };
            }
            """);

        Assert.Equal(9, ComplexityAnalyzer.ComputeTCC(func));
        Assert.Equal(3, ComplexityAnalyzer.RequiredDistinctTraces(func));
        Assert.Equal(8, BranchSites.AchievableDistinctTraces(func));
    }

    [Fact]
    public void Unguarded_Match_Achieves_Exactly_Its_Arm_Count()
    {
        // Regression: guard recording is additive. A guard-free match still
        // fingerprints one path per arm, so nothing about existing code's
        // achievable count (or its recorded traces) moves.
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

        Assert.Equal(3, ComplexityAnalyzer.ComputeTCC(func));
        Assert.Equal(1, ComplexityAnalyzer.RequiredDistinctTraces(func));
        Assert.Equal(3, BranchSites.AchievableDistinctTraces(func));
    }

    [Theory]
    // One guard, no boolean operators: true selects arm 0, false falls to
    // arm 1 → 2 paths (the arm count, since the guard adds no spine leaves).
    [InlineData("_ when a => 1\n    _ => 0", 3, 2)]
    // Guard on the last arm: it can be vetoed, but then nothing follows, so
    // only the arms remain reachable.
    // (A lowercase name at the top binds the whole value under D16, #1241,
    // so the first arm is the literal `true`.)
    [InlineData("true => 1\n    _ when b => 0", 3, 2)]
    // Two guarded arms: arm 0 (1) + arm 1 (guard-0 false: 1) + arm 2
    // (both guards false: 1) = 3.
    [InlineData("_ when a => 1\n    _ when b => 2\n    _ => 0", 5, 3)]
    // Compound guard: `a && b` has 3 outcome paths (fail at a, fail at b,
    // both true) → 1 for arm 0 plus 2 fall-throughs into arm 1.
    [InlineData("_ when a && b => 1\n    _ => 0", 4, 3)]
    // Nested spine: `a && (b || c)` — two ways to satisfy the guard
    // (`a,b` / `a,!b,c`) and two ways to veto it (`!a` / `a,!b,!c`).
    [InlineData("_ when a && (b || c) => 1\n    _ => 0", 5, 4)]
    public void Guarded_Match_Shapes_Achieve_At_Least_The_Required_Traces(
        string arms, int expectedTcc, int expectedAchievable)
    {
        var func = ParseFunction($$"""
            module Test.B
            pure Pick(a: Boolean, b: Boolean, c: Boolean): Integer
            {
              return match a {
                {{arms}}
              };
            }
            """);

        Assert.Equal(expectedTcc, ComplexityAnalyzer.ComputeTCC(func));
        Assert.Equal(expectedAchievable, BranchSites.AchievableDistinctTraces(func));
        // The invariant #403 exists to restore: the obligation is reachable.
        Assert.True(
            ComplexityAnalyzer.RequiredDistinctTraces(func) <= expectedAchievable,
            $"required {ComplexityAnalyzer.RequiredDistinctTraces(func)} > achievable {expectedAchievable}");
    }

    [Fact]
    public void Guard_Containing_A_Match_Multiplies_Its_Outcome_Paths()
    {
        // A decision nested inside a guard operand is recorded ahead of the
        // guard leaf, so its arms multiply the guard's outcome paths rather
        // than being counted by TCC and then lost.
        var func = ParseFunction("""
            module Test.B
            pure Pick(a: Boolean, n: Integer): Integer
            {
              return match a {
                _ when (match n { 0 => true
                                  _ => false }) => 1
                _ => 0
              };
            }
            """);

        // TCC = 1 + 1 (second arm of the outer match) + 1 (guard)
        //     + 1 (inner match's second arm) = 4.
        Assert.Equal(4, ComplexityAnalyzer.ComputeTCC(func));
        // The inner match doubles both guard polarities: 2 ways into arm 0,
        // 2 ways into arm 1.
        Assert.Equal(4, BranchSites.AchievableDistinctTraces(func));
    }

    [Fact]
    public void And_Operators_In_An_If_Condition_Remain_Unrecorded()
    {
        // Documented blind spot, unchanged by #403: `&&` inside an `if`
        // condition is charged to TCC but never recorded, so a
        // condition-heavy single `if` is still charged more than it can
        // produce. Pinned so the gap is visible rather than folklore.
        var func = ParseFunction("""
            module Test.B
            pure Classify(a: Boolean, b: Boolean, c: Boolean, d: Boolean, e: Boolean, f: Boolean, g: Boolean): Integer
            {
              if (a && b && c && d && e && f && g) { return 1; }
              return 0;
            }
            """);

        Assert.Equal(8, ComplexityAnalyzer.ComputeTCC(func));
        Assert.Equal(2, ComplexityAnalyzer.RequiredDistinctTraces(func));
        Assert.Equal(2, BranchSites.AchievableDistinctTraces(func));
    }

    [Fact]
    public void Sequential_And_Nested_Decisions_Compose_Achievable_Traces()
    {
        // Sequential decisions multiply (an if then a match), and a table's
        // rows are exclusive outcomes that add.
        var func = ParseFunction("""
            module Test.B
            pure Mix(n: Integer, m: Integer): Integer
            {
              let bucket = table (m) {
                (0) => 0
                (1) => 1
                (_) => -1
              };
              if (n > 0) {
                return bucket;
              }
              return match n {
                0 => 0
                _ => bucket
              };
            }
            """);

        // 3 table rows × (if: then + else) × (match: 2 arms) = 3 × 2 × 2 = 12.
        Assert.Equal(12, BranchSites.AchievableDistinctTraces(func));
    }

    [Fact]
    public void Match_Nested_In_Call_Argument_Is_Counted()
    {
        // Regression for the Gemini-flagged traversal gap: a match
        // expression passed as a call argument must contribute its arms
        // to the caller's branch site count (and to ComputeTCC).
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

        var sites = BranchSites.Enumerate(func).ToList();
        var tcc = ComplexityAnalyzer.ComputeTCC(func);

        // 3 arms → 2 MatchArm sites
        Assert.Equal(2, sites.Count(s => s.Kind == BranchKind.MatchArm));
        // Invariant must still hold: TCC == sites + 1
        Assert.Equal(tcc, sites.Count + 1);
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

        var sites = BranchSites.Enumerate(func).ToList();
        var tcc = ComplexityAnalyzer.ComputeTCC(func);

        // 1 If site + 1 MatchArm site (2 arms - 1) = 2 total.
        Assert.Contains(sites, s => s.Kind == BranchKind.If);
        Assert.Contains(sites, s => s.Kind == BranchKind.MatchArm);
        Assert.Equal(tcc, sites.Count + 1);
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

        var sites = BranchSites.Enumerate(func).ToList();
        var tcc = ComplexityAnalyzer.ComputeTCC(func);

        Assert.Equal(1, sites.Count(s => s.Kind == BranchKind.MatchArm));
        Assert.Equal(tcc, sites.Count + 1);
    }

    [Fact]
    public void Site_Count_Aligns_With_ComputeTCC_For_Nested_Container_Shapes()
    {
        // Invariant: the equality `tcc == branchSites + 1` must hold even
        // after extending traversal to container expressions. If either
        // walker drifts (one walks a node the other doesn't), the runtime
        // can never satisfy the analyzer's required-distinct-traces count.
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

        var siteCount = BranchSites.Enumerate(func).Count();
        var tcc = ComplexityAnalyzer.ComputeTCC(func);

        Assert.Equal(tcc, siteCount + 1);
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

        var sites = BranchSites.Enumerate(func).ToList();
        var tcc = ComplexityAnalyzer.ComputeTCC(func);

        // No branching constructs → 0 sites and TCC=1. The test exists to
        // exercise the container-recursion code paths; if any container
        // case throws or under-walks, this fails or drifts.
        Assert.Empty(sites);
        Assert.Equal(1, tcc);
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

        var sites = BranchSites.Enumerate(func).ToList();
        var tcc = ComplexityAnalyzer.ComputeTCC(func);

        // IfExpr (+1) + MatchExpr 2 arms (+1) = 2 branch sites.
        Assert.Equal(2, sites.Count);
        Assert.Contains(sites, s => s.Kind == BranchKind.If);
        Assert.Contains(sites, s => s.Kind == BranchKind.MatchArm);
        Assert.Equal(tcc, sites.Count + 1);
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

        var sites = BranchSites.Enumerate(func).ToList();
        var tcc = ComplexityAnalyzer.ComputeTCC(func);

        // No branching constructs → 0 sites, TCC=1. The test exists to
        // exercise the recursion paths for IndexedFieldAssignment and
        // ListExpr; if either is missed (no recursion into the segment
        // index or list elements), the walker silently drops nested
        // branches in real code.
        Assert.Empty(sites);
        Assert.Equal(1, tcc);
        // RequiredDistinctTraces exercises CollectTables on the function body
        // too, walking the same containers.
        Assert.True(ComplexityAnalyzer.RequiredDistinctTraces(func) >= 1);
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

        var sites = BranchSites.Enumerate(func).ToList();
        var tcc = ComplexityAnalyzer.ComputeTCC(func);

        // 2 arms → 1 MatchArm site. Confirms RejectStatement walked into.
        Assert.Equal(1, sites.Count(s => s.Kind == BranchKind.MatchArm));
        Assert.Equal(tcc, sites.Count + 1);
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
        var sites = BranchSites.Enumerate(caller).ToList();

        Assert.Empty(sites);
    }
}
