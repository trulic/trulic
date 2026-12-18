using Trulic.Compiler.Analysis;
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

    /// <summary>
    /// Parse several modules, wire up their imports the same way
    /// SemanticAnalyzer does (one table per module, then ImportFrom), and
    /// analyze the last module — the one under test.
    /// </summary>
    private static IReadOnlyList<Diagnostic> AnalyzeModules(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();

        var tables = new Dictionary<string, SymbolTable>();
        foreach (var module in modules)
        {
            var table = new SymbolTable(module.Name);
            table.Register(module);
            tables[module.Name] = table;
        }

        foreach (var module in modules)
        {
            foreach (var import in module.Imports)
            {
                if (import.ModulePath is { } modulePath && tables.TryGetValue(modulePath, out var sourceTable))
                    tables[module.Name].ImportFrom(sourceTable, import);
            }
        }

        var target = modules[modules.Count - 1];
        return TaintAnalyzer.Analyze(target, tables[target.Name], tables, modules);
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
              return user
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
              return input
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
              return input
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
              }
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
              return data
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
              return data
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
              return "REDACTED"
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
              return input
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
                return input
              }
              return input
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
              return input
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
              let copy = input
              return copy
            }
            """);
        // A local rebinding must not launder the taint.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void MatchStatement_TaintedArmBlockTrailingExpr_IsReturnPath_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(input: @PII String, kind: String): @Public String
            {
              match kind {
                "raw" => {
                  return input
                }
                _ => {
                  return "clean"
                }
              }
              return "fallback"
            }
            """);
        // A statement-position match lowers to a switch whose arm-block
        // trailing expressions emit as returns (WriteArmBody → WriteBlock) —
        // the tainted arm is a real return path even though the match is
        // followed by another statement.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void NonTailIfStatement_TaintedBranchTrailingExpr_IsReturnPath_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(input: @PII String, flag: Boolean): @Public String
            {
              if (flag) {
                return input
              }
              return "clean"
            }
            """);
        // If-branch trailing expressions emit as returns regardless of the
        // if-statement's position (WriteBlock wraps every trailing expression
        // in `return ...`), so this is a true positive, not a false one.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void TrailingStatementShapedMatch_TaintedArmBlock_ReportedExactlyOnce()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(input: @PII String, kind: String): @Public String
            {
              match kind {
                "raw" => {
                  return input
                }
                _ => {
                  return "clean"
                }
              }
            }
            """);
        // A statement-shaped match as the body's trailing expression lowers to
        // a switch (BlockReturnSemantics.IsStatementShaped): its arm blocks are
        // the return paths. Exactly one violation, located at the tainted arm.
        Assert.Equal(1, diags.Count(d => d.Code == DiagnosticCodes.TagDeclassificationViolation));
    }

    [Fact]
    public void ReturnedMatch_TaintedBlockArmTrailingExpr_ReportedExactlyOnce()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(input: @PII String, kind: String): @Public String
            {
              return match kind {
                "raw" => {
                  return input
                }
                _ => "clean"
              }
            }
            """);
        // The tainted arm is one return path — it must produce exactly one
        // diagnostic, not one from the match-value union and another from
        // walking the arm block.
        Assert.Equal(1, diags.Count(d => d.Code == DiagnosticCodes.TagDeclassificationViolation));
    }

    [Fact]
    public void Declassification_ReturningWholeTaggedShapeParam_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            shape User {
              @PII
              Email: String
            }

            pure Leak(user: User): @Public User
            {
              return user
            }
            """);
        // A User value contains PII (its Email field) — returning the whole
        // value under a @Public contract moves the tagged data, exactly like
        // returning a freshly constructed User would.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void Declassification_ReboundTaggedShapeParam_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            shape User {
              @PII
              Email: String
            }

            pure Leak(user: User): @Public User
            {
              let copy = user
              return copy
            }
            """);
        // Rebinding the shape-typed parameter must not launder its containment taint.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void MemberAccess_UntaggedField_OfTaggedShape_IsClean()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            shape User {
              Id: String

              @PII
              Email: String
            }

            pure GetId(user: User): @Public String
            {
              return user.Id
            }
            """);
        // Accessing an untagged field extracts clean data: the shape's
        // containment taint (@PII on Email) must not project onto Id.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void AnnotatedLet_UntaggedFieldAccess_IsClean()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            shape User {
              Id: String

              @PII
              Email: String
            }

            pure GetId(user: User): @Public String
            {
              let u: User = user
              return u.Id
            }
            """);
        // A type-annotated let binding gets precise field-tag lookup: accessing
        // the untagged Id through the rebinding stays clean, same as accessing
        // it through the parameter directly.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void AnnotatedLet_TaggedFieldAccess_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            shape User {
              Id: String

              @PII
              Email: String
            }

            pure Leak(user: User): @Public String
            {
              let u: User = user
              return u.Email
            }
            """);
        // The precise lookup still catches the tagged field through the rebinding.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void UnannotatedLet_UntaggedFieldAccess_IsClean()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            shape User {
              Id: String

              @PII
              Email: String
            }

            pure GetId(user: User): @Public String
            {
              let u = user
              return u.Id
            }
            """);
        // A let without an annotation takes its value's type, so it gets the
        // precise lookup an annotated let gets: the untagged Id stays clean.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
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
              return user.Email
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
              return email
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
              return input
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
              return email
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
              return input + "-suffix"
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
              return a + b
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
              return flag ? input : "clean"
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
              return flag ? "a" : "b"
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
              }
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
              return [input, "clean"]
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
              }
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
              return email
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
              return "REDACTED"
            }
            """);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // =========================================================================
    // Verify tag-assertion enforcement (TRULIC2048) — a positive `tagged [@X]`
    // claim that can never hold is a contradiction in the spec
    // =========================================================================

    [Fact]
    public void TaggedAssertion_TagCanNeverFlow_Produces_TRULIC2048()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            pure Constant(count: Integer): String
              verify "impossible claim" {
                (1) is "x" tagged [@PII]
              }
            {
              return "x"
            }
            """);
        // No input, field, or callee can ever put @PII on Constant's output —
        // the assertion is impossible.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagAssertionImpossible);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Constant", diag.Message);
        Assert.True(diag.Location.Line > 0);
    }

    [Fact]
    public void TaggedAssertion_ContradictsDeclaredContract_Produces_TRULIC2048()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Anonymize(input: @PII String): @Public String
              verify "contradiction" {
                ("x") is "REDACTED" tagged [@PII]
              }
            {
              return "REDACTED"
            }
            """);
        // The declared contract says the output carries only @Public; asserting
        // a @PII-tagged output contradicts it.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagAssertionImpossible);
    }

    [Fact]
    public void TaggedAssertion_TagFlows_NoDiagnostic()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            pure ExtractDomain(email: @PII String): String
              verify "PII propagates" {
                ("alice@example.com") is "example.com" tagged [@PII]
              }
            {
              return email
            }
            """);
        // @PII flows from the parameter to the output — the assertion is consistent.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagAssertionImpossible);
    }

    [Fact]
    public void TaggedAssertion_NonPropagatingTag_NotChecked()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag Owner

            pure Classify(input: String): String
              verify "ownership claim" {
                ("x") is "x" tagged [@Owner]
              }
            {
              return input
            }
            """);
        // Non-propagating tags are outside the flow model — never flagged.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagAssertionImpossible);
    }

    [Fact]
    public void NotTaggedAssertion_NeverProducesTRULIC2048()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            pure Echo(input: @PII String): String
              verify "absence claim" {
                ("x") is "x" not tagged [@PII]
              }
            {
              return input
            }
            """);
        // The flow analysis over-approximates (may-set): it can prove a tag is
        // absent, never that it is present — so negative assertions are not
        // statically checkable and must never be flagged.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagAssertionImpossible);
    }

    [Fact]
    public void TaggedAssertions_EveryImpossibleTag_GetsItsOwnDiagnostic()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Secret propagates

            pure Constant(count: Integer): String
              verify "impossible claims" {
                (1) is "x" tagged [@PII, @Secret]
              }
            {
              return "x"
            }
            """);
        Assert.Equal(2, diags.Count(d => d.Code == DiagnosticCodes.TagAssertionImpossible));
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
              return s
            }

            pure Outer(s: @PII String): String
            {
              return Inner(s)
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
              return user.Email
            }
            """);
        // Accessing @PII field should taint the result
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    // =========================================================================
    // Call resolution — callee output tags flow to the call site
    // =========================================================================

    [Fact]
    public void Call_CalleeReturningTaggedField_TaintsCallSite_Produces_TRULIC2023()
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

            pure GetEmail(user: User): String
            {
              return user.Email
            }

            pure Leak(user: User): PublicProfile
            {
              return PublicProfile {
                DisplayName: GetEmail(user),
              }
            }
            """);
        // GetEmail's output is inferred from its body (user.Email is @PII);
        // that taint must survive the call into Leak's construct.
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void Call_AnnotatedCallee_FixedReplacement_NoTRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Anonymize(input: @PII String): @Public String
            {
              return "REDACTED"
            }

            pure Caller(input: @PII String): @Public String
            {
              return Anonymize(input)
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void Call_UnannotatedCalleeReturningParam_TaintsCallSite_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Passthrough(input: @PII String): String
            {
              return input
            }

            pure Leak(input: @PII String): @Public String
            {
              return Passthrough(input)
            }
            """);
        // Passthrough has no return annotation: its output is inferred from
        // its body ({PII}), so Leak's contract is violated.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void Call_UnresolvedCallee_TransparentArgumentUnion_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(input: @PII String): @Public String
            {
              return UnknownFunction(input)
            }
            """);
        // An unresolvable callee is transparent: the union of argument tags.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void RecursiveCall_AnnotatedCallee_ContractHoldsInductively()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Echo(input: @PII String): @Public String
            {
              return Echo(input)
            }
            """);
        // The analysis must terminate. The recursive call site uses Echo's own
        // declared contract (@Public → no propagating tags), so the body is
        // consistent with the contract it assumes — standard inductive reasoning.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void RecursiveCall_UnannotatedCallee_FallsBackToParamTags()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Echo(input: @PII String): String
            {
              return Echo(input)
            }

            pure Leak(input: @PII String): @Public String
            {
              return Echo(input)
            }
            """);
        // Echo is unannotated and cyclic: inferring its output hits the cycle
        // and falls back to the union of its propagating parameter tags
        // ({PII}), which violates Leak's contract.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void MutuallyRecursiveCalls_DoNotLoop()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            pure Ping(input: @PII String): String
            {
              return Pong(input)
            }

            pure Pong(input: @PII String): String
            {
              return Ping(input)
            }
            """);
        // Termination is the assertion; no contract is declared so no errors.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void ReturnedConstruct_CarryingTaintedAssignment_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            shape Profile {
              DisplayName: String
            }

            pure Leak(email: @PII String): @Public Profile
            {
              return Profile {
                DisplayName: email,
              }
            }
            """);
        // The constructed Profile physically contains the @PII value — the
        // declared @Public contract is violated (TRULIC2046, Error) in
        // addition to the field-leak warning (TRULIC2023).
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void UnannotatedHelper_TransfersArgumentTaint_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Identity(x: String): String
            {
              return x
            }

            pure Leak(secret: @PII String): @Public String
            {
              return Identity(secret)
            }
            """);
        // Identity's parameter is untagged, but its output IS its argument —
        // the @PII on the actual argument must survive the call, or any
        // unannotated helper becomes a laundering vector.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void UnannotatedHelper_ConstantOutput_DoesNotInheritArgumentTaint()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Constant(x: String): String
            {
              return "k"
            }

            pure Clean(secret: @PII String): @Public String
            {
              return Constant(secret)
            }
            """);
        // Constant's output never depends on its argument — the transfer
        // summary is precise, so passing tainted data through it stays clean
        // (no false positive).
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void NestedUnannotatedHelpers_TransferArgumentTaint_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Inner(a: String): String
            {
              return a
            }

            pure Outer(b: String): String
            {
              return Inner(b)
            }

            pure Leak(secret: @PII String): @Public String
            {
              return Outer(secret)
            }
            """);
        // The transfer summary composes: Outer's output is Inner's output is
        // Outer's argument — taint survives two unannotated hops.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void MatchArm_ReturnStatementBody_IsCheckedAgainstContract()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(input: @PII String, kind: String): @Public String
            {
              match kind {
                "raw" => return input
                _ => return "clean"
              }
            }
            """);
        // A `return` used directly as a match-arm body is a function return
        // path — the tainted arm violates the declared contract.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void UnannotatedCallee_ReturnStatementMatchArms_ContributeToSummary()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Pick(input: @PII String, kind: String): String
            {
              match kind {
                "raw" => return input
                _ => return "clean"
              }
            }

            pure Leak(secret: @PII String, kind: String): @Public String
            {
              return Pick(secret, kind)
            }
            """);
        // Pick's output summary must include the `return input` arm — the
        // argument taint transfers through the call into Leak's contract.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void AnnotatedLetShadowingParam_UsesTheLocalDeclaredType()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            shape User {
              @PII
              Email: String
            }

            shape Cleaned {
              Id: String
            }

            pure Reuse(user: User): @Public String
            {
              let user: Cleaned = Cleaned { Id: "x" }
              return user.Email
            }
            """);
        // The local shadows the parameter: member access resolves against the
        // local's declared type (Cleaned, no tagged fields), not the shadowed
        // parameter's type — no false positive from User's @PII Email.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void DirectlyTaggedParam_UntaggedFieldProjection_StaysTainted()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            shape User {
              @PII
              Email: String

              DisplayName: String
            }

            pure Leak(user: @PII User): @Public String
            {
              return user.DisplayName
            }
            """);
        // The parameter itself is declared @PII — that direct taint covers
        // every projection of it, even untagged fields, and must not be
        // cancelled out by the type's same-named containment tag on Email.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void ReboundDirectlyTaggedParam_UntaggedFieldProjection_StaysTainted()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            shape User {
              @PII
              Email: String

              DisplayName: String
            }

            pure Leak(user: @PII User): @Public String
            {
              let u: User = user
              return u.DisplayName
            }
            """);
        // The direct @PII survives the rebinding: the local's projection of an
        // untagged field still carries the parameter-level taint.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void Analyze_NullArguments_ThrowArgumentNullException()
    {
        var module = TrulicParser.Parse("module Test.Nulls");
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);

        var moduleEx = Assert.Throws<ArgumentNullException>(() => TaintAnalyzer.Analyze(null!, symbols));
        Assert.Equal("module", moduleEx.ParamName);

        var symbolsEx = Assert.Throws<ArgumentNullException>(() => TaintAnalyzer.Analyze(module, null!));
        Assert.Equal("symbols", symbolsEx.ParamName);
    }

    // =========================================================================
    // Cross-module taint flow
    // =========================================================================

    private const string SharedTagsModule = """
        module Test.Shared

        tag PII propagates
        tag Public

        shape User {
          @PII
          Email: String
        }

        pure GetEmail(user: User): String
        {
          return user.Email
        }

        pure Anonymize(input: @PII String): @Public String
        {
          return "REDACTED"
        }
        """;

    [Fact]
    public void CrossModule_ImportedCallee_TaggedFieldFlows_Produces_TRULIC2023()
    {
        var diags = AnalyzeModules(SharedTagsModule, """
            module Test.Consumer

            import Test.Shared

            shape PublicProfile {
              DisplayName: String
            }

            pure Leak(user: User): PublicProfile
            {
              return PublicProfile {
                DisplayName: GetEmail(user),
              }
            }
            """);
        // GetEmail lives in the imported module; its inferred @PII output must
        // flow into the consumer's construct check.
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void CrossModule_ImportedAnnotatedCallee_Declassifies_NoTRULIC2046()
    {
        var diags = AnalyzeModules(SharedTagsModule, """
            module Test.Consumer

            import Test.Shared

            pure Caller(input: @PII String): @Public String
            {
              return Anonymize(input)
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void CrossModule_SelectiveImport_CalleeInferredAgainstDefiningModule()
    {
        var diags = AnalyzeModules(SharedTagsModule, """
            module Test.Consumer

            import Test.Shared { GetEmail, User }

            shape Profile {
              DisplayName: String
            }

            pure Leak(user: User): Profile
            {
              return Profile {
                DisplayName: GetEmail(user),
              }
            }
            """);
        // The consumer imports only GetEmail and User — not the @PII tag.
        // GetEmail's body must be inferred against ITS module's visibility
        // (where @PII is declared and User.Email is tagged), so the leak into
        // the consumer's untagged Profile.DisplayName is still caught.
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void CrossModule_SelectiveImport_AnnotatedCalleeContract_ResolvedInDefiningModule()
    {
        var diags = AnalyzeModules("""
            module Test.Vault

            tag PII propagates

            pure Passthrough(input: @PII String): @PII String
            {
              return input
            }
            """, """
            module Test.Consumer

            import Test.Vault { Passthrough }

            shape Profile {
              DisplayName: String
            }

            pure Leak(input: String): Profile
            {
              return Profile {
                DisplayName: Passthrough(input),
              }
            }
            """);
        // Passthrough's declared @PII output contract must resolve as
        // *propagating* via its defining module — the consumer never imported
        // the tag, but the leak into the untagged field is still real.
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void CrossModule_ShapeImportedWithoutTag_DirectFieldAccess_StillTainted()
    {
        var diags = AnalyzeModules(SharedTagsModule, """
            module Test.Consumer

            import Test.Shared { User }

            shape Profile {
              DisplayName: String
            }

            pure Leak(user: User): Profile
            {
              return Profile {
                DisplayName: user.Email,
              }
            }
            """);
        // The consumer imports the User shape but not the @PII tag. Whether
        // Email's tag propagates is a property of the type's defining module —
        // the leak into the untagged Profile field must still be caught.
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void CrossModule_ShapeImportedWithoutTag_ContainmentStillTaints()
    {
        var diags = AnalyzeModules(SharedTagsModule, """
            module Test.Consumer

            import Test.Shared { User }

            tag Internal

            pure Leak(user: User): @Internal User
            {
              return user
            }
            """);
        // Containment taint of the imported User (its @PII Email) resolves in
        // the defining module even though the consumer never imported the tag.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void CrossModule_ImportedTag_OnParam_NotUnknown()
    {
        var diags = AnalyzeModules(SharedTagsModule, """
            module Test.Consumer

            import Test.Shared

            pure Process(input: @PII String): String
            {
              return input
            }
            """);
        // @PII is declared in the imported module — not an unknown reference.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UnknownTagReference);
    }

    [Fact]
    public void CrossModule_ImportedTaggedShape_FieldAccess_Tainted()
    {
        var diags = AnalyzeModules(SharedTagsModule, """
            module Test.Consumer

            import Test.Shared

            tag Internal

            pure Leak(user: User): @Internal String
            {
              return user.Email
            }
            """);
        // The imported User shape's @PII field taints the access; the local
        // contract (@Internal only) is violated.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void CrossModule_UnannotatedExternCallee_FallsBackToParamTags()
    {
        var diags = AnalyzeModules("""
            extern module Test.Host impl "Test.impl.cs"

            tag PII propagates

            extern Process(data: @PII String): String
            """, """
            module Test.Consumer

            import Test.Host

            tag Public

            pure Leak(data: @PII String): @Public String
            {
              return Process(data)
            }
            """);
        // A body-less, unannotated extern is conservative: output = union of
        // its propagating parameter tags ({PII}).
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void CrossModule_AnnotatedExternCallee_Trusted_NoTRULIC2046()
    {
        var diags = AnalyzeModules("""
            extern module Test.Host impl "Test.impl.cs"

            tag PII propagates
            tag Public

            extern Redact(data: @PII String): @Public String
            """, """
            module Test.Consumer

            import Test.Host

            pure Caller(data: @PII String): @Public String
            {
              return Redact(data)
            }
            """);
        // The extern's declared return tags are the trusted declassification
        // boundary — the call site sees @Public only.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    // =========================================================================
    // Statement-level taint propagation — reject / emit / expression statements
    // push data out of the function boundary
    // =========================================================================

    [Fact]
    public void RejectStatement_TaintedValue_IntoUntaggedErrorField_Produces_TRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape User {
              @PII
              Email: String
            }

            error ValidationError {
              BadEmail(Address: String)
            }

            pure Validate(user: User): String
              rejects ValidationError
            {
              if (true) {
                reject ValidationError.BadEmail(user.Email)
              }
              return "ok"
            }
            """);
        // user.Email is @PII; ValidationError.BadEmail.Address is untagged —
        // the rejection leaks PII out of the function boundary.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Address", diag.Message);
    }

    [Fact]
    public void RejectStatement_TaintedValue_IntoTaggedErrorField_NoWarning()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape User {
              @PII
              Email: String
            }

            error ValidationError {
              BadEmail(@PII Address: String)
            }

            pure Validate(user: User): String
              rejects ValidationError
            {
              if (true) {
                reject ValidationError.BadEmail(user.Email)
              }
              return "ok"
            }
            """);
        // The error field is tagged @PII itself — the taint is preserved, not leaked.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void EmitStatement_TaintedValue_IntoUntaggedEventField_Produces_TRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape User {
              @PII
              Email: String
            }

            union AuditEvent {
              UserSeen(Email: String)
            }

            contextual Track(user: User): String
              using [Moment]
            {
              emit AuditEvent.UserSeen(user.Email)
              return "ok"
            }
            """);
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Email", diag.Message);
    }

    [Fact]
    public void EmitStatement_TaintedValue_IntoTaggedEventField_NoWarning()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape User {
              @PII
              Email: String
            }

            union AuditEvent {
              UserSeen(@PII Email: String)
            }

            contextual Track(user: User): String
              using [Moment]
            {
              emit AuditEvent.UserSeen(user.Email)
              return "ok"
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void EmitStatement_UntaintedValue_NoWarning()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            union AuditEvent {
              Ping(At: String)
            }

            contextual Track(moment: String): String
              using [Moment]
            {
              emit AuditEvent.Ping(moment)
              return "ok"
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void UnknownTag_OnVariantField_Produces_TRULIC2047()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            union AuditEvent {
              UserSeen(@Pii Email: String)
            }
            """);
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.UnknownTagReference);
        Assert.Contains("Pii", diag.Message);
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
              return email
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
              return "REDACTED"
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
              return email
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
              return a + b
            }
            """);
        // Both typos are reported, not just the first.
        Assert.Equal(2, diags.Count(d => d.Code == DiagnosticCodes.UnknownTagReference));
    }

    // =========================================================================
    // Match pattern bindings carry the subject's taint (#467) — destructuring
    // a tagged value through a match must not launder the tag
    // =========================================================================

    [Fact]
    public void MatchBinding_DestructuredTaintedValue_IntoUntaggedField_Produces_TRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            pure Launder(email: @PII String): Publick
            {
              return match Some(email) {
                Some(x) => Publick { Value: x }
                None => Publick { Value: "" }
              }
            }
            """);
        // The issue #467 reproduction: Some(email) carries @PII, so the
        // pattern-bound x must too — the construct leaks it into an untagged field.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Value", diag.Message);
        Assert.Contains("Publick", diag.Message);
        // Location points at the offending field assignment inside the arm.
        Assert.Equal(12, diag.Location.Line);
        Assert.True(diag.Location.Column > 0);
    }

    /// <summary>
    /// A lowercase name at the top of an arm binds the whole subject, and a
    /// case followed by a name binds the matched value (#1241, D16); each
    /// carries the subject's taint, so neither launders the tag. The table
    /// row reads the same binder.
    /// </summary>
    [Theory]
    [InlineData("top binder", "match email {\n    e => Publick { Value: e }\n  }")]
    [InlineData("case and name", "match held {\n    Data d => Publick { Value: d.Value }\n    Empty => Publick { Value: \"\" }\n  }")]
    [InlineData("table row binder", "table (email) {\n    (e) => Publick { Value: e }\n  }")]
    public void MatchBinding_AWholeValueBinder_CarriesTheSubjectsTaint_Produces_TRULIC2023(string form, string body)
    {
        var diags = AnalyzeModule($$"""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            union Wrapped {
              Data(Value: String)
              Empty
            }

            pure Launder(email: @PII String, held: @PII Wrapped): Publick
            {
              return {{body}}
            }
            """);
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.True(diag.Message.Contains("PII", StringComparison.Ordinal), form);
    }

    /// <summary>The error path: a PascalCase name in a payload is a case, not
    /// a binder (D16), so it carries no taint into the arm.</summary>
    [Fact]
    public void MatchBinding_ANestedCase_BindsNothing()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            union Level {
              Low
              High
            }

            union Wrapped {
              Data(@PII L: Level)
              Empty
            }

            shape Publick {
              Value: Level
            }

            pure Launder(w: Wrapped): Publick
            {
              return match w {
                Data(Low) => Publick { Value: Level.Low }
                _ => Publick { Value: Level.High }
              }
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void MatchBinding_QualifiedVariantDestructuring_TaggedPayloadField_Produces_TRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            union Wrapped {
              Data(@PII Value: String)
            }

            shape Publick {
              Value: String
            }

            pure Launder(w: Wrapped): Publick
            {
              return match w {
                Wrapped.Data(v) => Publick { Value: v }
                _ => Publick { Value: "" }
              }
            }
            """);
        // The subject itself is untagged, but the destructured payload field is
        // declared @PII — the binding must carry the field's tag.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Value", diag.Message);
    }

    [Fact]
    public void MatchBinding_BareVariantDestructuring_ResolvesFieldsViaSubjectType()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            union Wrapped {
              Data(@PII Value: String)
            }

            shape Publick {
              Value: String
            }

            pure Launder(w: Wrapped): Publick
            {
              return match w {
                Data(v) => Publick { Value: v }
                _ => Publick { Value: "" }
              }
            }
            """);
        // A bare variant pattern resolves its payload fields through the
        // subject's declared type, so the @PII on Data.Value still binds.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void MatchBinding_BareVariantDestructuring_CallSubject_ResolvesFieldsViaCalleeReturnType()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            union Wrapped {
              Data(@PII Value: String)
            }

            shape Publick {
              Value: String
            }

            pure Fetch(w: Wrapped): Wrapped
            {
              return w
            }

            pure Launder(w: Wrapped): Publick
            {
              return match Fetch(w) {
                Data(v) => Publick { Value: v }
                _ => Publick { Value: "" }
              }
            }
            """);
        // The subject is a call, not an identifier — the bare variant's payload
        // fields resolve through the callee's declared return type, so the
        // @PII on Data.Value still binds.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Value", diag.Message);
    }

    [Fact]
    public void MatchBinding_BareVariantDestructuring_MemberAccessSubject_ResolvesFieldsViaFieldType()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            union Wrapped {
              Data(@PII Value: String)
            }

            shape Holder {
              Item: Wrapped
            }

            shape Publick {
              Value: String
            }

            pure Launder(h: Holder): Publick
            {
              return match h.Item {
                Data(v) => Publick { Value: v }
                _ => Publick { Value: "" }
              }
            }
            """);
        // The subject is a field projection — the bare variant's payload fields
        // resolve through the accessed field's declared type.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Value", diag.Message);
    }

    [Fact]
    public void MatchBinding_NestedPatternDestructuring_CarriesTaint_Produces_TRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            pure Launder(email: @PII String): Publick
            {
              return match Some(Some(email)) {
                Some(Some(x)) => Publick { Value: x }
                _ => Publick { Value: "" }
              }
            }
            """);
        // Pattern binding recurses: a variable nested two Some levels deep
        // still carries the subject's taint.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Value", diag.Message);
    }

    [Fact]
    public void MatchBinding_VariantWithNestedOptionPayload_CarriesFieldTaint_Produces_TRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            union Wrapped {
              Data(@PII Value: Option<String>)
            }

            shape Publick {
              Value: String
            }

            pure Launder(w: Wrapped): Publick
            {
              return match w {
                Wrapped.Data(Some(v)) => Publick { Value: v }
                _ => Publick { Value: "" }
              }
            }
            """);
        // A pattern nested inside a variant payload still binds with the
        // payload field's declared taint.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Value", diag.Message);
    }

    /// <summary>
    /// A destructuring pattern binds a payload position with that field's
    /// taint. The cells cross the spelling (positional or named record), a
    /// bare or union-qualified head, the binder depth (top level or one
    /// sub-pattern down), and the site (a <c>match</c> arm or a <c>table</c>
    /// row). <c>Pair</c> has two fields, so a named pattern that mapped its
    /// fields by position would tag the wrong binding.
    /// </summary>
    public static TheoryData<string, string> TaggedPayloadCells() => Cross(
        "Wrapped.Data(v)",
        "Data(v)",
        "Wrapped.Data { Value: v }",
        "Data { Value: v }",
        "Wrapped.Holds(Data { Value: v })",
        "Holds { Slot: Data(v) }",
        "Holds { Slot: Data { Value: v } }",
        "Pair { Label: _, Value: v }",
        "Holds { Slot: Pair { Label: _, Value: v } }");

    public static TheoryData<string, string> UntaggedPositionCells() => Cross(
        "Pair { Value: _, Label: v }",
        "Holds { Slot: Pair { Label: v, Value: _ } }");

    public static TheoryData<string, string> UntaggedUnionCells() => Cross(
        "Data(v)",
        "Data { Value: v }",
        "Holds { Slot: Data { Value: v } }");

    private static TheoryData<string, string> Cross(params string[] patterns)
    {
        var data = new TheoryData<string, string>();
        foreach (var site in new[] { "match", "table" })
            foreach (var pattern in patterns)
                data.Add(site, pattern);
        return data;
    }

    private static string PayloadBindingModule(string union, string site, string pattern)
    {
        var body = site == "match"
            ? $$"""
                return match w {
                  {{pattern}} => Publick { Value: v }
                  _ => Publick { Value: "" }
                };
                """
            : $$"""
                return table (w, k) {
                  ({{pattern}}, _) => Publick { Value: v }
                  (_, _) => Publick { Value: "" }
                };
                """;
        return $$"""
            module Test.Taint

            tag PII propagates

            {{union}}

            shape Publick {
              Value: String
            }

            pure Launder(w: Wrapped, k: Integer): Publick
            {
              {{body}}
            }
            """;
    }

    private const string TaggedUnion = """
        union Wrapped {
          Data(@PII Value: String)
          Pair(@PII Value: String, Label: String)
          Holds(Slot: Wrapped)
        }
        """;

    [Theory]
    [MemberData(nameof(TaggedPayloadCells))]
    public void PatternBinding_OfATaggedPayloadField_Produces_TRULIC2023(string site, string pattern)
    {
        var diags = AnalyzeModule(PayloadBindingModule(TaggedUnion, site, pattern));
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Value", diag.Message);
    }

    [Theory]
    [MemberData(nameof(UntaggedPositionCells))]
    public void PatternBinding_OfAnUntaggedFieldBesideATaggedOne_IsSilent(string site, string pattern)
    {
        var diags = AnalyzeModule(PayloadBindingModule(TaggedUnion, site, pattern));
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Theory]
    [MemberData(nameof(UntaggedUnionCells))]
    public void PatternBinding_OfAnUntaggedPayloadField_IsSilent(string site, string pattern)
    {
        var diags = AnalyzeModule(PayloadBindingModule("""
            union Wrapped {
              Data(Value: String)
              Holds(Slot: Wrapped)
            }
            """, site, pattern));
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    /// <summary>
    /// A bare name at the top of an arm or a cell is a variant reference and
    /// binds nothing (§4.7.6, #611). A body that reads the same name reads the
    /// enclosing parameter, so the parameter's tag reaches the untagged field.
    /// The union subject is a program that builds and runs; before #674 the
    /// rule bound <c>Secret</c> to the untagged subject and reported nothing.
    /// The <c>String</c> subject is the review-e N6 shape, which TRULIC2100 now
    /// refuses; the tag must not be hidden there either.
    /// </summary>
    [Theory]
    [InlineData("match", "l: Level", "l", "Secret")]
    [InlineData("table", "l: Level", "l", "Secret")]
    [InlineData("match", "k: String", "k", "Secret")]
    [InlineData("table", "k: String", "k", "Secret")]
    public void ATopLevelBareName_BindsNothing_TheBodyReadsTheTaggedParameter(
        string site, string subjectParameter, string subject, string name)
    {
        var body = site == "match"
            ? $$"""
                return match {{subject}} {
                  {{name}} => Publick { Value: Secret }
                  _ => Publick { Value: "" }
                };
                """
            : $$"""
                return table ({{subject}}) {
                  ({{name}}) => Publick { Value: Secret }
                  (_) => Publick { Value: "" }
                };
                """;
        var diags = AnalyzeModule($$"""
            module Test.Taint

            tag PII propagates

            union Level {
              Secret
              High
            }

            shape Publick {
              Value: String
            }

            pure Leak(Secret: @PII String, {{subjectParameter}}): Publick
            {
              {{body}}
            }
            """);
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Value", diag.Message);
    }

    [Fact]
    public void MatchBinding_GuardExpression_IsWalked_Produces_TRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            pure Launder(email: @PII String): String
            {
              return match Some(email) {
                Some(x) when Audit(Publick { Value: x }) => "hit"
                _ => "miss"
              }
            }
            """);
        // The guard pushes the pattern-bound tainted value into an untagged
        // field — guards are part of the arm and must be checked too.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Value", diag.Message);
    }

    [Fact]
    public void MatchBinding_DestructuredTaintedValue_ViolatesContract_Produces_TRULIC2046()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Leak(email: @PII String): @Public String
            {
              return match Some(email) {
                Some(x) => x
                None => ""
              }
            }
            """);
        // Returning the pattern-bound value is returning the tainted subject —
        // the declared @Public contract is violated.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Leak", diag.Message);
    }

    [Fact]
    public void MatchBinding_CalleeSummary_TransfersArgumentTaintThroughBinding()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Unwrap(input: String): String
            {
              return match Some(input) {
                Some(x) => x
                None => ""
              }
            }

            pure Leak(secret: @PII String): @Public String
            {
              return Unwrap(secret)
            }
            """);
        // Unwrap's output IS its argument, destructured through a match — the
        // transfer summary must survive the pattern binding, or any match-based
        // helper becomes a laundering vector.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagDeclassificationViolation);
    }

    [Fact]
    public void MatchBinding_EveryLeakingArm_GetsItsOwnDiagnostic()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            pure Launder(email: @PII String): Publick
            {
              return match Some(email) {
                Some(x) => Publick { Value: x }
                None => Publick { Value: email }
              }
            }
            """);
        // Both arms leak — both are reported, not just the first.
        Assert.Equal(2, diags.Count(d => d.Code == DiagnosticCodes.TagPropagationViolation));
    }

    [Fact]
    public void MatchBinding_StatementPositionMatch_ArmChecked_Produces_TRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            pure Launder(email: @PII String): String
            {
              match Some(email) {
                Some(x) => {
                  let p = Publick { Value: x }
                }
                None => {
                  let q = Publick { Value: "" }
                }
              }
              return "done"
            }
            """);
        // Statement-position matches walk through WalkMatchStatement — the
        // binding must be in scope there too.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void MatchBinding_BlockBodiedArm_BindingInScope_Produces_TRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            pure Launder(email: @PII String): String
            {
              return match Some(email) {
                Some(x) => {
                  let p = Publick { Value: x }
                  return "done"
                }
                None => "none"
              }
            }
            """);
        // Block-bodied arms get their own scope — the pattern binding must be
        // visible to statements inside the block.
        Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void MatchBinding_UntaggedSubject_Destructured_NoDiagnostic()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            pure Clean(name: String): Publick
            {
              return match Some(name) {
                Some(x) => Publick { Value: x }
                None => Publick { Value: "" }
              }
            }
            """);
        // An untagged subject binds untagged variables — no false positive.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void MatchBinding_DeclassifiedSubject_Destructured_NoDiagnostic()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            shape Publick {
              Value: String
            }

            pure Anonymize(input: @PII String): @Public String
            {
              return "REDACTED"
            }

            pure Clean(email: @PII String): Publick
            {
              return match Some(Anonymize(email)) {
                Some(x) => Publick { Value: x }
                None => Publick { Value: "" }
              }
            }
            """);
        // The subject was declassified through Anonymize's checked contract —
        // the binding stays clean, no false positive.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    // =========================================================================
    // Lambda bodies are walked for governance flows (#497) — a tainted value
    // flowing into an untagged field inside a .map/.filter/.fold lambda must
    // still produce TRULIC2023
    // =========================================================================

    [Fact]
    public void Lambda_CapturedTaintedValue_IntoUntaggedField_Produces_TRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            pure Launder(email: @PII String, xs: List<String>): List<Publick>
            {
              return xs.map(x => Publick { Value: email })
            }
            """);
        // The #497 reproduction: the direct construct leaks, and wrapping it
        // in a .map lambda must not silence the check.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Value", diag.Message);
        Assert.Contains("Publick", diag.Message);
        // Location points at the offending field assignment inside the lambda.
        Assert.Equal(11, diag.Location.Line);
        Assert.True(diag.Location.Column > 0);
    }

    [Fact]
    public void Lambda_InFilter_CapturedTaintedValue_Produces_TRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            pure Launder(email: @PII String, xs: List<String>): List<String>
            {
              return xs.filter(x => Audit(Publick { Value: email }))
            }
            """);
        // .filter lambdas are walked too — the construct inside the predicate leaks.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Value", diag.Message);
    }

    [Fact]
    public void Lambda_InFold_CapturedTaintedValue_Produces_TRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            pure Launder(email: @PII String, xs: List<String>): List<Publick>
            {
              return xs.fold([], acc => Publick { Value: email })
            }
            """);
        // .fold lambdas are walked too.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Value", diag.Message);
    }

    [Theory]
    [InlineData("map(x => Publick { Value: x })")]
    [InlineData("map(_ => Publick { Value: _ })")]
    [InlineData("fold([], (acc, _) => {\n    return [Publick { Value: _ }]\n  })")]
    public void Lambda_TaintedCollectionElement_BoundToParameter_Produces_TRULIC2023(string call)
    {
        var diags = AnalyzeModule($$"""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            pure Launder(emails: @PII List<String>): List<Publick>
            {
              return emails.{{call}}
            }
            """);
        // The lambda parameter inherits the receiver collection's taint, so a
        // @PII collection destructured element-wise still leaks.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Value", diag.Message);
    }

    [Fact]
    public void Lambda_VariantConstruction_InBody_Produces_TRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            error Report {
              Leaked(Value: String)
            }

            pure Launder(email: @PII String, xs: List<String>): List<String>
            {
              return xs.map(x => Report.Leaked(email))
            }
            """);
        // Variant constructions inside a lambda body are checked as well.
        var diag = Assert.Single(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Contains("PII", diag.Message);
        Assert.Contains("Value", diag.Message);
    }

    [Fact]
    public void Lambda_EveryLeakingLambda_GetsItsOwnDiagnostic()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            pure Launder(email: @PII String, xs: List<String>): List<Publick>
            {
              let first = xs.map(x => Publick { Value: email })
              return xs.map(x => Publick { Value: email })
            }
            """);
        // Two separate leaking lambdas — both reported, not just the first.
        Assert.Equal(2, diags.Count(d => d.Code == DiagnosticCodes.TagPropagationViolation));
    }

    [Fact]
    public void Lambda_UntaggedCapture_NoDiagnostic()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            pure Clean(name: String, xs: List<String>): List<Publick>
            {
              return xs.map(x => Publick { Value: name })
            }
            """);
        // An untagged captured value produces no false positive.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void Lambda_ParameterShadowsTaintedOuterParameter_NoDiagnostic()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Publick {
              Value: String
            }

            pure Clean(x: @PII String, xs: List<String>): List<Publick>
            {
              return xs.map(x => Publick { Value: x })
            }
            """);
        // The lambda parameter shadows the same-named @PII function parameter;
        // the untagged collection's elements are what flow — no false positive.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    [Fact]
    public void Lambda_DeclassifiedCapture_NoDiagnostic()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates
            tag Public

            shape Publick {
              Value: String
            }

            pure Redact(input: @PII String): @Public String
            {
              return "***"
            }

            pure Clean(email: @PII String, xs: List<String>): List<Publick>
            {
              return xs.map(x => Publick { Value: Redact(email) })
            }
            """);
        // The captured value is declassified through Redact's checked contract —
        // no false positive inside the lambda.
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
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
              return "REDACTED"
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UnknownTagReference);
    }

    // =========================================================================
    // `with` updates are checked like constructions (#979)
    // =========================================================================

    /// <summary>
    /// The retired #979 pin: a <c>with</c> update and the construction of the
    /// same flow each draw one TRULIC2023, at their own site.
    /// </summary>
    [Fact]
    public void WithUpdate_IntoUntaggedField_DrawsTRULIC2023_LikeTheConstruction()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape User {
              @PII
              Email: String
              Note: String
            }

            pure ViaWith(u: User): User
            {
              return u with { Note: u.Email }
            }

            pure ViaConstruction(u: User): User
            {
              return User { Email: u.Email, Note: u.Email }
            }
            """);

        var violations = diags.Where(d => d.Code == DiagnosticCodes.TagPropagationViolation).ToList();
        Assert.Equal(2, violations.Count);
        Assert.All(violations, d => Assert.Equal(
            "Propagating tag '@PII' on data flows into field 'Note' of 'User' which is not tagged with '@PII'",
            d.Message));
        Assert.Equal([13, 18], violations.Select(d => d.Location.Line).OrderBy(l => l).ToList());
        Assert.All(violations, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.All(violations, d => Assert.True(d.Location.Column > 0));
    }

    /// <summary>
    /// Every position a <c>with</c> update occupies inside a function body
    /// reaches the same check. The theory names the position and the line the
    /// update sits on, so a position that stops firing fails by name rather
    /// than by a count.
    /// </summary>
    [Theory]
    [InlineData("a match arm", """
        pure ViaWith(u: User, flag: Boolean): User
        {
          return match flag {
            true => u with { Note: u.Email }
            false => u
          }
        }
        """, 14)]
    [InlineData("a let binding", """
        pure ViaWith(u: User): User
        {
          let updated = u with { Note: u.Email }
          return updated
        }
        """, 13)]
    [InlineData("a nested with", """
        pure ViaWith(u: User): User
        {
          return (u with { Email: u.Email }) with { Note: u.Email }
        }
        """, 13)]
    [InlineData("a lambda body", """
        pure ViaWith(u: User, email: @PII String, xs: List<String>): List<User>
        {
          return xs.map(x => u with { Note: email })
        }
        """, 13)]
    [InlineData("a match binding source", """
        pure ViaWith(u: User, email: @PII String): User
        {
          return match Some(email) {
            Some(x) => u with { Note: x }
            None => u
          }
        }
        """, 14)]
    [InlineData("an if branch", """
        pure ViaWith(u: User, flag: Boolean): User
        {
          return flag ? (u with { Note: u.Email }) : u
        }
        """, 13)]
    [InlineData("a table row", """
        pure ViaWith(u: User, flag: Boolean): User
        {
          return table (flag) {
            (true) => u with { Note: u.Email }
            (_) => u
          }
        }
        """, 14)]
    public void WithUpdate_DrawsTRULIC2023_InEveryPosition(string position, string body, int line)
    {
        var diags = AnalyzeModule($$"""
            module Test.Taint

            tag PII propagates

            shape User {
              @PII
              Email: String
              Note: String
            }

            {{body}}
            """);

        var violations = diags.Where(d => d.Code == DiagnosticCodes.TagPropagationViolation).ToList();
        var single = Assert.Single(violations);
        Assert.Equal(
            "Propagating tag '@PII' on data flows into field 'Note' of 'User' which is not tagged with '@PII'",
            single.Message);
        Assert.Equal(line, single.Location.Line);
        Assert.True(single.Location.Column > 0, $"{position}: the update has no column");
    }

    /// <summary>
    /// A construction assignment names its first path segment, and a deep
    /// <c>with</c> path answers to the same rule through the same check.
    /// </summary>
    [Fact]
    public void WithUpdate_OnADeepPath_NamesTheFirstSegment()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Audit {
              Trace: String
            }

            shape User {
              @PII
              Email: String
              Detail: Audit
            }

            pure ViaWith(u: User): User
            {
              return u with { Detail.Trace: u.Email }
            }
            """);

        var single = Assert.Single(
            diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Equal(
            "Propagating tag '@PII' on data flows into field 'Detail' of 'User' which is not tagged with '@PII'",
            single.Message);
        Assert.Equal(17, single.Location.Line);
    }

    /// <summary>
    /// An indexed deep path (<c>Items[0].Note</c>) carries its field name in
    /// path segments rather than in a plain path, and reaches the same check.
    /// </summary>
    [Fact]
    public void WithUpdate_OnAnIndexedPath_DrawsTRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape Line {
              Note: String
            }

            shape Basket {
              @PII
              Email: String
              Items: List<Line>
            }

            pure ViaWith(b: Basket): Basket
            {
              return b with { Items[0].Note: b.Email }
            }
            """);

        var single = Assert.Single(
            diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Equal(
            "Propagating tag '@PII' on data flows into field 'Items' of 'Basket' which is not tagged with '@PII'",
            single.Message);
        Assert.Equal(17, single.Location.Line);
    }

    /// <summary>
    /// The base of a <c>with</c> carries the type whose fields the check
    /// reads, so an update on an imported shape resolves through the symbol
    /// table exactly as a construction of that shape does.
    /// </summary>
    [Fact]
    public void WithUpdate_OnAnImportedShape_DrawsTRULIC2023()
    {
        var diags = AnalyzeModules("""
            module Test.Lib

            tag PII propagates

            shape User {
              @PII
              Email: String
              Note: String
            }
            """, """
            module Test.App

            import Test.Lib

            pure ViaWith(u: User): User
            {
              return u with { Note: u.Email }
            }
            """);

        var single = Assert.Single(
            diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.Equal(
            "Propagating tag '@PII' on data flows into field 'Note' of 'User' which is not tagged with '@PII'",
            single.Message);
    }

    // -------------------------------------------------------------------------
    // Silence corpus: legal `with` updates the rule must stay quiet on (#979)
    // -------------------------------------------------------------------------

    /// <summary>
    /// An untagged source into an untagged field, a tagged source into an
    /// equally tagged field, and an update on a type with no tagged field at
    /// all: three legal programs the rule must not report.
    /// </summary>
    [Theory]
    [InlineData("an untagged source", """
        tag PII propagates

        shape User {
          @PII
          Email: String
          Note: String
          Label: String
        }

        pure ViaWith(u: User): User
        {
          return u with { Note: u.Label }
        }
        """)]
    [InlineData("an equally tagged field", """
        tag PII propagates

        shape User {
          @PII
          Email: String
          @PII
          Backup: String
        }

        pure ViaWith(u: User): User
        {
          return u with { Backup: u.Email }
        }
        """)]
    [InlineData("a type with no tags", """
        shape User {
          Email: String
          Note: String
        }

        pure ViaWith(u: User): User
        {
          return u with { Note: u.Email }
        }
        """)]
    [InlineData("a map literal update", """
        tag PII propagates

        shape User {
          @PII
          Email: String
          @PII
          Lookup: Map<String, String>
        }

        pure ViaWith(u: User): User
        {
          return u with { Lookup: Map<String, String> { "a": u.Email } }
        }
        """)]
    public void WithUpdate_StaysSilent_OnALegalFlow(string spelling, string module)
    {
        var diags = AnalyzeModule($$"""
            module Test.Taint

            {{module}}
            """);

        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagPropagationViolation);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.False(string.IsNullOrEmpty(spelling));
    }

    /// <summary>
    /// The two spellings answer the same question, so they answer it the same
    /// way even where the answer is wrong. A tag the module declares without
    /// <c>propagates</c> draws TRULIC2023 on a shape the module declares, and
    /// draws nothing on the same shape imported: <see cref="TaintAnalyzer"/>
    /// seeds the field-tag map of its own shapes before the propagating
    /// filter runs, and resolves an imported one after it. Both spellings
    /// inherit both answers. This is a turnstile: it records the disagreement
    /// and fails when either half moves.
    /// </summary>
    [Fact]
    public void WithUpdate_AndConstruction_Agree_OnANonPropagatingTag()
    {
        const string body = """
            pure ViaWith(u: User): User
            {
              return u with { Note: u.Email }
            }

            pure ViaConstruction(u: User): User
            {
              return User { Email: u.Email, Note: u.Email }
            }
            """;

        var local = AnalyzeModule($$"""
            module Test.Taint

            tag PII

            shape User {
              @PII
              Email: String
              Note: String
            }

            {{body}}
            """);

        var imported = AnalyzeModules("""
            module Test.Lib

            tag PII

            shape User {
              @PII
              Email: String
              Note: String
            }
            """, $$"""
            module Test.App

            import Test.Lib

            {{body}}
            """);

        Assert.Equal(2, local.Count(d => d.Code == DiagnosticCodes.TagPropagationViolation));
        Assert.DoesNotContain(imported, d => d.Code == DiagnosticCodes.TagPropagationViolation);
    }

    /// <summary>
    /// A <c>with</c> update over a conditional base draws TRULIC2023 (#979).
    /// </summary>
    [Fact]
    public void WithUpdate_OnAConditionalBase_DrawsTRULIC2023()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag PII propagates

            shape User {
              @PII
              Email: String
              Note: String
            }

            pure ViaWith(u: User, pick: Boolean): User
            {
              return (pick ? u : u) with { Note: u.Email }
            }
            """);

        var diagnostic = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.TagPropagationViolation, diagnostic.Code);
        Assert.Equal("Propagating tag '@PII' on data flows into field 'Note' of 'User' which is not tagged with '@PII'", diagnostic.Message);
    }

    /// <summary>
    /// Turnstile pin for #979: the reference §9 presents <c>tag … blocks
    /// […]</c> as a containment rule, and the check reads the analysed
    /// function's own capability list and nothing else. <c>Leak</c> is
    /// <c>pure</c>, carries a <c>@Secret</c> parameter, and reaches the
    /// blocked capability through a <c>contextual</c> callee — no call-graph
    /// walk runs, so the analysis is silent. A compliance reader trusting the
    /// rule gets no answer here. Retire by asserting the containment
    /// diagnostic on <c>Leak</c>.
    ///
    /// <para>A call from a <c>pure</c> function to a <c>contextual</c> callee
    /// has its own diagnostic. <see cref="Tag_Blocking_Capability_Produces_TRULIC2024"/>
    /// exercises the direct case for the containment diagnostic.</para>
    /// </summary>
    [Fact]
    public void TagBlockingACapability_IsSilent_WhenAPureCallerReachesItThroughACallee()
    {
        var diags = AnalyzeModule("""
            module Test.Taint

            tag Secret propagates blocks [Moment]

            contextual Stamp(s: String): String
              using [Moment]
            {
              return s
            }

            pure Leak(pwd: @Secret String): String
            {
              return Stamp(pwd)
            }
            """);

        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TagBlockingViolation);
    }

    // A match over a rejecting call is the handling form (language reference
    // §4.2), read off the rewritten program, so these run the whole analyzer.
    // The success binding takes the subject's tags, and a kind's payload
    // binding takes its field's tags from the error union.
    private const string HandlingFormTaint = """
        module Test.Taint

        tag PII propagates
        tag Public

        error Fault {
          Gone(@PII Why: String)
        }

        pure Keep(secret: @PII String): @PII String
          rejects Fault
          check secret.Length > 0 rejects Fault.Gone(secret)
        {
          return secret
        }

        pure Count(n: Integer): Integer
          rejects Fault
          check n > 0 rejects Fault.Gone("none")
        {
          return n
        }

        error Miss {
          Absent(Why: String)
        }

        pure Mask(n: Integer): @PII String
          rejects Miss
          check n > 0 rejects Miss.Absent("none")
        {
          return "masked"
        }

        pure Probe(input: String): Integer
          rejects Miss
          check input.Length > 0 rejects Miss.Absent(input)
        {
          return 1
        }
        """;

    private static List<Diagnostic> Declassifications(string host) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(HandlingFormTaint + "\n\n" + host)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.TagDeclassificationViolation)
            .ToList();

    [Fact]
    public void HandlingForm_SuccessBinding_KeepsTheSubjectsTags()
    {
        var diags = Declassifications("""
            pure Leak(secret: @PII String, fallback: @Public String): @Public String
            {
              return match Keep(secret) {
                Gone(_) => fallback
                value => value
              }
            }
            """);
        Assert.Single(diags);
    }

    [Theory]
    [InlineData("Gone(why) => why")]
    [InlineData("Gone { Why: why } => why")]
    public void HandlingForm_KindPayloadBinding_TakesTheFieldsTags(string arm)
    {
        var diags = Declassifications($$"""
            pure Leak(n: Integer): @Public String
            {
              return match Count(n) {
                {{arm}}
                _ => "counted"
              }
            }
            """);
        Assert.Single(diags);
    }

    [Fact]
    public void HandlingForm_AnUntaggedSuccessBinding_IsNotADeclassification()
    {
        var diags = Declassifications("""
            pure Shown(n: Integer): @Public Integer
            {
              return match Count(n) {
                Gone(_) => 0
                value => value
              }
            }
            """);
        Assert.Empty(diags);
    }

    // The kind's payload is read in the error union the callee declares, in
    // its module: the consumer imports only the callee, and in the second
    // cell declares an untagged union of the same name.
    [Theory]
    [InlineData("", "Gone(why) => why")]
    [InlineData("error Fault {\n  Gone(Why: String)\n}\n", "Test.Taint.Fault.Gone(why) => why")]
    public void HandlingForm_KindPayloadBinding_TakesTheFieldsTags_OverAnUnimportedErrorUnion(
        string local, string arm)
    {
        var consumer = $$"""
            module Test.App

            import Test.Taint { Count, Public }

            {{local}}
            pure Leak(n: Integer): @Public String
            {
              return match Count(n) {
                {{arm}}
                _ => "counted"
              }
            }
            """;
        var diags = SemanticAnalyzer.Analyze([TrulicParser.Parse(HandlingFormTaint), TrulicParser.Parse(consumer)])
            .Diagnostics
            .Where(d => d.Code == DiagnosticCodes.TagDeclassificationViolation)
            .ToList();
        Assert.Single(diags);
    }

    // The callee's output summary describes its success value. An untagged
    // payload field does not take a tagged success value's tags.
    [Theory]
    [InlineData("Absent(why) => why")]
    [InlineData("Absent { Why: why } => why")]
    public void HandlingForm_KindPayloadBinding_DoesNotTakeTheSuccessTags(string arm)
    {
        var diags = Declassifications($$"""
            pure Shown(n: Integer): @Public String
            {
              return match Mask(n) {
                {{arm}}
                _ => "masked"
              }
            }
            """);
        Assert.Empty(diags);
    }

    // A payload can carry the call's inputs, so it takes the arguments' tags.
    [Fact]
    public void HandlingForm_KindPayloadBinding_TakesTheArgumentsTags()
    {
        var diags = Declassifications("""
            pure Leak(secret: @PII String): @Public String
            {
              return match Probe(secret) {
                Absent(why) => why
                _ => "probed"
              }
            }
            """);
        Assert.Single(diags);
    }

    // A local typed from a module this one does not import resolves its fields
    // where its type was declared, never through a same-named type of this
    // module, whose @Secret field would otherwise answer for it.
    private const string CardsModule = """
        module Test.Cards

        tag PII propagates

        error Miss {
          Absent
        }

        /// A card.
        shape Card {
          @PII
          Number: String
          Label: String
        }

        /// A figure.
        union Fig {
          Circle(R: String)
        }

        tag Public

        /// A mark whose payload is tagged.
        union Mark {
          Spot(@PII Where: String)
        }

        /// Finds one.
        pure Find(n: Integer): Card
          rejects Miss
          check n > 0 rejects Miss.Absent
        {
          return Card { Number: "4242", Label: "visa" }
        }

        /// Draws one.
        pure Draw(n: Integer): Fig
        {
          return Fig.Circle("r")
        }

        /// Places one; the value is declared public, its payload field is not.
        pure Place(n: Integer): @Public Mark
        {
          return Mark.Spot("here")
        }

        /// A sleeve that holds a card; its own field is untagged.
        shape Sleeve {
          Inner: Card
        }

        /// Lends one; the value is declared public, its card field is not.
        pure Lend(n: Integer): @Public Card
        {
          return Card { Number: "4242", Label: "visa" }
        }

        /// Holds one; the value is declared public, the nested card field is not.
        pure Hold(n: Integer): @Public Sleeve
        {
          return Sleeve { Inner: Card { Number: "4242", Label: "visa" } }
        }

        /// A card under another name.
        type Wallet: Card

        /// Picks one, typed by the alias.
        pure Pick(n: Integer): Wallet
          rejects Miss
          check n > 0 rejects Miss.Absent
        {
          return Card { Number: "4242", Label: "visa" }
        }
        """;

    private static List<Diagnostic> SecretLeaks(string body) => Leaks(body, "@Secret");

    private static List<Diagnostic> Leaks(string body, string tag)
    {
        var wallet = $$"""
            module Test.Wallet

            import Test.Cards as C { Find, Draw, Place, Pick, Lend, Hold }

            tag Secret propagates
            tag Public

            /// A card of this module.
            shape Card {
              Number: String
              @Secret
              Label: String
            }

            /// A figure of this module.
            union Fig {
              Circle(@Secret R: String)
            }

            /// Shows one.
            pure Shown(n: Integer): @Public String
            {
              {{body}}
            }
            """;
        return SemanticAnalyzer.Analyze([TrulicParser.Parse(CardsModule), TrulicParser.Parse(wallet)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.TagDeclassificationViolation
                        && d.Message.Contains(tag) && d.Message.Contains("'Shown'"))
            .ToList();
    }

    [Theory]
    [InlineData("return match Find(n) {\n    Absent => \"none\"\n    c => c.Label\n  };")]
    [InlineData("return match Draw(n) {\n    Circle(r) => r\n  };")]
    [InlineData("return match Draw(n) {\n    Circle { R: r } => r\n  };")]
    public void ALocalTypedFromAnUnimportedModule_ResolvesItsFieldsWhereTheTypeIsDeclared(string body) =>
        Assert.Empty(SecretLeaks(body));

    // The same reads through this module's own types do take its @Secret
    // fields, so the cells above are not clean by default.
    [Theory]
    [InlineData("let c: Card = Card { Number: \"1\", Label: \"x\" };\n  return c.Label;")]
    [InlineData("let f: Fig = Fig.Circle(\"r\");\n  return match f {\n    Circle(r) => r\n  };")]
    public void ALocalTypedFromThisModule_TakesItsOwnFieldTags(string body) =>
        Assert.Single(SecretLeaks(body));

    // A payload of the foreign union takes its declared field tag in every
    // spelling of the arm, an alias whose list leaves the union out included.
    [Theory]
    [InlineData("Spot(w) => w")]
    [InlineData("Spot { Where: w } => w")]
    [InlineData("C.Mark.Spot(w) => w")]
    [InlineData("Test.Cards.Mark.Spot(w) => w")]
    public void APayloadOfAnUnimportedUnion_TakesItsDeclaredFieldTag(string arm) =>
        Assert.Single(Leaks($"return match Place(n) {{\n    {arm}\n  }};", "@PII"));

    // A field of a shape the import list leaves out takes its declared tag:
    // `Card.Number` is @PII in Test.Cards, untagged in this module's Card.
    [Theory]
    [InlineData("return match Find(n) {\n    Absent => \"none\"\n    c => c.Number\n  };")]
    [InlineData("return match C.Find(n) {\n    Absent => \"none\"\n    c => c.Number\n  };")]
    public void AFieldOfAnUnimportedShape_TakesItsDeclaredFieldTag(string body) =>
        Assert.Single(Leaks(body, "@PII"));

    // A field of a value typed by an alias of an unimported shape takes the
    // tag the shape declares: the alias reaches the shape in its own module.
    [Fact]
    public void AFieldThroughAnAliasOfAnUnimportedShape_TakesItsDeclaredFieldTag() =>
        Assert.Single(Leaks("return match Pick(n) {\n    Absent => \"none\"\n    w => w.Number\n  };", "@PII"));

    // A local bound to a call's result without an annotation takes the
    // callee's result type, so a field of it, also a nested one, keeps the
    // tag its declaring module puts on the field. The callee's value is
    // declared @Public, so the field tag is the only source of @PII here.
    [Theory]
    [InlineData("let c = Lend(n);\n  return c.Number;")]
    [InlineData("let s = Hold(n);\n  return s.Inner.Number;")]
    [InlineData("return Hold(n).Inner.Number;")]
    public void AFieldOfAnUnannotatedLocal_TakesItsDeclaredFieldTag(string body) =>
        Assert.Single(Leaks(body, "@PII"));

    // A local bound to a payload construction of an unimported union, in
    // either spelling, takes the union, so an arm over it binds the payload
    // with the tag the declaring module puts on the field.
    [Theory]
    [InlineData("let m = C.Mark.Spot(\"x\");\n  return match m {\n    Spot(w) => w\n  };")]
    [InlineData("let m = C.Mark.Spot { Where: \"x\" };\n  return match m {\n    Spot(w) => w\n  };")]
    public void APayloadOfAConstructedUnimportedUnion_TakesItsDeclaredFieldTag(string body) =>
        Assert.Single(Leaks(body, "@PII"));

    private static List<Diagnostic> CaseLeaks(string body)
    {
        var source = $$"""
            module Test.Pay

            tag PII propagates
            tag Public

            /// A card.
            shape Card {
              @PII
              Number: String
              Brand: String
            }

            /// An invoice.
            shape Invoice {
              Total: Integer
            }

            /// A payment.
            union Pay(Card, Invoice) {
              Cash(@PII Note: String, Memo: String)
            }

            /// A bag that may hold a card.
            union Bag(Option<Card>, Invoice)

            /// Shows one.
            pure Shown(p: Pay, b: Bag): @Public String
            {
              {{body}}
            }
            """;
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
        var leaks = diagnostics
            .Where(d => d.Code == DiagnosticCodes.TagDeclassificationViolation
                        && d.Message.Contains("@PII") && d.Message.Contains("'Shown'"))
            .ToList();
        // The fixture is clean apart from the leak each row is about.
        var others = diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && !leaks.Contains(d)
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(others.Count == 0, string.Join("\n", others));
        return leaks;
    }

    // A name a case binds holds the value the case narrows to (#1241): `Card c`
    // over a `Pay` is a `Card`, so `c.Number` takes the field's @PII; an
    // inline case's field takes its payload's tag; a card held by an
    // `Option<Card>` case and unwrapped by `Some(c)` is a `Card` too.
    [Theory]
    [InlineData("return match p {\n    Card c => c.Number\n    _ => \"x\"\n  };")]
    [InlineData("return match p {\n    Cash c => c.Note\n    _ => \"x\"\n  };")]
    [InlineData("return match b {\n    Option<Card> o => match o {\n      Some(c) => c.Number\n      None => \"none\"\n    }\n    _ => \"x\"\n  };")]
    public void AFieldOfANarrowedCase_TakesItsDeclaredFieldTag(string body) =>
        Assert.Single(CaseLeaks(body));

    // The same reads of untagged fields stay clean: the case's type, not a
    // blanket taint, decides.
    [Theory]
    [InlineData("return match p {\n    Card c => c.Brand\n    _ => \"x\"\n  };")]
    [InlineData("return match p {\n    Cash c => c.Memo\n    _ => \"x\"\n  };")]
    [InlineData("return match b {\n    Option<Card> o => match o {\n      Some(c) => c.Brand\n      None => \"none\"\n    }\n    _ => \"x\"\n  };")]
    public void AnUntaggedFieldOfANarrowedCase_StaysClean(string body) =>
        Assert.Empty(CaseLeaks(body));

    private static List<Diagnostic> DestructureLeaks(string body, string returns = "@Public String")
    {
        var source = $$"""
            module Test.Held

            tag PII propagates
            tag Public

            /// A person.
            shape Person {
              @PII
              Email: String
              Name: String
            }

            /// A card.
            shape Card {
              @PII
              Number: String
              Brand: String
              Owner: Person
            }

            /// An invoice.
            shape Invoice {
              Total: Integer
            }

            /// A holder of a card.
            shape Holder {
              Inner: Card
              Label: String
            }

            /// An account.
            entity Account {
              Id: Uuid

              @PII
              Email: String
              Handle: String
            }

            /// A payment.
            union Pay(Card, Invoice)

            /// A wrapped card.
            union Wrap(Holder, Invoice)

            /// An owner.
            union Owned(Account, Invoice)

            /// Shows one.
            pure Shown(p: Pay, w: Wrap, a: Owned, t: @PII Pay): {{returns}}
            {
              {{body}}
            }
            """;
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;
        var leaks = diagnostics
            .Where(d => d.Code == DiagnosticCodes.TagDeclassificationViolation
                        && d.Message.Contains("@PII") && d.Message.Contains("'Shown'"))
            .ToList();
        var others = diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && !leaks.Contains(d)
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(others.Count == 0, string.Join("\n", others));
        return leaks;
    }

    // A type case destructures through the fields of the type it holds
    // (#1241): `Card { Number: n }` over a `Pay` binds the card's @PII
    // `Number`, a held shape's field destructured in turn binds its own
    // tagged field, a held entity's tagged field is the same, a tag on the
    // union-typed parameter reaches every destructured field, and a field
    // whose type contains a tagged field carries that containment.
    [Theory]
    [InlineData("return match p {\n    Card { Number: n } => n\n    _ => \"\"\n  };", "@Public String")]
    [InlineData("return match w {\n    Holder { Inner: Card { Number: n } } => n\n    _ => \"\"\n  };", "@Public String")]
    [InlineData("return match w {\n    Holder { Inner: i } => i.Number\n    _ => \"\"\n  };", "@Public String")]
    [InlineData("return match a {\n    Account { Email: e } => e\n    _ => \"\"\n  };", "@Public String")]
    [InlineData("return match t {\n    Card { Brand: b } => b\n    _ => \"\"\n  };", "@Public String")]
    [InlineData("return match p {\n    Card { Owner: o } => o\n    _ => Person { Email: \"\", Name: \"\" }\n  };", "@Public Person")]
    public void ATypeCasesDestructuredField_TakesItsDeclaredTags(string body, string returns) =>
        Assert.Single(DestructureLeaks(body, returns));

    // The untagged fields the same patterns read stay clean.
    [Theory]
    [InlineData("return match p {\n    Card { Brand: b } => b\n    _ => \"\"\n  };")]
    [InlineData("return match w {\n    Holder { Inner: Card { Brand: b } } => b\n    _ => \"\"\n  };")]
    [InlineData("return match w {\n    Holder { Label: l } => l\n    _ => \"\"\n  };")]
    [InlineData("return match a {\n    Account { Handle: h } => h\n    _ => \"\"\n  };")]
    public void ATypeCasesDestructuredUntaggedField_StaysClean(string body) =>
        Assert.Empty(DestructureLeaks(body));

    // A receiver call applies the function its receiver is the first
    // argument of: `x.Mark()` returns what `Mark` declares, and
    // `secret.Constant()` returns what `Constant` returns, not its receiver.
    [Theory]
    [InlineData("Mark(x)", "Constant(secret)")]
    [InlineData("x.Mark()", "secret.Constant()")]
    public void AReceiverCall_CarriesTheTagsOfTheFunctionItApplies(string mark, string constant)
    {
        var diags = AnalyzeModule($$"""
            module Test.Taint

            tag PII propagates
            tag Public

            pure Mark(n: Integer): @PII Integer
            {
              return n
            }

            pure Constant(n: Integer): Integer
            {
              return 0
            }

            pure Leak(x: Integer): @Public Integer
            {
              return {{mark}}
            }

            pure Clean(secret: @PII Integer): @Public Integer
            {
              return {{constant}}
            }
            """);

        var leak = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.TagDeclassificationViolation, leak.Code);
        Assert.Equal(
            "Propagating tag '@PII' on the returned value violates the declassification contract of "
            + "function 'Leak': its return type is not annotated with '@PII'",
            leak.Message);
        Assert.Equal(18, leak.Location.Line);
    }

    [Theory]
    [InlineData("Pick(name, other)", false)]
    [InlineData("name.Pick(other)", false)]
    [InlineData("Pick(name, other)", true)]
    [InlineData("name.Pick(other)", true)]
    [InlineData("Helpers.Pick(name, other)", true)]
    public void TypedHelperKeepsOnlyTheReturnedArgument(string call, bool imported)
    {
        const string helper = """
            tag Public
            pure Pick(value: String, ignored: String): @Public String {
              return value
            }
            """;
        var caller = $$"""
            module Test.Use
            {{(imported ? "import Test.Helpers" : helper)}}
            tag PII propagates
            pure Leak(name: @PII String, other: String): @Public String {
              return {{call}}
            }
            pure Clean(name: String, other: @PII String): @Public String {
              return {{call}}
            }
            """;
        var violation = Assert.Single(imported
            ? AnalyzeModules("module Test.Helpers\n" + helper, caller)
            : AnalyzeModule(caller));
        Assert.Equal(DiagnosticCodes.TagDeclassificationViolation, violation.Code);
        Assert.Equal("Propagating tag '@PII' on the returned value violates the declassification contract of "
            + "function 'Leak': its return type is not annotated with '@PII'", violation.Message);
        Assert.Equal((imported ? 5 : 8, 10), (violation.Location.Line, violation.Location.Column));
    }
}
