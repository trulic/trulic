using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Docs;

public sealed class DocDisclosureTests
{
    [Fact]
    public void SameNamedFieldsUseTheirOwnProtection()
    {
        var functions = Build("""
            module Probe.Fees
            tag Secret redacts
            shape Order {
              Zip: String
              Total: Integer
            }
            shape SealedOrder {
              @Secret Zip: String
              Total: Integer
            }
            pure Fee(order: Order): Integer {
              return match order.Zip {
                "00000" => 1
                _ => 5
              }
              verify "rows" {
                (Order { Zip: "00000", Total: 5 }) == 1
                (Order { Zip: "10001", Total: 2 }) == 5
              }
            }
            pure SealedFee(order: SealedOrder): Integer {
              return match order.Zip {
                "94731" => 1
                _ => 5
              }
              verify "rows" {
                (SealedOrder { Zip: "94731", Total: 5 }) == 1
                (SealedOrder { Zip: "10001", Total: 2 }) == 5
              }
            }
            """).Functions;
        Assert.Equal<DocValue>([new DocValue.Shown("\"00000\"", null), new DocValue.Redacted()],
            functions.Select(f => Assert.IsType<DocRule.Cases>(f.Rule).Arms[0].Pattern));
    }

    [Fact]
    public void TheDefaultOmitsTheWholeBody()
    {
        var function = Build("""
            module Probe.Default
            pure Limit(n: Integer): Integer {
              if (n == 1) { return 1 }
              if (n == 2) { return 2 }
              return 3
              verify "cases" {
                (1) == 1
                (2) == 2
                (3) == 3
              }
            }
            """).Functions.Single();
        Assert.Null(function.Rule);
        Assert.Single(function.Verifications);
    }

    private static DocModule Build(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(module.SyntaxTree.Diagnostics);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return DocSystemBuilder.Build([module], analysis).System.Modules.Single();
    }
}
