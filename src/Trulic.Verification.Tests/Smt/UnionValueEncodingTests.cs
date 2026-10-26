using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// What the transition claims (#744, R2.6) taught the proof tier, read on
/// plain functions: a payload-free variant as a value, equality over a union
/// whose variants carry no payload, a <c>with</c> over declared fields, and an
/// <c>is { … }</c> row. A union input in a witness is its variant's name.
/// Equality over a union with a payload variant stays refused.
/// </summary>
public class UnionValueEncodingTests
{
    private static ProofConjectureDispatcher.Output Run(string source)
    {
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "the fixture must analyse clean:\n" + string.Join("\n", errors));
        return ProofConjectureDispatcher.Run([module], ["test.trulic"]);
    }

    private static VerificationResult Claim(ProofConjectureDispatcher.Output output, string entry) =>
        Assert.Single(output.Results, r => r.EntryName == entry);

    [Fact]
    public void AFunctionReturningAPayloadFreeVariant_IsProven_AndAFalseClaimNamesTheVariant()
    {
        var output = Run("""
            module Test.Unions

            union Light {
              Red
              Green
            }

            pure Next(l: Light): Light
              verify "n" {
                (Light.Red) == Light.Green
                (Light.Green) == Light.Red
              }
              verify "next changes the light" forall (l: Light) {
                (l) != l
              }
              verify "next is always green" forall (l: Light) {
                (l) == Light.Green
              }
            {
              return match l {
                Red => Light.Green
                Green => Light.Red
              };
            }
            """);

        Assert.Equal(VerificationState.Verified, Claim(output, "forall_Next_next_changes_the_light").State);
        var green = Claim(output, "forall_Next_next_is_always_green");
        Assert.Equal(VerificationState.Failed, green.State);
        Assert.Contains("l = Green", green.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AWithOverDeclaredFields_AndAnIsRow_AreProven()
    {
        var output = Run("""
            module Test.Unions

            shape Account {
              Balance: Integer
              Limit: Integer
            }

            pure Deposit(a: Account, n: Integer): Account
              verify "d" {
                (Account { Balance: 1, Limit: 5 }, 2) is { Balance: 3, Limit: 5 }
              }
              verify "deposit keeps the limit" forall (a: Account, n: Integer) where a.Balance <= 1000000 && n <= 1000000 && a.Balance >= 0 && n >= 0 {
                (a, n) is { Limit: a.Limit }
              }
              verify "deposit adds" forall (a: Account, n: Integer) where a.Balance <= 1000000 && n <= 1000000 && a.Balance >= 0 && n >= 0 {
                (a, n) == a with { Balance: a.Balance + n }
              }
            {
              return a with { Balance: a.Balance + n };
            }
            """);

        // The inputs are bounded: `a.Balance + n` must fit the field, and an
        // unbounded update is refused for its overflow (SmtDefectFreedomTests).
        Assert.Equal(VerificationState.Verified, Claim(output, "forall_Deposit_deposit_keeps_the_limit").State);
        Assert.Equal(VerificationState.Verified, Claim(output, "forall_Deposit_deposit_adds").State);
    }

    [Fact]
    public void EqualityOverAUnionWithAPayloadVariant_IsNotProven()
    {
        var output = Run("""
            module Test.Unions

            union Reply {
              Empty
              Text(Body: String)
            }

            pure Same(r: Reply): Reply
              verify "s" {
                (Reply.Empty) == Reply.Empty
              }
              verify "same is the identity" forall (r: Reply) {
                (r) == r
              }
            {
              return r;
            }
            """);

        Assert.NotEqual(VerificationState.Verified, Claim(output, "forall_Same_same_is_the_identity").State);
    }

    [Fact]
    public void AShapeWithAPayloadFreeUnionField_ComparesTheFieldByVariant()
    {
        // The two fixtures EntityIdentityProjectionTests now holds with a
        // payload variant, read here over a payload-free union: the field
        // joins the shape's field-wise equality, so the false claim fails and
        // the true one is proven.
        var output = Run("""
            module Test.Unions

            union Status {
              Draft
              Paid
            }

            shape Invoice {
              Ref: String
              State: Status
            }

            shape Window {
              Span: Status
              Ref: String
            }

            pure SameInvoice(x: Invoice, y: Invoice): Boolean
              verify "s" {
                (Invoice { Ref: "a", State: Status.Draft }, Invoice { Ref: "a", State: Status.Draft }) == true
              }
              verify "invoices with the same ref are equal" forall (x, y) where x.Ref == y.Ref {
                (x, y) == true
              }
            {
              return x == y;
            }

            pure SameSpan(x: Window, y: Window): Boolean
              verify "s" {
                (Window { Span: Status.Draft, Ref: "a" }, Window { Span: Status.Draft, Ref: "a" }) == true
              }
              verify "equal windows share a ref" forall (x, y) where x == y {
                (x, y) == true
              }
            {
              return x.Ref == y.Ref;
            }
            """);

        Assert.Equal(VerificationState.Failed, Claim(output, "forall_SameInvoice_invoices_with_the_same_ref_are_equal").State);
        Assert.Equal(VerificationState.Verified, Claim(output, "forall_SameSpan_equal_windows_share_a_ref").State);
    }
}
