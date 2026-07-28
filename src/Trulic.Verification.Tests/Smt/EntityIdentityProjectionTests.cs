using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// #367 — the SMT tier's identity-projection encoding of §3.7.5 declared
/// equality. Every composite compares each field by that field's declared
/// equality; an entity's declared equality is its identity field(s), encoded
/// as <c>eq(a, b) ⇔ id(a) = id(b)</c> over uninterpreted projections.
///
/// <para>The group splits three ways: claims that now discharge because the
/// encoder models identity, claims that must stay refutable (a counter-example,
/// never a vacuous pass), and lattice positions the encoder still cannot
/// express — which must come back <c>Refused</c> with a reason rather than
/// discharge against an opaque sort.</para>
/// </summary>
public class EntityIdentityProjectionTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ProofBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ProofBlocks[0], fn, module);
    }

    private const string CustomerModule = @"
module T

entity Customer {
  Id: String
  Name: String
}
";

    // ----------------------------------------------------------------------
    // Entity equality IS identity equality — provable, not vacuous.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_IdentityEqualEntities_AreEqual()
    {
        var r = Discharge(CustomerModule + @"
pure SameCustomer(a: Customer, b: Customer): Boolean
  proof ""equal ids mean equal customers"" forall (a, b) where a.Id == b.Id {
    (a, b) == true
  }
{
  return a == b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_IdentityDifferentEntities_AreNotEqual()
    {
        var r = Discharge(CustomerModule + @"
pure SameCustomer(a: Customer, b: Customer): Boolean
  proof ""different ids mean different customers"" forall (a, b) where a.Id != b.Id {
    (a, b) == false
  }
{
  return a == b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_NonIdentityFieldsDoNotAffectEntityEquality()
    {
        // The §3.7.5 headline: `Name` is irrelevant to `Customer` equality, so
        // identity-equal customers stay equal however their names differ.
        var r = Discharge(CustomerModule + @"
pure SameCustomer(a: Customer, b: Customer): Boolean
  proof ""names are irrelevant to identity"" forall (a, b) where a.Id == b.Id && a.Name != b.Name {
    (a, b) == true
  }
{
  return a == b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    /// <summary>
    /// The unsoundness #367 was filed for. Under the per-name uninterpreted-sort
    /// encoding, Z3's congruence turned "their names differ" into "they are
    /// different entities" and discharged this claim — which §3.7.5 says is
    /// FALSE: two customers sharing an `Id` are equal whatever their names.
    /// It must now be refuted with a counter-example.
    /// </summary>
    [Fact]
    public void Fails_ClaimThatDifferentNamesImplyDifferentEntities()
    {
        var r = Discharge(CustomerModule + @"
pure SameCustomer(a: Customer, b: Customer): Boolean
  proof ""different names mean different customers"" forall (a, b) where a.Name != b.Name {
    (a, b) == false
  }
{
  return a == b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
        Assert.NotNull(r.Detail);
    }

    [Fact]
    public void Fails_ClaimThatIdentityDifferentEntitiesAreEqual()
    {
        var r = Discharge(CustomerModule + @"
pure SameCustomer(a: Customer, b: Customer): Boolean
  proof ""different ids are still equal"" forall (a, b) where a.Id != b.Id {
    (a, b) == true
  }
{
  return a == b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
        Assert.NotNull(r.Detail);
    }

    [Fact]
    public void Fails_ClaimThatUnrelatedEntitiesAreEqual()
    {
        // No `where` at all: nothing constrains the identities, so the claim is
        // refutable — the encoder must not treat entity equality as vacuous.
        var r = Discharge(CustomerModule + @"
pure SameCustomer(a: Customer, b: Customer): Boolean
  proof ""any two customers are equal"" forall (a, b) {
    (a, b) == true
  }
{
  return a == b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Multi-field identity.
    // ----------------------------------------------------------------------

    private const string BookingModule = @"
module T

entity Booking(Region, Number) {
  Region: String
  Number: Integer
  Note: String
}
";

    [Fact]
    public void Verifies_MultiFieldIdentity_AllComponentsEqual()
    {
        var r = Discharge(BookingModule + @"
pure SameBooking(a: Booking, b: Booking): Boolean
  proof ""both identity components decide"" forall (a, b)
    where a.Region == b.Region && a.Number == b.Number && a.Note != b.Note {
    (a, b) == true
  }
{
  return a == b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Fails_MultiFieldIdentity_WhenOneComponentDiffers()
    {
        var r = Discharge(BookingModule + @"
pure SameBooking(a: Booking, b: Booking): Boolean
  proof ""one component is enough"" forall (a, b) where a.Region == b.Region {
    (a, b) == true
  }
{
  return a == b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void Verifies_MultiFieldIdentity_OneDifferingComponentBreaksEquality()
    {
        var r = Discharge(BookingModule + @"
pure SameBooking(a: Booking, b: Booking): Boolean
  proof ""a differing component breaks equality"" forall (a, b) where a.Number != b.Number {
    (a, b) == false
  }
{
  return a == b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Composition: an entity inside a shape compares by identity; the shape's
    // own equality stays structural over its remaining fields.
    // ----------------------------------------------------------------------

    private const string OrderModule = @"
module T

entity Customer {
  Id: String
  Name: String
}

shape Order {
  Buyer: Customer
  Qty: Integer
}
";

    [Fact]
    public void Verifies_EntityInShape_ComparesByIdentity()
    {
        var r = Discharge(OrderModule + @"
pure SameOrder(x: Order, y: Order): Boolean
  proof ""buyer compares by identity"" forall (x, y)
    where x.Buyer.Id == y.Buyer.Id && x.Buyer.Name != y.Buyer.Name && x.Qty == y.Qty {
    (x, y) == true
  }
{
  return x == y;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Fails_EntityInShape_WhenNonEntityFieldDiffers()
    {
        // The shape's non-entity fields still compare structurally, so a
        // differing `Qty` breaks equality even with an identical buyer.
        var r = Discharge(OrderModule + @"
pure SameOrder(x: Order, y: Order): Boolean
  proof ""quantity still counts"" forall (x, y) where x.Buyer.Id == y.Buyer.Id {
    (x, y) == true
  }
{
  return x == y;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void Verifies_EntityInShape_DifferingBuyerIdentityBreaksEquality()
    {
        var r = Discharge(OrderModule + @"
pure SameOrder(x: Order, y: Order): Boolean
  proof ""a different buyer breaks order equality"" forall (x, y) where x.Buyer.Id != y.Buyer.Id {
    (x, y) == false
  }
{
  return x == y;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_ShapeInShape_RecursesStructurally()
    {
        var r = Discharge(@"
module T

shape Money2 {
  Amount: Decimal
}

shape Line {
  Price: Money2
  Qty: Integer
}

pure SameLine(a: Line, b: Line): Boolean
  proof ""nested shapes compare field-wise"" forall (a, b)
    where a.Price.Amount == b.Price.Amount && a.Qty == b.Qty {
    (a, b) == true
  }
{
  return a == b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Positions the encoder cannot express: Refused with a reason, never
    // discharged against an opaque sort.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_EqualityOverShapeWithCollectionField()
    {
        var r = Discharge(@"
module T

shape Basket {
  Items: List<String>
  Owner: String
}

pure SameBasket(x: Basket, y: Basket): Boolean
  proof ""baskets with the same owner are equal"" forall (x, y) where x.Owner == y.Owner {
    (x, y) == true
  }
{
  return x == y;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.NotNull(r.Detail);
        Assert.Contains("Basket.Items", r.Detail, System.StringComparison.Ordinal);
        Assert.Contains("List", r.Detail, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_EqualityOverShapeWithUnionField()
    {
        var r = Discharge(@"
module T

union Status {
  Draft
  Paid
}

shape Invoice {
  Ref: String
  State: Status
}

pure SameInvoice(x: Invoice, y: Invoice): Boolean
  proof ""invoices with the same ref are equal"" forall (x, y) where x.Ref == y.Ref {
    (x, y) == true
  }
{
  return x == y;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.NotNull(r.Detail);
        Assert.Contains("Invoice.State", r.Detail, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_EqualityOverGenericEnvelopeTypeParameter()
    {
        // `==` is the one operation a bare type parameter supports (§3.9.5),
        // but the encoder has no declared equality to expand for the payload,
        // so the envelope's structural equality cannot be closed.
        var r = Discharge(@"
module T

shape Box<TItem> {
  Item: TItem
  Label: String
}

pure SameBox(a: Box<String>, b: Box<String>): Boolean
  proof ""boxes with the same label are equal"" forall (a, b) where a.Label == b.Label {
    (a, b) == true
  }
{
  return a == b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.NotNull(r.Detail);
        Assert.Contains("Box.Item", r.Detail, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_EqualityOverOptionEnvelope()
    {
        var r = Discharge(@"
module T

shape Contact {
  Email: Option<String>
  Id: String
}

pure SameContact(x: Contact, y: Contact): Boolean
  proof ""contacts with the same id are equal"" forall (x, y) where x.Id == y.Id {
    (x, y) == true
  }
{
  return x == y;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Contains("Contact.Email", r.Detail!, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_EqualityOverAmbiguouslyDeclaredType()
    {
        // Two visible declarations claim `Customer` with a different declared
        // equality; the name pins neither, so the site refuses rather than
        // expand the wrong structure.
        var a = TrulicParser.Parse(@"
module A

import B { Customer }

shape Customer {
  Id: String
  Name: String
}

pure SameCustomer(x: Customer, y: Customer): Boolean
  proof ""ambiguous customers"" forall (x, y) where x.Id == y.Id {
    (x, y) == true
  }
{
  return x == y;
}
");
        var b = TrulicParser.Parse(@"
module B

entity Customer {
  Id: String
  Name: String
}
");
        var fn = a.Declarations.OfType<FunctionDecl>().Single(f => f.ProofBlocks.Count > 0);
        var analysis = Trulic.Compiler.Analysis.ModuleAnalysis.Build(a, new[] { a, b });
        var r = ProofDischargeEngine.Discharge(fn.ProofBlocks[0], fn, a, analysis);

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.EqualityInexpressible, r.Reason);
    }

    [Fact]
    public void RefusedEquality_CarriesTheEqualityInexpressibleReason()
    {
        // The four-state contract: a refusal is reported as Refused WITH its
        // reason, never flattened into an encoder error (#396's precedent).
        var r = Discharge(@"
module T

shape Basket {
  Items: List<String>
  Owner: String
}

pure SameBasket(x: Basket, y: Basket): Boolean
  proof ""baskets with the same owner are equal"" forall (x, y) where x.Owner == y.Owner {
    (x, y) == true
  }
{
  return x == y;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.EqualityInexpressible, r.Reason);
    }

    // ----------------------------------------------------------------------
    // The whole-module tier shares the substrate, so it inherits both halves:
    // an entity check discharges through the identity projection, and an
    // unexpandable one refuses with the same reason (never "operator").
    // ----------------------------------------------------------------------

    [Fact]
    public void ModuleVc_CheckOverEntityEquality_Discharges()
    {
        var output = ModuleVcGenerator.Run(
            new[] { TrulicParser.Parse(@"
module Test.Eq

entity Customer {
  Id: String
  Name: String
}

shape Pairing {
  Left: Customer
  Right: Customer
  check Left == Right rejects Mismatched(String)
}
") },
            new[] { "test.trulic" });

        var checkVc = output.Results.Single(r =>
            r.Claim == ModuleVcClaim.CheckSatisfiability && r.TargetFunction.EndsWith("Pairing", System.StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, checkVc.State);
    }

    [Fact]
    public void ModuleVc_CheckOverUnexpandableEquality_RefusesWithTheEqualityReason()
    {
        var output = ModuleVcGenerator.Run(
            new[] { TrulicParser.Parse(@"
module Test.Eq

shape Basket {
  Items: List<String>
  Owner: String
}

shape Pairing {
  Left: Basket
  Right: Basket
  check Left == Right rejects Mismatched(String)
}
") },
            new[] { "test.trulic" });

        var checkVc = output.Results.Single(r =>
            r.Claim == ModuleVcClaim.CheckSatisfiability && r.TargetFunction.EndsWith("Pairing", System.StringComparison.Ordinal));
        Assert.Equal(VerificationState.Refused, checkVc.State);
        Assert.Equal(VerificationFailureReason.EqualityInexpressible, checkVc.Reason);
        Assert.Contains("Basket.Items", checkVc.Message, System.StringComparison.Ordinal);
    }

    // ----------------------------------------------------------------------
    // The encoding must not over-claim: entity equality says the identity
    // fields agree and nothing else.
    // ----------------------------------------------------------------------

    [Fact]
    public void Fails_ClaimThatEqualEntitiesShareANonIdentityField()
    {
        var r = Discharge(CustomerModule + @"
pure SameName(a: Customer, b: Customer): Boolean
  proof ""equal customers share a name"" forall (a, b) where a == b {
    (a, b) == true
  }
{
  return a.Name == b.Name;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void Verifies_EqualEntitiesShareTheirIdentityField()
    {
        // The other half of the same contract: what entity equality DOES give.
        var r = Discharge(CustomerModule + @"
pure SameId(a: Customer, b: Customer): Boolean
  proof ""equal customers share an id"" forall (a, b) where a == b {
    (a, b) == true
  }
{
  return a.Id == b.Id;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Scalars keep exact `=`: the identity projection must not disturb the
    // positions the encoder already models soundly.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_StringEquality_StaysExact()
    {
        var r = Discharge(@"
module T

pure Echo(s: String, t: String): Boolean
  proof ""equal strings compare equal"" forall (s, t) where s == t {
    (s, t) == true
  }
{
  return s == t;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_AliasedIdentityField_ComparesByUnderlyingValue()
    {
        // A constrained alias resolves to its base before the equality plan is
        // built, so an alias-typed identity field compares by underlying value
        // (§3.7.5) rather than becoming an opaque per-alias sort.
        var r = Discharge(@"
module T

type AccountNo: Integer check value > 0 rejects BadAccountNo(Integer)

entity Account {
  Id: AccountNo
  Balance: Integer
}

pure SameAccount(a: Account, b: Account): Boolean
  proof ""alias identity compares by value"" forall (a, b) where a.Id == b.Id {
    (a, b) == true
  }
{
  return a == b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }
}
