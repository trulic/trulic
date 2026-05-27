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

    [Fact]
    public void Site_Count_Aligns_With_ComputeTCC()
    {
        // BranchSites and ComputeTCC must agree at every shape so that
        // RequiredDistinctTraces derived from TCC is satisfiable by trace
        // recording (#42). The invariant: branchSites + 1 == TCC.
        var func = ParseFunction("""
            module Test.B
            pure Classify(a: Integer, b: Integer, c: Integer): Integer
            {
              if (a > 0 && b > 0) { return 1; }
              if (c < 0) { return -1; } else {
                if (c == 0) { return 0; }
                return 2;
              }
            }
            """);

        var siteCount = BranchSites.Enumerate(func).Count();
        var tcc = ComplexityAnalyzer.ComputeTCC(func);

        Assert.Equal(tcc, siteCount + 1);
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
