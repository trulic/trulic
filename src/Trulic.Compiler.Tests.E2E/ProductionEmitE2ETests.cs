using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public sealed class ProductionEmitE2ETests
{
    [Fact]
    public void ProductionEmit_OmitsManifestsAndVerificationInstrumentation_AndPreservesRuntimeSemantics()
    {
        const string source = """
            module Demo.ProdEmit

            type Positive: Integer
              check value > 0 rejects DemoError.NonPositive
              verify "positive" {
                (1) == 1
                (0) rejects DemoError.NonPositive
              }

            union Status { Draft, Done }
            error DemoError { NonPositive, BadAmount }

            entity Order {
              Id: Integer
              Amount: Positive
              Status: Status

              transitions on Status {
                init Draft
                Complete(min: Integer): Draft => Done
                  check Amount >= min rejects DemoError.BadAmount

                verify "complete" {
                  Complete(Order.Sample, 5) is { Status: Status.Done }
                  Complete(Order.Sample, 20) rejects DemoError.BadAmount
                }
              }

              example Sample { Id: 1, Amount: 10, Status: Status.Draft }
            }

            pure Compute(x: Integer): Integer
              verify "compute" {
                (5) == 10
                (0) == 0
              }
            {
              if (x > 0) { return x * 2; }
              return 0;
            }
            """;

        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);

        var prod = CodeGenPipeline.EmitProject(analysis.Modules, ["ProdEmit.trulic"], config: null, EmitMode.Production).ToList();
        Assert.NotEmpty(prod);
        Assert.DoesNotContain(prod, f => f.HintName.Contains("__TrulicVerificationManifest", StringComparison.Ordinal));
        Assert.All(prod, f => Assert.DoesNotContain("VerificationContext.", f.SourceText, StringComparison.Ordinal));

        var compilation = RoslynReferences.CreateCompilation(
            prod.Select(f => CSharpSyntaxTree.ParseText(f.SourceText, path: f.HintName)),
            nrtStrict: true);
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, prod, "ProductionEmit must compile NRT-strict");

        RoslynReferences.RunInCollectible(pe, asm =>
        {
            var fn = asm.GetType("Demo.ProdEmit.ProdEmitFunctions")!.GetMethod("Compute")!;
            Assert.Equal(10L, fn.Invoke(null, [5L]));
            Assert.Equal(0L, fn.Invoke(null, [0L]));

            var orderType = asm.GetType("Demo.ProdEmit.Order")!;
            Assert.Null(orderType.GetProperty("Sample"));
            Assert.Null(orderType.GetField("Sample"));
            var positiveType = asm.GetType("Demo.ProdEmit.Positive")!;
            var amountRes = positiveType.GetMethod("Create")!.Invoke(null, [10L])!;
            var amount = amountRes.GetType().GetProperty("Value")!.GetValue(amountRes)!;
            var sample = orderType.GetMethod("Create")!.Invoke(null, [1L, amount])!;
            var complete = asm.GetType("Demo.ProdEmit.OrderTransitions")!.GetMethod("Complete")!;
            var ok = complete.Invoke(null, [sample, 5L])!;
            Assert.Equal(true, ok.GetType().GetProperty("IsOk")!.GetValue(ok));
            var err = complete.Invoke(null, [sample, 20L])!;
            Assert.Equal(false, err.GetType().GetProperty("IsOk")!.GetValue(err));
        });
    }
}
