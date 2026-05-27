using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Tests for <see cref="ManifestEmitter"/>. The emitter produces a
/// per-module <c>__TrulicVerificationManifest</c> static class whose
/// <c>VerifyEntries</c> array is walked by the unified verification
/// runtime (ADR-0002) to execute each verify assertion.
/// </summary>
public class ManifestEmitterTests
{
    private static string EmitManifest(string source)
    {
        var module = TrulicParser.Parse(source);
        var outputs = ManifestEmitter.Emit(module).ToList();
        return string.Join("\n", outputs.Select(o => o.SourceText));
    }

    [Fact]
    public void Emits_Single_File_Per_Module()
    {
        var module = TrulicParser.Parse("""
            module Test.V

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 4
              }
            {
              return n * 2;
            }

            pure Triple(n: Integer): Integer
              verify "Triple value" {
                (3) == 9
              }
            {
              return n * 3;
            }
            """);

        var outputs = ManifestEmitter.Emit(module).ToList();

        Assert.Single(outputs);
        Assert.EndsWith("__TrulicVerificationManifest.g.cs", outputs[0].HintName);
    }

    [Fact]
    public void Emits_Manifest_Class_With_VerifyEntries()
    {
        var code = EmitManifest("""
            module Test.V

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);

        Assert.Contains("__TrulicVerificationManifest", code);
        Assert.Contains("VerifyEntries", code);
        Assert.Contains("Trulic.Runtime.Verification", code);
    }

    [Fact]
    public void Equality_Verify_Calls_Pass_Or_Fail_On_RunContext()
    {
        var code = EmitManifest("""
            module Test.V

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);

        // Run delegate must invoke the function under test and dispatch
        // pass/fail through the RunContext, not throw Xunit assertions.
        Assert.Contains("ctx.Pass()", code);
        Assert.Contains("ctx.Fail(", code);
        Assert.Contains("Double(", code);
        Assert.DoesNotContain("[Fact]", code);
        Assert.DoesNotContain("Assert.Equal", code);
    }

    [Fact]
    public void Manifest_Entry_Carries_Source_Span()
    {
        var code = EmitManifest("""
            module Test.V

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);

        // Each entry's Name / Block / Line / Column are populated so
        // the runtime can point diagnostics at the .trulic source.
        Assert.Contains("Name:", code);
        Assert.Contains("Block:", code);
        Assert.Contains("Line:", code);
        Assert.Contains("Column:", code);
    }

    [Fact]
    public void LogicHash_Is_Placeholder_Zero_In_V02()
    {
        var code = EmitManifest("""
            module Test.V

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);

        // Per ADR-0002 and #207, LogicHash population is deferred to
        // #207's cache work. Until then the field is shipped at 0 so the
        // manifest contract is locked.
        Assert.Contains("LogicHash: 0UL", code);
    }

    [Fact]
    public void Rejection_Verify_Asserts_Result_Is_Error_With_Variant()
    {
        var code = EmitManifest("""
            module Test.V

            error DivError {
              DivByZero
            }

            pure SafeDiv(a: Integer, b: Integer): Integer
              rejects DivError
              verify "Rejects on zero" {
                (10, 0) rejects DivError.DivByZero
              }
            {
              return a / b;
            }
            """);

        Assert.Contains("ctx.Pass()", code);
        Assert.Contains("ctx.Fail(", code);
        Assert.Contains("DivByZero", code);
        Assert.Contains("SafeDiv(", code);
    }

    [Fact]
    public void Module_Without_Verifies_Emits_Nothing()
    {
        var module = TrulicParser.Parse("""
            module Test.V

            pure Double(n: Integer): Integer
            {
              return n * 2;
            }
            """);

        var outputs = ManifestEmitter.Emit(module).ToList();

        Assert.Empty(outputs);
    }

    [Fact]
    public void Multiple_Assertions_In_Block_Produce_Separate_Entries()
    {
        var code = EmitManifest("""
            module Test.V

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 4
                (5) == 10
                (0) == 0
              }
            {
              return n * 2;
            }
            """);

        // Three assertions = three VerifyEntry instances. Counting
        // `new VerifyEntry(` (with the open paren) avoids matching the
        // array declaration `new VerifyEntry[]`.
        var occurrences = 0;
        var index = 0;
        while ((index = code.IndexOf("new VerifyEntry(", index, System.StringComparison.Ordinal)) != -1)
        {
            occurrences++;
            index++;
        }
        Assert.Equal(3, occurrences);
    }
}
