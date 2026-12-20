using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class ContractValidatorTests
{
    private static IReadOnlyList<Diagnostic> ValidateSource(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var validator = new ContractValidator(symbols);
        return validator.Validate(module);
    }

    // =========================================================================
    // Happy-path verification
    // =========================================================================

    [Fact]
    public void Function_WithRejectsAndHappyPath_NoErrors()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            error ProcessError {
              Invalid(Reason: String)
            }

            pure Process(input: String): String
              rejects ProcessError
            {
              reject ProcessError.Invalid
              return "ok"

              verify "happy" {
                ("input") == "output"
                ("bad") rejects ProcessError.Invalid
              }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }

    [Fact]
    public void Function_WithRejectsButNoHappyPath_ProducesTRULIC3001()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            error ProcessError {
              Invalid(Reason: String)
            }

            pure Process(input: String): String
              rejects ProcessError
            {
              reject ProcessError.Invalid
              return "ok"

              verify "rejects-only" {
                ("bad") rejects ProcessError.Invalid
              }
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
    }

    [Fact]
    public void Function_WithRejectsAndHappyPathButMissingRejectionVerification_ProducesTRULIC3002()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            error ProcessError {
              Invalid(Reason: String)
            }

            pure Process(input: String): String
              rejects ProcessError
            {
              reject ProcessError.Invalid
              return "ok"

              verify "happy-only" {
                ("input") == "output"
              }
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }

    // =========================================================================
    // Closed rejection set
    // =========================================================================

    [Fact]
    public void Function_RejectUndeclaredVariant_ProducesTRULIC3004()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            error ProcessError {
              Invalid(Reason: String)
            }

            pure Process(input: String): String
              rejects ProcessError
            {
              reject ProcessError.NotAVariant
              return "ok"

              verify "tests" {
                ("input") == "output"
                ("bad") rejects ProcessError.NotAVariant
              }
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.ClosedRejectionSetViolation);
    }

    // Cross-union variant-name shadowing. Two unions may each declare `Boom`;
    // comparing the bare variant name lets `rejects E1` accept `reject E2.Boom`,
    // and codegen then emits `Result.Error<..., E1>(E2.Boom)` — CS1503. The
    // closed set is a set of variants OF ONE UNION, so the comparison must be
    // on the resolved owning declaration, not the name.
    [Fact]
    public void Function_RejectsSameNamedVariantOfAnotherUnion_ProducesTRULIC3004()
    {
        var diagnostics = ValidateSource("""
            module Test.M

            error E1 { Boom }

            error E2 { Boom }

            pure Process(n: Integer): Integer
              rejects E1
            {
              reject E2.Boom

              verify "rows" {
                (1) == 1
                (0) rejects E2.Boom
              }
            }
            """);

        var d = Assert.Single(diagnostics, x => x.Code == DiagnosticCodes.ClosedRejectionSetViolation);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        // Names the variant AND both unions, so the mismatch is visible.
        Assert.Equal(
            "Rejection 'Boom' is a variant of 'E2', not of 'E1', in function 'Process'",
            d.Message);
        // Points at the offending `reject`, not the function header.
        Assert.Equal(10, d.Location.Line);
        Assert.Equal(3, d.Location.Column);
    }

    [Fact]
    public void Function_CheckClauseRejectingAnotherUnionsVariant_ProducesTRULIC3004()
    {
        var diagnostics = ValidateSource("""
            module Test.M

            error E1 { Boom }

            error E2 { Boom }

            pure Process(n: Integer): Integer
              rejects E1
              check n > 0 rejects E2.Boom
            {
              return n

              verify "rows" {
                (1) == 1
                (0) rejects E2.Boom
              }
            }
            """);

        var d = Assert.Single(diagnostics, x => x.Code == DiagnosticCodes.ClosedRejectionSetViolation);
        Assert.Equal(
            "Rejection 'Boom' is a variant of 'E2', not of 'E1', in function 'Process'",
            d.Message);
        Assert.Equal(9, d.Location.Line);
        Assert.Equal(23, d.Location.Column);
    }

    [Fact]
    public void Function_RejectsItsOwnUnionsVariant_ProducesNoClosedSetViolation()
    {
        var diagnostics = ValidateSource("""
            module Test.M

            error E1 { Boom }

            error E2 { Boom }

            pure Process(n: Integer): Integer
              rejects E1
            {
              reject E1.Boom

              verify "rows" {
                (1) == 1
                (0) rejects E1.Boom
              }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ClosedRejectionSetViolation);
    }

    // =========================================================================
    // Dead contract members
    // =========================================================================

    [Fact]
    public void Function_DeclaredVariantNeverUsed_ProducesTRULIC3003Error()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            error ProcessError {
              Invalid(Reason: String)
              Expired(Reason: String)
            }

            pure Process(input: String): String
              rejects ProcessError
            {
              reject ProcessError.Invalid
              return "ok"

              verify "tests" {
                ("input") == "output"
                ("bad") rejects ProcessError.Invalid
              }
            }
            """);

        var deadMember = diagnostics.FirstOrDefault(d => d.Code == DiagnosticCodes.DeadContractMember);
        Assert.NotNull(deadMember);
        Assert.Equal(DiagnosticSeverity.Error, deadMember.Severity);
        Assert.Contains("Expired", deadMember.Message);
    }

    // =========================================================================
    // reject-variant traversal — a `reject` is reached through container
    // nodes (match-arm blocks, returned/let-bound match expressions). If the
    // traversal misses one, the variant drops out of `usedVariants`, which
    // both hides TRULIC3002 and fabricates a TRULIC3003 dead member.
    // =========================================================================

    [Fact]
    public void RejectInsideMatchArmBlock_IsCollectedForRejectionObligations()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            error ProcessError {
              Invalid(Reason: String)
            }

            pure Process(subject: String): String
              rejects ProcessError
            {
              match subject {
                _ => {
                  reject ProcessError.Invalid
                }
              }
              return "ok"

              verify "happy-only" {
                ("input") == "output"
              }
            }
            """);

        // The variant IS used (inside the match-arm block) — so it must be
        // reported as unverified, and never as a dead contract member.
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
    }

    [Fact]
    public void RejectInsideReturnedMatch_IsCollectedForRejectionObligations()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            error ProcessError {
              Invalid(Reason: String)
            }

            pure Process(subject: String): String
              rejects ProcessError
            {
              return match subject {
                _ => reject ProcessError.Invalid
              }

              verify "happy-only" {
                ("input") == "output"
              }
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
    }

    [Fact]
    public void RejectInsideLetBoundMatch_IsCollectedForRejectionObligations()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            error ProcessError {
              Invalid(Reason: String)
            }

            pure Process(subject: String): String
              rejects ProcessError
            {
              let r = match subject {
                _ => reject ProcessError.Invalid
              }
              return r

              verify "happy-only" {
                ("input") == "output"
              }
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
    }

    // =========================================================================
    // Universal happy-path verification — every function, not only rejecting ones
    // =========================================================================

    [Fact]
    public void Function_WithoutRejects_AndWithoutVerify_ProducesTRULIC3001()
    {
        // Before the verify-everywhere rule a non-rejecting function had no
        // verification obligation and this produced no diagnostic at all.
        var diagnostics = ValidateSource("""
            module Test.Module

            pure Simple(): String {
            }
            """);

        var diag = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Simple", diag.Message);
    }

    [Fact]
    public void Function_WithoutRejects_WithHappyPath_NoVerificationError()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            pure Simple(input: String): String
            {
              verify "happy" {
                ("input") == "output"
              }
            }
            """);

        Assert.DoesNotContain(diagnostics,
            d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
        Assert.DoesNotContain(diagnostics,
            d => d.Code == DiagnosticCodes.UntakenOutcome);
    }

    [Fact]
    public void EveryUnverifiedFunction_IsReportedIndependently()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            pure Alpha(): String {
            }

            pure Beta(): String {
            }
            """);

        var unverified = diagnostics
            .Where(d => d.Code == DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
        Assert.Equal(2, unverified.Count);
        Assert.Contains(unverified, d => d.Message.Contains("Alpha"));
        Assert.Contains(unverified, d => d.Message.Contains("Beta"));
    }

    /// <summary>
    /// The outcome obligation is judged after the rows ran (#302), so one row
    /// of a deeply branching body is no analysis diagnostic at all.
    /// </summary>
    [Fact]
    public void OneRowOfADeeplyBranchingBody_IsNoAnalysisDiagnostic()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            pure Branchy(a: Integer, b: Integer, c: Integer, d: Integer): String
            {
              if (a > 0) {
                if (b > 0) {
                  if (c > 0) {
                    return "c"
                  } else {
                    return "d"
                  }
                } else {
                  return "e"
                }
              } else {
                if (d > 0) {
                  return "f"
                } else {
                  return "g"
                }
              }

              verify "happy" {
                (1, 1, 1, 1) == "c"
              }
            }
            """);

        Assert.Empty(diagnostics);
    }

    /// <summary>
    /// A private function owes no row of its own (#1278): the rows that run
    /// it are judged after the run.
    /// </summary>
    [Fact]
    public void PrivateFunction_WithoutRows_OwesNoRowOfItsOwn()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            private pure Helper(): String {
            }
            """);

        Assert.Empty(diagnostics);
    }

    // =========================================================================
    // v0.4: Fulfills enforcement
    // =========================================================================

    [Fact]
    public void FulfillsOnFunction_WithoutVerify_Produces_TRULIC2025()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            pure Process(): String
              fulfills("SPEC-101")
            {
              return "ok"
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.FulfillsWithoutVerify);
    }

    [Fact]
    public void FulfillsOnFunction_WithVerify_Passes()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            pure Process(): String
              fulfills("SPEC-101")
            {
              return "ok"

              verify "happy" {
                () == "ok"
              }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.FulfillsWithoutVerify);
    }

    private static List<string> ParsedDiagnostics(string source) =>
        ValidateSource(source)
            .Select(d => $"{d.Location.Line}:{d.Location.Column} {d.Severity} {d.Code}")
            .ToList();

    [Fact]
    public void FulfillsOnFunction_VerifiedOnlyByAClaim_IsNotTRULIC2025()
    {
        // Codex 4430721018 sweep: TRULIC2025 keyed on example rows, so a
        // function verified only by a `forall` claim was told it has "no
        // verify blocks". A claim is one. What remains is TRULIC3001, the
        // missing happy-path row, which is a separate rule.
        Assert.Equal(
            ["3:1 Error TRULIC3001"],
            ParsedDiagnostics("""
                module Test.Module

                pure Double(n: Integer): Integer
                  fulfills("SPEC-101")
                {
                  return n * 2

                  verify "even" forall (n: Integer) {
                    (n) == n * 2
                  }
                }
                """));
    }

    [Fact]
    public void FulfillsOnFunction_WithNeitherRowNorClaim_IsTRULIC2025()
    {
        Assert.Equal(
            ["3:1 Error TRULIC3001", "3:1 Warning TRULIC2025"],
            ParsedDiagnostics("""
                module Test.Module

                pure Double(n: Integer): Integer
                  fulfills("SPEC-101")
                {
                  return n * 2
                }
                """));
    }

    [Fact]
    public void FulfillsOnVerifyBlock_Passes()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            pure Process(): String
            {
              return "ok"

              verify "happy" fulfills("SPEC-101", "GH-42") {
                () == "ok"
              }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.FulfillsWithoutVerify);
    }

    // =========================================================================
    // used-variant detection — check clauses. A `check ... rejects V`
    // produces V through the emitted guard, so V is not a dead contract
    // member (TRULIC3003) but still owes a rejection verify row (TRULIC3002).
    // =========================================================================

    [Fact]
    public void CheckClauseVariant_IsUsed_NotDead_ButStillRequiresRejectionVerification()
    {
        var diagnostics = ValidateSource("""
            module Test.Checks

            error GuardError {
              TooSmall(Value: Integer)
            }

            pure Guarded(n: Integer): Integer
              rejects GuardError
              check n >= 10 rejects GuardError.TooSmall(n)
            {
              return n

              verify "happy only" {
                (10) == 10
              }
            }
            """);

        // The check clause produces the variant, so it is not dead — but it
        // still needs a rejection verify row.
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.MissingRejectionVerification && d.Message.Contains("TooSmall"));
    }

    [Fact]
    public void CheckClauseVariant_WithRejectionRow_ReportsNothing()
    {
        var diagnostics = ValidateSource("""
            module Test.Checks

            error GuardError {
              TooSmall(Value: Integer)
            }

            pure Guarded(n: Integer): Integer
              rejects GuardError
              check n >= 10 rejects GuardError.TooSmall(n)
            {
              return n

              verify "both paths" {
                (10) == 10
                (3) rejects GuardError.TooSmall(3)
              }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }

    [Fact]
    public void BodyOnlyDeadVariant_StillWarns_WhenSiblingComesFromCheck()
    {
        var diagnostics = ValidateSource("""
            module Test.Checks

            error GuardError {
              TooSmall(Value: Integer)
              Unused(Value: Integer)
            }

            pure Guarded(n: Integer): Integer
              rejects GuardError
              check n >= 10 rejects GuardError.TooSmall(n)
            {
              return n

              verify "both paths" {
                (10) == 10
                (3) rejects GuardError.TooSmall(3)
              }
            }
            """);

        // Counting check-produced variants must not blanket-suppress the
        // dead-member analysis for the rest of the union.
        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.DeadContractMember && d.Message.Contains("Unused"));
    }

    // =========================================================================
    // used-variant detection — construct-form reject (#468(c) / #496).
    // `reject GuardError.TooSmall { ... }` parses as a ConstructExpr whose
    // Type.Name is the *dotted* "GuardError.TooSmall". The variant name is the
    // last segment ("TooSmall") — extracting the dotted string verbatim
    // fabricates a closed-set violation (TRULIC3004) and a dead-member warning
    // (TRULIC3003) on the real variant, and misnames the rejection-verify
    // obligation (TRULIC3002).
    // =========================================================================

    [Fact]
    public void ConstructFormReject_DeclaredVariant_NoFalseDiagnostics()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            error GuardError {
              TooSmall(Reason: String)
            }

            pure Guarded(input: String): String
              rejects GuardError
            {
              reject GuardError.TooSmall { Reason: "too small" }
              return "ok"

              verify "both" {
                ("input") == "output"
                ("bad") rejects GuardError.TooSmall
              }
            }
            """);

        // The variant IS declared and verified — no dead member, no closed-set
        // violation, no missing rejection verify.
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ClosedRejectionSetViolation);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
    }

    [Fact]
    public void ConstructFormReject_UndeclaredVariant_ProducesTRULIC3004_WithBareName()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            error GuardError {
              TooSmall(Reason: String)
            }

            pure Guarded(input: String): String
              rejects GuardError
            {
              reject GuardError.Nonexistent { Reason: "missing" }
              return "ok"

              verify "both" {
                ("input") == "output"
                ("bad") rejects GuardError.Nonexistent
              }
            }
            """);

        var closedSet = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ClosedRejectionSetViolation);
        Assert.Equal(DiagnosticSeverity.Error, closedSet.Severity);
        // The message names the bare variant, never the dotted "GuardError.Nonexistent".
        Assert.Contains("'Nonexistent'", closedSet.Message);
        Assert.DoesNotContain("GuardError.Nonexistent", closedSet.Message);
    }

    [Fact]
    public void ConstructFormReject_Unverified_ProducesTRULIC3002_WithBareName_AndNoDeadMember()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            error GuardError {
              TooSmall(Reason: String)
            }

            pure Guarded(input: String): String
              rejects GuardError
            {
              reject GuardError.TooSmall { Reason: "too small" }
              return "ok"

              verify "happy-only" {
                ("input") == "output"
              }
            }
            """);

        var missing = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.Contains("'TooSmall'", missing.Message);
        // The construct-form reject uses the variant, so it is neither a dead
        // member nor a closed-set violation.
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.ClosedRejectionSetViolation);
    }

    [Fact]
    public void ConstructFormCheckClause_DeclaredVariant_NotDead_ButRequiresRejectionVerify()
    {
        var diagnostics = ValidateSource("""
            module Test.Module

            error GuardError {
              TooSmall(Reason: String)
            }

            pure Guarded(n: Integer): String
              rejects GuardError
              check n >= 10 rejects GuardError.TooSmall { Reason: "too small" }
            {
              return "ok"

              verify "happy-only" {
                (10) == "ok"
              }
            }
            """);

        // A construct-form check clause produces the variant just like the
        // call form: not dead, but still owes a rejection verify row named by
        // the bare variant.
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
        var missing = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.Contains("'TooSmall'", missing.Message);
    }
}
