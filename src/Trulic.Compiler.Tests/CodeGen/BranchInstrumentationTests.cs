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
    public void Function_Without_Verify_Is_Instrumented()
    {
        var code = EmitFunctionBodies("""
            module Test.B

            pure Classify(n: Integer): Integer
            {
              if (n > 0) { return 1; }
              return 0;
            }
            """);

        // A row counts wherever it runs (#1278 D): a function with no verify
        // block of its own still records its branches, so a caller's row
        // credits them. Outside a verify run a record reads one AsyncLocal
        // and does nothing (VerificationContext.RecordBranch).
        Assert.Contains("VerificationContext.RecordBranch(0, 1)", code);
        Assert.Contains("VerificationContext.RecordBranch(0, 0)", code);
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
    public void Guarded_Match_Records_A_Guard_Outcome_Per_Short_Circuit_Leaf()
    {
        // #403: guard outcomes are recorded. The match takes branch id 0; the
        // guard on its first arm takes id 1 and records one outcome per leaf
        // of its short-circuit spine — leaf i reports outcome 2i when false
        // and 2i+1 when true. Each is an outcome a row owes (#302), so
        // recording the arm alone would leave the guard's sides unjudged.
        var code = EmitFunctionBodies("""
            module Test.B

            pure Pick(a: Boolean, b: Boolean): Integer
              verify "guard paths" {
                (true, true) == 1
                (false, true) == 0
                (true, false) == 0
              }
            {
              return match a {
                _ when a && b => 1
                _ => 0
              };
            }
            """);

        Assert.Contains("VerificationContext.RecordGuard(1, 0, 1, a)", code);
        Assert.Contains("VerificationContext.RecordGuard(1, 2, 3, b)", code);
        // The arm-index recording is unchanged — guard recording is additive.
        Assert.Contains("VerificationContext.RecordBranchTaken(0, 0) ? 1 : default!)", code);
        Assert.Contains("VerificationContext.RecordBranchTaken(0, 1) ? 0 : default!)", code);
    }

    [Fact]
    public void Unguarded_Match_Emits_No_Guard_Records()
    {
        // The additive contract: a guard-free body must fingerprint exactly as
        // it did before #403 — same branch ids, no extra records. Otherwise
        // every cached trace and proof for existing code would be invalidated.
        var code = EmitFunctionBodies("""
            module Test.B

            pure Classify(n: Integer): String
              verify "arms" {
                (10) == "big"
                (1) == "small"
              }
            {
              return match n {
                >= 10 => "big"
                _ => "small"
              };
            }
            """);

        Assert.DoesNotContain("RecordGuard(", code);
        Assert.Contains("VerificationContext.RecordBranchTaken(0, 0) ? \"big\" : default!)", code);
        Assert.Contains("VerificationContext.RecordBranchTaken(0, 1) ? \"small\" : default!)", code);
    }

    [Fact]
    public void Guard_On_Statement_Shaped_Match_Records_Guard_Outcomes()
    {
        // Statement-position matches lower to a C# `switch` statement, whose
        // `case … when …` clause hosts the same guard instrumentation as the
        // switch-expression form.
        var code = EmitFunctionBodies("""
            module Test.B

            pure Pick(a: Boolean, b: Boolean): Integer
              verify "guard paths" {
                (true, true) == 1
                (false, true) == 0
              }
            {
              match a {
                _ when a || b => {
                  return 1;
                }
                _ => {
                  return 0;
                }
              };
            }
            """);

        Assert.Contains("VerificationContext.RecordGuard(1, 0, 1, a)", code);
        Assert.Contains("VerificationContext.RecordGuard(1, 2, 3, b)", code);
        Assert.Contains("VerificationContext.RecordBranch(0, 0)", code);
        Assert.Contains("VerificationContext.RecordBranch(0, 1)", code);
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
