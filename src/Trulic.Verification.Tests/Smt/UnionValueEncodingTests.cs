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
/// <c>is { … }</c> row. A union input in a witness is its variant's name,
/// with what the variant carries where the model gives it.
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

    /// <summary>
    /// A counter-example names a union input by its case and what the case
    /// carries (#1241, D8): a type case over a scalar as the case and the
    /// value it holds (<c>a = Integer 3</c>), a type case over a shape as the
    /// case and the shape's fields (<c>a = Card { Number: 3 }</c>), an
    /// inline case as the case and its payload fields. The structured
    /// witness is the case as a variant with the same values, a scalar held
    /// under <c>value</c> as the wire form writes it. A held value the model
    /// gives no readable value for (a union with a payload has no sort the
    /// solver can show) is the case alone, as before.
    /// </summary>
    [Theory]
    [InlineData("union Only(Integer)", "Only", "Integer n => n", "(1) == 1", @"a = Integer -?\d+(,|$)", "Integer", "value")]
    [InlineData("shape Card {\n  Number: Integer\n}\n\nunion Lone(Card)", "Lone", "Card c => c.Number", "(Card { Number: 2 }) == 2",
        @"a = Card \{ Number: -?\d+ \}", "Card", "Number")]
    [InlineData("union Reply {\n  Empty\n  Text(Size: Integer)\n}", "Reply", "Empty => 0\n    Text(size) => size", "(Reply.Empty) == 0",
        @"a = Text \{ Size: -?\d+ \}", "Text", "Size")]
    [InlineData("union Inner {\n  Num(Value: Integer)\n}\n\nunion Outer(Inner)", "Outer", "Inner => 1", "(Inner.Num(1)) == 1",
        @"a = Inner(,|$)", null, null)]
    public void ACounterExample_ShowsWhatAUnionInputsCaseCarries(
        string declarations, string union, string arms, string row, string shown, string? variant, string? field)
    {
        var output = Run($$"""
            module Test.Unions

            {{declarations}}

            pure Pick(a: {{union}}): Integer
              verify "p" {
                {{row}}
              }
              verify "pick is zero" forall (a: {{union}}) {
                (a) == 0
              }
            {
              return match a {
                {{arms}}
              };
            }
            """);

        var result = Claim(output, "forall_Pick_pick_is_zero");
        Assert.True(result.State == VerificationState.Failed, $"{result.State}: {result.Message}");
        Assert.Matches(shown, result.Message);
        Assert.DoesNotContain("!val!", result.Message, StringComparison.Ordinal);
        var witness = Assert.IsType<WitnessModel>(result.Witness).Fields!["a"];
        if (variant is null)
        {
            Assert.Equal(WitnessKind.Primitive, witness.Kind);
            return;
        }
        Assert.Equal(WitnessKind.Variant, witness.Kind);
        Assert.Equal(variant, witness.VariantName);
        Assert.Matches(@"^-?\d+$", witness.Fields![field!].PrimitiveValue);
    }

    /// <summary>
    /// A union input's held value ranges over what its type admits (#1241):
    /// a refined alias it holds, a refined field of a shape it holds, and the
    /// value of a union it holds in turn. So a claim that holds of every
    /// value a run can build is proven, rather than refuted by a value no
    /// run has (<c>a = Positive -1</c>).
    /// </summary>
    [Theory]
    [InlineData("union Only(Positive)", "Only", "Positive n => n", "(1) == 1")]
    [InlineData("shape Card {\n  Number: Positive\n}\n\nunion Lone(Card)", "Lone", "Card c => c.Number", "(Card { Number: 2 }) == 2")]
    [InlineData("union Inner {\n  Num(Value: Positive)\n}\n\nunion Outer(Inner)", "Outer", "Inner i => match i {\n      Num(v) => v\n    }", "(Inner.Num(1)) == 1")]
    public void AClaimOverAUnionInput_HoldsOfWhatItsHeldTypeAdmits(
        string declarations, string union, string arms, string row)
    {
        var output = Run($$"""
            module Test.Unions

            type Positive: Integer
              check value > 0 rejects "not positive"

            {{declarations}}

            pure Pick(a: {{union}}): Integer
              verify "p" {
                {{row}}
              }
              verify "pick is positive" forall (a: {{union}}) {
                (a) > 0
              }
            {
              return match a {
                {{arms}}
              };
            }
            """);

        var result = Claim(output, "forall_Pick_pick_is_positive");
        Assert.True(result.State == VerificationState.Verified, $"{result.State}: {result.Message}");
    }

    /// <summary>
    /// A record input reads as the fields the claim reads off it, nested
    /// records the same way, and two inputs of one type each by their own
    /// values. The solver's projection functions (<c>Field_A</c>) name no
    /// input, and a function of two inputs gives one value for neither, so
    /// they are no bindings of the counter-example (#1241).
    /// </summary>
    [Theory]
    [InlineData("w: Window", "w", "Window { A: 1, B: 1 }", "w.A == w.B", @"w = Window \{ A: -?\d+, B: -?\d+ \}$", "w", "A")]
    [InlineData("o: Outer", "o", "Outer { In: Window { A: 1, B: 2 }, C: 2 }", "o.In.B == o.C", @"o = Outer \{ In: Window \{ B: -?\d+ \}, C: -?\d+ \}$", "o", "C")]
    [InlineData("a: Window, b: Window", "a, b", "Window { A: 1, B: 1 }, Window { A: 1, B: 2 }", "a.A == b.A", @"a = Window \{ A: -?\d+ \}, b = Window \{ A: -?\d+ \}$", "b", "A")]
    public void ACounterExample_ShowsARecordInputByTheFieldsItReads(
        string parameters, string arguments, string example, string body, string shown, string input, string field)
    {
        var output = Run($$"""
            module Test.Records

            shape Window {
              A: Integer
              B: Integer
            }

            shape Outer {
              In: Window
              C: Integer
            }

            pure Holds({{parameters}}): Boolean
              verify "e" {
                ({{example}}) == true
              }
              verify "h" forall ({{parameters}}) {
                ({{arguments}}) == true
              }
            {
              return {{body}};
            }
            """);

        var result = Claim(output, "forall_Holds_h");
        Assert.True(result.State == VerificationState.Failed, $"{result.State}: {result.Message}");
        Assert.Matches(shown, result.Message);
        Assert.DoesNotContain("Field_", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("!val!", result.Message, StringComparison.Ordinal);
        var witness = Assert.IsType<WitnessModel>(result.Witness).Fields![input];
        Assert.Equal(WitnessKind.Shape, witness.Kind);
        Assert.Matches(@"^-?\d+$", witness.Fields![field].PrimitiveValue);
    }

    /// <summary>
    /// A union a function builds from its input is no input of the claim, so
    /// its case constructor is no binding of the counter-example.
    /// </summary>
    [Fact]
    public void ACounterExample_NamesNoCaseConstructor()
    {
        var output = Run("""
            module Test.Unions

            union Only(Integer)

            pure Same(a: Only, b: Only): Boolean
              verify "s" {
                (1, 1) == true
              }
            {
              return a == b;
            }

            pure IsFive(x: Integer): Boolean
              verify "f" {
                (5) == true
              }
              verify "every number is five" forall (x: Integer) {
                (x) == true
              }
            {
              return Same(x, 5);
            }
            """);

        var result = Claim(output, "forall_IsFive_every_number_is_five");
        Assert.True(result.State == VerificationState.Failed, $"{result.State}: {result.Message}");
        Assert.Matches(@"x = -?\d+", result.Message);
        Assert.DoesNotContain("mk_", result.Message, StringComparison.Ordinal);
    }
}
