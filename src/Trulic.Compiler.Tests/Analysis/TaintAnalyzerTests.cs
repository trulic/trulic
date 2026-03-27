using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class TaintAnalyzerTests
{
    private static IReadOnlyList<Diagnostic> AnalyzeModule(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return TaintAnalyzer.Analyze(module, symbols);
    }

    // =========================================================================
    // Tag propagation
    // =========================================================================

    [Fact(Skip = "Requires v0.4: taint analysis")]
    public void PII_Tag_Propagates_Through_PureFunction()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            pure GetEmail(user: @PII String): String
            {
              return user;
            }
            """);
        // Output should inherit @PII tag — if verify asserts no tag, should fail
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact(Skip = "Requires v0.4: taint analysis")]
    public void Secret_Tag_Propagates_Through_PureFunction()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag Secret propagates

            pure HashData(input: @Secret String): String
            {
              return input;
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact(Skip = "Requires v0.4: taint analysis")]
    public void NonPropagating_Tag_Does_Not_Flow()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag Public

            pure Transform(input: @Public String): String
            {
              return input;
            }
            """);
        // @Public does not propagate, so no violation
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact(Skip = "Requires v0.4: taint analysis")]
    public void Propagating_Tag_Lost_Without_Declassification_Produces_TRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape User {
              @PII
              Email: String
            }

            shape PublicProfile {
              DisplayName: String
            }

            pure Sanitize(user: User): PublicProfile
            {
              return PublicProfile {
                DisplayName: user.Email,
              };
            }
            """);
        // user.Email is @PII, but PublicProfile.DisplayName is not annotated
        // Without explicit declassification, this should produce a propagation violation
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    // =========================================================================
    // Tag blocking
    // =========================================================================

    [Fact(Skip = "Requires v0.4: taint analysis")]
    public void Tag_Blocking_Capability_Produces_TRULIC2024()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag Secret propagates blocks [Logging]

            contextual LogData(data: @Secret String): String
              using [Logging]
            {
              return data;
            }
            """);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.TagBlockingViolation);
    }

    [Fact(Skip = "Requires v0.4: taint analysis")]
    public void Tag_Not_Blocking_Unrelated_Capability_No_Error()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag Secret propagates blocks [Logging]

            contextual Process(data: @Secret String): String
              using [Moment]
            {
              return data;
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagBlockingViolation);
    }

    // =========================================================================
    // Declassification
    // =========================================================================

    [Fact(Skip = "Requires v0.4: taint analysis")]
    public void Explicit_Declassification_Removes_Tag()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Anonymize(input: @PII String): @Public String
            {
              return "REDACTED";
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    // =========================================================================
    // Verify block tag assertions
    // =========================================================================

    [Fact(Skip = "Requires v0.4: taint analysis")]
    public void Verify_Tagged_Assertion_Passes_When_Tag_Propagates()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            pure ExtractDomain(email: @PII String): String
              verify "PII propagates" {
                ("alice@example.com") is "example.com" tagged [@PII]
              }
            {
              return email;
            }
            """);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact(Skip = "Requires v0.4: taint analysis")]
    public void Verify_NotTagged_Assertion_Passes_After_Declassification()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Anonymize(input: @PII String): @Public String
              verify "Declassification" {
                ("sensitive") is "REDACTED" not tagged [@PII]
              }
            {
              return "REDACTED";
            }
            """);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // =========================================================================
    // Transitive propagation
    // =========================================================================

    [Fact(Skip = "Requires v0.4: taint analysis")]
    public void Tag_Flows_Through_Nested_Calls()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            pure Inner(s: @PII String): String
            {
              return s;
            }

            pure Outer(s: @PII String): String
            {
              return Inner(s);
            }
            """);
        // Outer should also have @PII on output since Inner propagates it
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact(Skip = "Requires v0.4: taint analysis")]
    public void Tag_On_Shape_Field_Propagates_To_Access()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape User {
              @PII
              Email: String
            }

            pure GetEmail(user: User): String
            {
              return user.Email;
            }
            """);
        // Accessing @PII field should taint the result
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }
}
