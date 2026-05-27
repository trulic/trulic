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
