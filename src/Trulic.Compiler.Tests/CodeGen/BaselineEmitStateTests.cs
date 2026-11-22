using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public sealed class BaselineEmitStateTests
{
    [Fact]
    public void EmitVariant_IsByteIdenticalToFullEmitProjectAcrossMultiModuleSubstitutions()
    {
        IReadOnlyList<ModuleDecl> baseline =
        [
            TrulicParser.Parse("""
                module Probe.EmitLeaf
                pure Calc(n: Integer): Integer
                  verify "calc" { (2) == 3 }
                {
                  if (n > 0) {
                    return n + 1;
                  }
                  return 0;
                }
                """),
            TrulicParser.Parse("""
                module Probe.EmitMid
                import Probe.EmitLeaf
                pure UseCalc(n: Integer): Integer
                  verify "use" { (2) == 6 }
                { return Calc(n) * 2; }
                """),
            TrulicParser.Parse("""
                module Probe.EmitUnrelated
                pure Other(x: Integer): Integer
                  verify "other" { (1) == 2 }
                {
                  if (x > 0) {
                    return x + 1;
                  }
                  return 0;
                }
                """),
        ];
        IReadOnlyList<string> paths = ["leaf.trulic", "mid.trulic", "unrelated.trulic"];

        var state = CodeGenPipeline.CreateBaselineEmitState(baseline, paths, config: null, computeLogicHashes: false);

        // 1. Mutate leaf body (keeps branch count)
        var mutatedLeaf = TrulicParser.Parse("""
            module Probe.EmitLeaf
            pure Calc(n: Integer): Integer
              verify "calc" { (2) == 3 }
            {
              if (n >= 0) {
                return n + 2;
              }
              return 0;
            }
            """);
        // 2. Mutate leaf removing an if branch (shifts branch IDs for downstream modules)
        var branchShiftLeaf = TrulicParser.Parse("""
            module Probe.EmitLeaf
            pure Calc(n: Integer): Integer
              verify "calc" { (2) == 3 }
            { return n + 1; }
            """);
        // 3. Mutate unrelated module
        var mutatedUnrelated = TrulicParser.Parse("""
            module Probe.EmitUnrelated
            pure Other(x: Integer): Integer
              verify "other" { (1) == 2 }
            {
              if (x < 0) {
                return x + 1;
              }
              return 0;
            }
            """);

        var cases = new IReadOnlyList<ModuleDecl>[]
        {
            [mutatedLeaf, baseline[1], baseline[2]],
            [branchShiftLeaf, baseline[1], baseline[2]],
            [baseline[0], baseline[1], mutatedUnrelated],
        };

        foreach (var variant in cases)
        {
            var expected = CodeGenPipeline.EmitProject(variant, paths, config: null, computeLogicHashes: false).ToList();
            var actual = state.EmitVariant(variant, paths);
            Assert.Equal(expected, actual);
        }
    }
}
