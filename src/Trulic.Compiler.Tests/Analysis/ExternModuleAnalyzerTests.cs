using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// ADR-0001: 'extern' declarations are only legal inside modules introduced as
/// 'extern module Foo', which may contain only extern declarations and the
/// supporting error/union types referenced in their signatures.
/// </summary>
public class ExternModuleAnalyzerTests
{
    private static IReadOnlyList<Diagnostic> AnalyzeSource(string source)
    {
        var module = TrulicParser.Parse(source);
        return SemanticAnalyzer.Analyze([module]).Diagnostics;
    }

    // =========================================================================
    // Verification clauses on externs (#280)
    // =========================================================================

    [Fact]
    public void ExternWithForallClaim_IsRejected_WithTRULIC2043_NamingTheClaim()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample impl "Sample.impl.cs"

            public extern Hash(data: Bytes): Bytes
              verify "idempotent" forall (data) {
                (data) == data
              }
            """);
        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ForallClaimOnExtern);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(
            "extern 'Hash' cannot carry a 'verify … forall' claim ('idempotent'): an extern's body is opaque "
            + "to Z3 and to the sampler, so the claim can never be answered. Use 'verify' rows, which execute "
            + "against the bundled implementation.",
            diag.Message);
    }

    [Fact]
    public void ExternWithCheckClause_AndBareReturn_IsRejected_WithTRULIC2064()
    {
        // A check clause rejects into the extern's declared error type; with a
        // bare return the effective error is the synthetic ExternFault, which
        // has no user variants — the guard could never construct its rejection.
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample impl "Sample.impl.cs"

            error HashError {
              WeakSalt(ActualLength: Integer, MinimumLength: Integer)
            }

            public extern Derive(password: String, salt: Bytes): String
              check salt.length >= 8 rejects HashError.WeakSalt(salt.length, 8)
              verify "vector" {
                ("pw", Bytes.FromString("saltsalt")) == "x"
              }
            """);
        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ExternCheckRequiresResultReturn);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Derive", diag.Message);
        Assert.Contains("Result", diag.Message);
        Assert.True(diag.Location.Line > 0);
    }

    [Fact]
    public void ExternWithCheckClause_AndResultReturn_IsAccepted()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample impl "Sample.impl.cs"

            error HashError {
              WeakSalt(ActualLength: Integer, MinimumLength: Integer)
            }

            public extern Derive(password: String, salt: Bytes): Result<String, HashError>
              check salt.length >= 8 rejects HashError.WeakSalt(salt.length, 8)
              verify "vector" {
                ("pw", Bytes.FromString("saltsalt")) == "x"
              }
            """);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ExternCheckRequiresResultReturn);
    }

    [Fact]
    public void ExternWithVerifyRows_IsAccepted_NoForallDiagnostic()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample impl "Sample.impl.cs"

            public extern Hash(data: Bytes): Bytes
              verify "vector" {
                (Bytes.Empty) == Bytes.Empty
              }
            """);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ForallClaimOnExtern);
    }

    [Fact]
    public void PublicExternWithoutVerify_Warns_WithTRULIC3014()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample impl "Sample.impl.cs"

            public extern Hash(data: Bytes): Bytes
            """);
        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ExternMissingTestVectors);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("Hash", diag.Message);
    }

    [Fact]
    public void BareInternalExternWithoutVerify_IsExemptFromTRULIC3014()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample impl "Sample.impl.cs"

            extern Helper(data: Bytes): Bytes
            """);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ExternMissingTestVectors);
    }

    [Fact]
    public void PublicExternWithVerify_IsTRULIC3014Clean()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample impl "Sample.impl.cs"

            public extern Hash(data: Bytes): Bytes
              verify "vector" {
                (Bytes.Empty) == Bytes.Empty
              }
            """);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ExternMissingTestVectors);
    }

    [Fact]
    public void PublicExternWithoutBecause_Warns_WithTRULIC3019()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample impl "Sample.impl.cs"

            public extern Hash(data: Bytes): Bytes
              verify "vector" {
                (Bytes.Empty) == Bytes.Empty
              }
            """);
        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ExternMissingJustification);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Equal(
            "public extern 'Hash' has no 'because' clause: nothing records what the domain relies on in its host "
            + "implementation, or why that is believed. Add 'because \"…\"' after the signature (escalate to an "
            + "error, or silence it, via trulic.json).",
            diag.Message);
        Assert.Equal((3, 1), (diag.Location.Line, diag.Location.Column));
    }

    [Fact]
    public void PublicExternWithBecause_IsTRULIC3019Clean()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample impl "Sample.impl.cs"

            public extern Hash(data: Bytes): Bytes
              because "the BCL hash is deterministic"
              verify "vector" {
                (Bytes.Empty) == Bytes.Empty
              }
            """);
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    public void PublicExternWithABlankBecause_Warns_WithTRULIC3019(string because)
    {
        // A blank reason records nothing, so it does not count as one.
        var diagnostics = AnalyzeSource($$"""
            extern module Standard.Sample impl "Sample.impl.cs"

            public extern Hash(data: Bytes): Bytes
              because {{because}}
              verify "vector" {
                (Bytes.Empty) == Bytes.Empty
              }
            """);
        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ExternMissingJustification);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Equal(
            "public extern 'Hash' has an empty 'because' clause: nothing records what the domain relies on in its "
            + "host implementation, or why that is believed. Write the reason in 'because \"…\"' (escalate to an "
            + "error, or silence it, via trulic.json).",
            diag.Message);
        Assert.Equal((3, 1), (diag.Location.Line, diag.Location.Column));
    }

    [Fact]
    public void BareInternalExternWithoutBecause_IsExemptFromTRULIC3019()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample impl "Sample.impl.cs"

            extern Helper(data: Bytes): Bytes
            """);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ExternMissingJustification);
    }

    // =========================================================================
    // Happy paths
    // =========================================================================

    [Fact]
    public void ExternModule_WithOnlyExternsErrorsAndUnions_HasNoExternModuleDiagnostic()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample

            union HashAlgorithm {
              SHA256
              SHA512
            }

            error EncodingError {
              InvalidHexCharacter(Position: Integer, Character: String)
            }

            extern Sha256(data: Bytes): Bytes
            extern FromHex(text: String): Result<Bytes, EncodingError>
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ExternOutsideExternModule);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ExternModuleHasNonExternMember);
    }

    [Fact]
    public void ExternModule_WithImplClause_HasNoImplClauseDiagnostic()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample impl "Sample.impl.cs"

            extern Sha256(data: Bytes): Bytes
            """);

        Assert.DoesNotContain(diagnostics, d =>
            d.Code == DiagnosticCodes.ImplClauseOnNonExternModule);
    }

    [Fact]
    public void NonExternModule_WithImplClause_ReportsImplClauseOnNonExternModule()
    {
        var diagnostics = AnalyzeSource("""
            module Test.App impl "App.impl.cs"

            shape Order { Id: String }
            """);

        var diag = Assert.Single(
            diagnostics,
            d => d.Code == DiagnosticCodes.ImplClauseOnNonExternModule);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Test.App", diag.Message);
        Assert.True(diag.Location.Line > 0);
    }

    [Fact]
    public void NonExternModule_WithoutExterns_HasNoDiagnostic()
    {
        var diagnostics = AnalyzeSource("""
            module Test.Plain

            shape Order { Id: String }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ExternOutsideExternModule);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ExternModuleHasNonExternMember);
    }

    // =========================================================================
    // Extern outside extern module (TRULIC2039)
    // =========================================================================

    [Fact]
    public void ExternInNonExternModule_ProducesDiagnostic()
    {
        var diagnostics = AnalyzeSource("""
            module Test.App

            extern Sha256(data: Bytes): Bytes
            """);

        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ExternOutsideExternModule);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Sha256", diag.Message);
        Assert.Contains("extern module", diag.Message);
    }

    [Fact]
    public void MultipleExternsInNonExternModule_AllReported()
    {
        var diagnostics = AnalyzeSource("""
            module Test.App

            extern Sha256(data: Bytes): Bytes
            extern Sha512(data: Bytes): Bytes
            extern Md5(data: Bytes): Bytes
            """);

        var externDiags = diagnostics
            .Where(d => d.Code == DiagnosticCodes.ExternOutsideExternModule)
            .ToList();
        Assert.Equal(3, externDiags.Count);
        Assert.Contains(externDiags, d => d.Message.Contains("Sha256"));
        Assert.Contains(externDiags, d => d.Message.Contains("Sha512"));
        Assert.Contains(externDiags, d => d.Message.Contains("Md5"));
    }

    [Fact]
    public void ExternInNonExternModule_LocationPointsAtDeclaration()
    {
        var diagnostics = AnalyzeSource("""
            module Test.App

            extern Sha256(data: Bytes): Bytes
            """);

        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ExternOutsideExternModule);
        Assert.True(diag.Location.Line > 0, "Diagnostic must carry a real line number");
        Assert.True(diag.Location.Column > 0, "Diagnostic must carry a real column number");
    }

    // =========================================================================
    // Non-extern member in extern module (TRULIC2040)
    // =========================================================================

    [Fact]
    public void ExternModuleWithPureFunction_ProducesDiagnostic()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample

            extern Sha256(data: Bytes): Bytes

            pure Combine(a: Bytes, b: Bytes): Bytes {
              return a;
            }
            """);

        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ExternModuleHasNonExternMember);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Combine", diag.Message);
        Assert.Contains("pure", diag.Message);
    }

    [Fact]
    public void ExternModuleWithContextualFunction_ProducesDiagnostic()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample

            extern Sha256(data: Bytes): Bytes

            contextual Now(): Instant
              using [Moment] {
              return Moment;
            }
            """);

        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ExternModuleHasNonExternMember);
        Assert.Contains("Now", diag.Message);
        Assert.Contains("contextual", diag.Message);
    }

    [Fact]
    public void ExternModuleWithShape_ProducesDiagnostic()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample

            extern Sha256(data: Bytes): Bytes

            shape Order { Id: String }
            """);

        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ExternModuleHasNonExternMember);
        Assert.Contains("Order", diag.Message);
        Assert.Contains("shape", diag.Message);
    }

    [Fact]
    public void ExternModuleWithMultipleViolations_AllReported()
    {
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample

            extern Sha256(data: Bytes): Bytes

            shape Order { Id: String }

            pure Helper(x: Integer): Integer {
              return x;
            }
            """);

        var violations = diagnostics
            .Where(d => d.Code == DiagnosticCodes.ExternModuleHasNonExternMember)
            .ToList();
        Assert.Equal(2, violations.Count);
        Assert.Contains(violations, d => d.Message.Contains("Order"));
        Assert.Contains(violations, d => d.Message.Contains("Helper"));
    }

    [Fact]
    public void ExternModuleWithEachForbiddenDeclarationKind_AllReportedWithKindLabel()
    {
        // Per AGENTS.md: when code maps an N-state model to an M-state
        // vocabulary, assert the full mapping. The analyzer rejects
        // seven declaration kinds with distinct kind labels — every
        // one must produce a diagnostic that names both the offender
        // and the kind so users know what to remove.
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample

            extern Hash(data: Bytes): Bytes

            pure PureFn(x: Integer): Integer { return x; }

            contextual ContextualFn(): Integer
              using [Moment] { return 0; }

            shape SomeShape { Id: String }

            entity SomeEntity { Id: String, Name: String }

            trait SomeTrait { Total: Decimal }

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("must be non-negative")

            tag SomeTag

            union Evt {
              A
              B
            }

            shape ProjState { Count: Integer }

            projection ProjState handles Evt {
              init { Count: 0 }
              when A(evt) { return state with { Count: state.Count + 1 }; }
              when B(evt) { return state; }
            }
            """);

        var violations = diagnostics
            .Where(d => d.Code == DiagnosticCodes.ExternModuleHasNonExternMember)
            .ToList();

        Assert.Equal(9, violations.Count);
        AssertViolation(violations, "PureFn", "a pure function");
        AssertViolation(violations, "ContextualFn", "a contextual function");
        AssertViolation(violations, "SomeShape", "a shape declaration");
        AssertViolation(violations, "SomeEntity", "a entity declaration");
        AssertViolation(violations, "SomeTrait", "a trait declaration");
        AssertViolation(violations, "Money", "a type alias declaration");
        AssertViolation(violations, "SomeTag", "a tag declaration");
        AssertViolation(violations, "ProjState", "a shape declaration");
        AssertViolation(violations, "ProjState", "a projection declaration");

        // Every diagnostic must be an error with a real location.
        foreach (var d in violations)
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.True(d.Location.Line > 0, "diagnostic missing line: " + d.Message);
        }
    }

    private static void AssertViolation(IReadOnlyList<Diagnostic> violations, string offender, string kindPhrase) =>
        Assert.Single(violations, d => d.Message.Contains($"'{offender}'") && d.Message.Contains(kindPhrase));

    // =========================================================================
    // Result<T,E> returns are extern-only (TRULIC2044)
    // =========================================================================

    [Fact]
    public void NonExternPureFunctionWithResultReturn_IsRejected_WithTRULIC2044()
    {
        var diagnostics = AnalyzeSource("""
            module App.Core

            error MathError { DivByZero(Detail: String) }

            pure SafeDiv(a: Integer, b: Integer): Result<Integer, MathError>
            {
              return a;
            }
            """);

        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ResultReturnOnNonExtern);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        // Message must name the offender and point at the idiomatic alternative.
        Assert.Contains("'SafeDiv'", diag.Message);
        Assert.Contains("rejects", diag.Message);
        // Location points at the function declaration.
        Assert.Equal(5, diag.Location.Line);
    }

    [Fact]
    public void NonExternContextualFunctionWithResultReturn_IsRejected_WithTRULIC2044()
    {
        var diagnostics = AnalyzeSource("""
            module App.Core

            error ClockError { Skew(Detail: String) }

            contextual Stamp(id: String): Result<String, ClockError>
              using [Moment]
            {
              return id;
            }
            """);

        var diag = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ResultReturnOnNonExtern);
        Assert.Contains("'Stamp'", diag.Message);
    }

    [Fact]
    public void MultipleResultReturningFunctions_AllReported_NotJustTheFirst()
    {
        var diagnostics = AnalyzeSource("""
            module App.Core

            error E { Bad(Detail: String) }

            pure First(x: Integer): Result<Integer, E> { return x; }

            pure Clean(x: Integer): Integer { return x; }

            pure Second(x: Integer): Result<Integer, E> { return x; }
            """);

        var violations = diagnostics
            .Where(d => d.Code == DiagnosticCodes.ResultReturnOnNonExtern)
            .ToList();
        Assert.Equal(2, violations.Count);
        Assert.Single(violations, d => d.Message.Contains("'First'"));
        Assert.Single(violations, d => d.Message.Contains("'Second'"));
        Assert.DoesNotContain(violations, d => d.Message.Contains("'Clean'"));
    }

    [Fact]
    public void ExternWithResultReturn_IsAccepted_NoTRULIC2044()
    {
        // The extern form: the host impl constructs the Result.
        var diagnostics = AnalyzeSource("""
            extern module Standard.Sample impl "Sample.impl.cs"

            error EncodingError { InvalidHexCharacter(Position: Integer) }

            public extern FromHex(text: String): Result<Bytes, EncodingError>
              verify "round trip" {
                ("616263") == Bytes.FromString("abc")
              }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ResultReturnOnNonExtern);
    }

    [Fact]
    public void RejectsClauseFunction_IsAccepted_NoTRULIC2044()
    {
        // The idiomatic non-extern form: rejects wraps the return in Result
        // automatically; the declared return type stays the success type.
        var diagnostics = AnalyzeSource("""
            module App.Core

            error MathError { DivByZero(Detail: String) }

            pure SafeDiv(a: Integer, b: Integer): Integer
              rejects MathError
            {
              return a;
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ResultReturnOnNonExtern);
    }
}
