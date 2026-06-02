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

    [Fact]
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

    [Fact]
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

    [Fact]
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

    [Fact]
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
        // Without explicit declassification, this should produce a propagation warning
        Assert.Contains(diags, d =>
            d.Code == DiagnosticCodes.TagPropagationViolation &&
            d.Severity == DiagnosticSeverity.Warning);
    }

    // =========================================================================
    // Tag blocking
    // =========================================================================

    [Fact]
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

    [Fact]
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
    // Declassification — return-type tags are a checked contract (TRULIC2046)
    // =========================================================================

    [Fact]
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
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void Declassification_ReturningTaintedParam_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(input: @PII String): @Public String
            {
              return input;
            }
            """);
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        // Message names the tag and the function so users can locate the issue.
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Leak", diag.Message);
        // Location points at the offending return path.
        Assert.Equal(8, diag.Location.Line);
        Assert.True(diag.Location.Column > 0);
    }

    [Fact]
    public void Declassification_EveryViolatingReturnPath_GetsItsOwnDiagnostic()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(input: @PII String, flag: Boolean): @Public String
            {
              if (flag) {
                return input;
              }
              return input;
            }
            """);
        // One TRULIC2046 per offending return path — both must be reported.
        Assert.Equal(2, diags.Count(d => d.Code == DiagnosticCodes.TagDeclassificationViolation));
    }

    [Fact]
    public void Declassification_ViolatingTrailingExpression_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(input: @PII String): @Public String
            {
              input;
            }
            """);
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void Declassification_ViolationThroughLetBinding_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(input: @PII String): @Public String
            {
              let copy = input;
              return copy;
            }
            """);
        // A local rebinding must not launder the taint.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void Declassification_TaggedFieldAccess_Violation_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            shape User {
              @PII
              Email: String
            }

            pure Leak(user: User): @Public String
            {
              return user.Email;
            }
            """);
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void Declassification_ReturnTagsIncludeInferredTag_NoDiagnostic()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            pure GetEmail(email: @PII String): @PII String
            {
              return email;
            }
            """);
        // Inferred {PII} ⊆ declared {PII} — the contract holds.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void Declassification_NonPropagatingTag_NotChecked()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag Public
            tag Internal

            pure Relabel(input: @Internal String): @Public String
            {
              return input;
            }
            """);
        // @Internal does not propagate, so it never reaches the contract check.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void UnannotatedFunction_NoContractCheck()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            pure GetEmail(email: @PII String): String
            {
              return email;
            }
            """);
        // No return annotation keeps the implicit behavior: output tags =
        // propagating input tags, no contract check.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void ExternFunction_ReturnTags_AreTrusted_NoCheck()
    {
        var diags = AnalyzeModule("""
            extern module Test.Security impl "Test.impl.cs"

            tag PII propagates
            tag Public

            extern Redact(input: @PII String): @Public String
            """);
        // Externs have no body; their declared ReturnTags are trusted.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    // =========================================================================
    // Structural tag inference — expressions that combine values union the
    // tags of their constituents
    // =========================================================================

    [Fact]
    public void BinaryExpr_Concatenation_UnionsTags_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(input: @PII String): @Public String
            {
              return input + "-suffix";
            }
            """);
        // The union rule: `a + b` carries the tags of both operands.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void BinaryExpr_BothOperandsTainted_UnionsBothTags()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Secret propagates
            tag Public

            pure Leak(a: @PII String, b: @Secret String): @Public String
            {
              return a + b;
            }
            """);
        // Both @PII and @Secret violate the contract — one diagnostic per tag.
        var violations = diags.Where(d => d.Code == DiagnosticCodes.TagDeclassificationViolation).ToList();
        Assert.Equal(2, violations.Count);
        Assert.Contains(violations, d => d.Message.Contains("PII"));
        Assert.Contains(violations, d => d.Message.Contains("Secret"));
    }

    [Fact]
    public void IfExpr_TaintedBranch_UnionsTags_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(input: @PII String, flag: Boolean): @Public String
            {
              return if (flag) { input } else { "clean" };
            }
            """);
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void IfExpr_BothBranchesClean_NoDiagnostic()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Choose(input: @PII String, flag: Boolean): @Public String
            {
              return if (flag) { "a" } else { "b" };
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void MatchExpr_TaintedArm_UnionsTags_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(input: @PII String, kind: String): @Public String
            {
              return match kind {
                "raw" => input
                _ => "clean"
              };
            }
            """);
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void ListExpr_TaintedElement_UnionsTags_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(input: @PII String): @Public List<String>
            {
              return [input, "clean"];
            }
            """);
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void BinaryExpr_TaintedConcat_IntoUntaggedField_Produces_TRULIC2023()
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
                DisplayName: user.Email + "-display",
              };
            }
            """);
        // The structural union rule also feeds the existing construct check.
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    // =========================================================================
    // Verify block tag assertions
    // =========================================================================

    [Fact]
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

    [Fact]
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

    [Fact]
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

    [Fact]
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

    // =========================================================================
    // Unknown tag references (TRULIC2047) — a typo'd tag must not silently
    // disable tracking
    // =========================================================================

    [Fact]
    public void UnknownTag_OnParameter_Produces_TRULIC2047()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            pure Store(email: @PI String): String
            {
              return email;
            }
            """);
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.UnknownTagReference);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        // Message names the unknown tag so users can locate the typo.
        Assert.Contains("PI", diag.Message);
        // Location points at the tag application.
        Assert.Equal(5, diag.Location.Line);
        Assert.True(diag.Location.Column > 0);
    }

    [Fact]
    public void UnknownTag_OnReturnType_Produces_TRULIC2047()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            pure Anonymize(input: @PII String): @Publik String
            {
              return "REDACTED";
            }
            """);
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.UnknownTagReference);
        Assert.Contains("Publik", diag.Message);
    }

    [Fact]
    public void UnknownTag_OnShapeField_Produces_TRULIC2047()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape User {
              @Secrt
              Password: String
            }
            """);
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.UnknownTagReference);
        Assert.Contains("Secrt", diag.Message);
    }

    [Fact]
    public void UnknownTag_OnEntityField_Produces_TRULIC2047()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            entity Account {
              Id: String

              @Pii
              Email: String
            }
            """);
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.UnknownTagReference);
        Assert.Contains("Pii", diag.Message);
    }

    [Fact]
    public void UnknownTag_InVerifyTaggedList_Produces_TRULIC2047()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            pure ExtractDomain(email: @PII String): String
              verify "PII propagates" {
                ("alice@example.com") is "example.com" tagged [@PII, @Secrets]
              }
            {
              return email;
            }
            """);
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.UnknownTagReference);
        Assert.Contains("Secrets", diag.Message);
    }

    [Fact]
    public void UnknownTags_EveryOccurrence_GetsItsOwnDiagnostic()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            pure Combine(a: @PI String, b: @Secrt String): String
            {
              return a + b;
            }
            """);
        // Both typos are reported, not just the first.
        Assert.Equal(2, diags.Count(d => d.Code == DiagnosticCodes.UnknownTagReference));
    }

    [Fact]
    public void DeclaredTags_Everywhere_NoTRULIC2047()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            shape User {
              @PII
              Email: String
            }

            pure Anonymize(input: @PII String): @Public String
              verify "Declassification" {
                ("x") is "REDACTED" not tagged [@PII]
              }
            {
              return "REDACTED";
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UnknownTagReference);
    }
}
