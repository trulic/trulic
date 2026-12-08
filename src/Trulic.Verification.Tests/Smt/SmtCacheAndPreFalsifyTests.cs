using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class SmtCacheAndPreFalsifyTests
{
    [Fact]
    public void UnsatCacheKey_DistinguishesCoreFallbackMode()
    {
        const string query = "(declare-const x Int) (assert (< x 0)) (assert (> x 0))";
        var withFallback = SmtWorkerProtocol.UnsatCacheKey(query, coreFallback: true);
        var withoutFallback = SmtWorkerProtocol.UnsatCacheKey(query, coreFallback: false);
        Assert.NotEqual(withFallback, withoutFallback);
    }

    [Fact]
    public void PreFalsifyLanding_FalsifiesViolatedRoundingGrid_AndDoesNotFalsifyValidLanding()
    {
        const string validSource = """
            module PreFalsify.Sample

            type Cents: Rational
              check value >= 0.0 rejects Negative
              check value == value rounded Floor by 0.01 rejects OffGrid
              verify "cents" {
                (0.0) == 0.0
                (0.01) == 0.01
                (-0.01) rejects Negative
                (0.001) rejects OffGrid
              }

            pure Half(total: Cents): Cents
              verify "half" {
                (1.00) == 0.50
                (0.01) == 0.00
              }
            {
              return (total / 2.0) rounded Floor by 0.01;
            }
            """;

        var brokenSource = validSource.Replace(
            "return (total / 2.0) rounded Floor by 0.01;",
            "return (total / 2.0) rounded Floor by 0.001;",
            StringComparison.Ordinal);

        Assert.False(RunPreFalsify(validSource));
        Assert.True(RunPreFalsify(brokenSource));
    }

    private static bool RunPreFalsify(string source)
    {
        var parsed = TrulicParser.Parse(source);
        var analyzed = SemanticAnalyzer.Analyze([parsed]);
        var mod = analyzed.Modules[0];
        var analysis = ModuleAnalysis.Build(mod, analyzed.Modules);
        var fn = mod.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Half");
        var cents = mod.Declarations.OfType<TypeAliasDecl>().Single(a => a.Name == "Cents");
        var retStmt = fn.Body!.Statements.OfType<ReturnStatement>().Single();
        return ConjectureSampler.TryPreFalsifyLanding(
            fn, fn, analysis, [(CheckedType.Of(cents), retStmt.Value)]);
    }
}
