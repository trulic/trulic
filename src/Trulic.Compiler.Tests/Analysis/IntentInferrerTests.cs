using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class IntentInferrerTests
{
    private static ModuleDecl ParseModule(string source) =>
        TrulicParser.Parse(source);

    [Fact]
    public void Function_WithEmitStatement_InfersEmitType()
    {
        var module = ParseModule("""
            module Test.Infer
            union OrderEvent { Created(Id: String) }
            pure Process(id: String): String {
              emit OrderEvent.Created(id);
              return id;
            }
            """);

        var result = IntentInferrer.InferEmits(module);

        Assert.True(result.ContainsKey("Process"));
        Assert.Equal("OrderEvent", result["Process"]);
    }

    [Fact]
    public void Function_WithoutEmitStatement_NoInferredEmits()
    {
        var module = ParseModule("""
            module Test.Infer
            pure Identity(x: String): String {
              return x;
            }
            """);

        var result = IntentInferrer.InferEmits(module);

        Assert.False(result.ContainsKey("Identity"));
    }

    [Fact]
    public void TransitiveCaller_InheritsEmitType()
    {
        var module = ParseModule("""
            module Test.Infer
            union OrderEvent { Created(Id: String) }

            pure EmitEvent(id: String): String {
              emit OrderEvent.Created(id);
              return id;
            }

            pure Process(id: String): String {
              return EmitEvent(id);
            }
            """);

        var result = IntentInferrer.InferEmits(module);

        Assert.True(result.ContainsKey("EmitEvent"));
        Assert.Equal("OrderEvent", result["EmitEvent"]);
        Assert.True(result.ContainsKey("Process"));
        Assert.Equal("OrderEvent", result["Process"]);
    }

    [Fact]
    public void EmitInIfBranch_InfersEmitType()
    {
        var module = ParseModule("""
            module Test.Infer
            union OrderEvent { Created(Id: String) }
            pure Process(id: String): String {
              if (id == "ok") {
                emit OrderEvent.Created(id);
                return id;
              } else {
                return id;
              }
            }
            """);

        var result = IntentInferrer.InferEmits(module);

        Assert.True(result.ContainsKey("Process"));
        Assert.Equal("OrderEvent", result["Process"]);
    }

    [Fact]
    public void EmitInMatchArm_InfersEmitType()
    {
        var module = ParseModule("""
            module Test.Infer
            union OrderEvent { Submitted(Id: String) }
            pure Process(status: String): String {
              match status {
                "draft" => {
                  emit OrderEvent.Submitted("123");
                  return "submitted";
                }
                _ => return status
              };
            }
            """);

        var result = IntentInferrer.InferEmits(module);

        Assert.True(result.ContainsKey("Process"));
        Assert.Equal("OrderEvent", result["Process"]);
    }
}
