using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Tests for #42 branch instrumentation in <see cref="ExpressionEmitter"/>:
/// emitted function bodies whose source has verify blocks must call
/// <c>VerificationContext.RecordBranch</c> at every if-branch site, so
/// the runtime can fingerprint distinct execution traces.
/// </summary>
public class BranchInstrumentationTests
{
    private static string EmitFunctionBodies(string source)
    {
        var module = TrulicParser.Parse(source);
        var outputs = CSharpEmitter.Emit(module).ToList();
        return string.Join("\n", outputs.Select(o => o.SourceText));
    }

    [Fact]
    public void Function_With_Verify_And_If_Statement_Emits_RecordBranch_Calls()
    {
        var code = EmitFunctionBodies("""
            module Test.B

            pure Classify(n: Integer): Integer
              verify "positive" {
                (1) == 1
              }
            {
              if (n > 0) { return 1; }
              return 0;
            }
            """);

        // Both outcomes (then and else) of the single if must be recorded.
        Assert.Contains("VerificationContext.RecordBranch(0, 1)", code);
        Assert.Contains("VerificationContext.RecordBranch(0, 0)", code);
    }

    [Fact]
    public void Function_Without_Verify_Skips_Instrumentation()
    {
        var code = EmitFunctionBodies("""
            module Test.B

            pure Classify(n: Integer): Integer
            {
              if (n > 0) { return 1; }
              return 0;
            }
            """);

        // No verify blocks → trace instrumentation is off; production
        // callers pay nothing.
        Assert.DoesNotContain("RecordBranch(", code);
    }

    [Fact]
    public void Nested_If_Gets_Distinct_Branch_Ids()
    {
        var code = EmitFunctionBodies("""
            module Test.B

            pure Classify(a: Integer, b: Integer): Integer
              verify "both" {
                (1, 1) == 1
              }
            {
              if (a > 0) {
                if (b > 0) { return 1; }
                return 0;
              }
              return -1;
            }
            """);

        Assert.Contains("RecordBranch(0, 1)", code);   // outer-if then
        Assert.Contains("RecordBranch(0, 0)", code);   // outer-if else
        Assert.Contains("RecordBranch(1, 1)", code);   // inner-if then
        Assert.Contains("RecordBranch(1, 0)", code);   // inner-if else
    }

    [Fact]
    public void Branch_Counter_Resets_Per_Function()
    {
        // Two functions each with a single if: each should record
        // branch ID 0 (counter resets per function), not ID 1 for the
        // second function.
        var code = EmitFunctionBodies("""
            module Test.B

            pure F1(n: Integer): Integer
              verify "a" { (0) == 0 }
            {
              if (n > 0) { return 1; }
              return 0;
            }

            pure F2(n: Integer): Integer
              verify "b" { (0) == 0 }
            {
              if (n > 0) { return 1; }
              return 0;
            }
            """);

        // Both functions should have RecordBranch(0, *). The counter must
        // not leak across function emission.
        var count = 0;
        var index = 0;
        while ((index = code.IndexOf("RecordBranch(0, ", index, System.StringComparison.Ordinal)) != -1)
        {
            count++;
            index++;
        }
        // Two functions × (then + else) = 4 occurrences of RecordBranch(0, *)
        Assert.Equal(4, count);
    }
}
