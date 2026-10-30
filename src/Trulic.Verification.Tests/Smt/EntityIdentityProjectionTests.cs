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
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
    }

    /// <summary>Discharge the proof in the FIRST source against the whole
    /// parsed set, so visibility (selective imports) and cross-module name
    /// collisions are modelled exactly as a real compile sees them.</summary>
    private static ProofDischargeEngine.Result Discharge(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToArray();
        var fn = modules[0].Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        var analysis = Trulic.Compiler.Analysis.ModuleAnalysis.Build(modules[0], modules);
        return ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, modules[0], analysis);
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
  verify ""equal ids mean equal customers"" forall (a, b) where a.Id == b.Id {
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
  verify ""different ids mean different customers"" forall (a, b) where a.Id != b.Id {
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
  verify ""names are irrelevant to identity"" forall (a, b) where a.Id == b.Id && a.Name != b.Name {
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
  verify ""different names mean different customers"" forall (a, b) where a.Name != b.Name {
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
  verify ""different ids are still equal"" forall (a, b) where a.Id != b.Id {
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
  verify ""any two customers are equal"" forall (a, b) {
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
  verify ""both identity components decide"" forall (a, b)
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
  verify ""one component is enough"" forall (a, b) where a.Region == b.Region {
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
  verify ""a differing component breaks equality"" forall (a, b) where a.Number != b.Number {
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
  verify ""buyer compares by identity"" forall (x, y)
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
  verify ""quantity still counts"" forall (x, y) where x.Buyer.Id == y.Buyer.Id {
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
  verify ""a different buyer breaks order equality"" forall (x, y) where x.Buyer.Id != y.Buyer.Id {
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
  verify ""nested shapes compare field-wise"" forall (a, b)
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
  verify ""baskets with the same owner are equal"" forall (x, y) where x.Owner == y.Owner {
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
        // A union whose payload has no equality the encoder expands (a
        // `List`) refuses at the field. A payload the encoder can compare is
        // compared case by case and field by field (#744), and a payload-free
        // union by variant; UnionValueEncodingTests holds those sides.
        var r = Discharge(@"
module T

union Status {
  Draft
  Paid(Amounts: List<Integer>)
}

shape Invoice {
  Ref: String
  State: Status
}

pure SameInvoice(x: Invoice, y: Invoice): Boolean
  verify ""invoices with the same ref are equal"" forall (x, y) where x.Ref == y.Ref {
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
  verify ""boxes with the same label are equal"" forall (a, b) where a.Label == b.Label {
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
  verify ""contacts with the same id are equal"" forall (x, y) where x.Id == y.Id {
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
  verify ""ambiguous customers"" forall (x, y) where x.Id == y.Id {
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
        var fn = a.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        var analysis = Trulic.Compiler.Analysis.ModuleAnalysis.Build(a, new[] { a, b });
        var r = ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, a, analysis);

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
  verify ""baskets with the same owner are equal"" forall (x, y) where x.Owner == y.Owner {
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
    // The built-in scalar table may only be reached on EVIDENCE that the name
    // is a built-in. A declaration always owns its spelling.
    // Deciding "this compares by value" from the name alone let a hidden or
    // non-aggregate declaration borrow Z3's `=` and discharge a false claim.
    // Each pair below differs ONLY in the type's name: the outcome must not.
    // ----------------------------------------------------------------------

    [Theory]
    [InlineData("Sku")]      // domain spelling withdrawn from the built-in vocabulary
    [InlineData("Widget")]   // shares nothing
    public void Refuses_EqualityOverEntityHiddenByASelectiveImport(string entityName)
    {
        // `Item` is imported selectively, so the entity typing its field is NOT
        // visible here: its declared equality (identity) cannot be read, and
        // the encoder must not fall back to comparing the opaque sort.
        var r = Discharge(
            @"
module A

import B { Item }

pure SameCode(x: Item, y: Item): Boolean
  verify ""equal items share a code"" forall (x, y) where x == y {
    (x, y) == true
  }
{
  return x.S.Code == y.S.Code;
}
",
            $@"
module B

entity {entityName} {{
  Id: String
  Code: String
}}

shape Item {{
  S: {entityName}
  Ref: String
}}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.EqualityInexpressible, r.Reason);
    }

    [Theory]
    [InlineData("Email")]    // domain spelling withdrawn from the built-in vocabulary
    [InlineData("Billable")] // shares nothing
    public void Refuses_EqualityOverTraitTypedField(string traitName)
    {
        // A trait-typed view is a contract, not a value with declared fields;
        // §3.7.5 gives the encoder nothing to expand for it.
        var r = Discharge($@"
module T

trait {traitName} {{
  Total: Integer
}}

shape Holder {{
  Addr: {traitName}
  Ref: String
}}

pure SameTotal(x: Holder, y: Holder): Boolean
  verify ""equal holders share a total"" forall (x, y) where x == y {{
    (x, y) == true
  }}
{{
  return x.Addr.Total == y.Addr.Total;
}}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.EqualityInexpressible, r.Reason);
    }

    [Fact]
    public void Refuses_EqualityOverUnionTypedFieldNamedLikeAScalar()
    {
        var r = Discharge(@"
module T

union Duration {
  Short
  Long(Days: List<Integer>)
}

shape Window {
  Span: Duration
  Ref: String
}

pure SameSpan(x: Window, y: Window): Boolean
  verify ""equal windows share a span"" forall (x, y) where x == y {
    (x, y) == true
  }
{
  return x.Ref == y.Ref;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.EqualityInexpressible, r.Reason);
    }

    [Fact]
    public void Verifies_EqualityOverGenuineBuiltInScalarField()
    {
        // Control for the two theories above: when NOTHING declares the name,
        // the built-in scalar table is reached and `=` stays exact.
        var r = Discharge(@"
module T

shape Holder {
  Addr: Zone
  Ref: String
}

pure SameAddr(x: Holder, y: Holder): Boolean
  verify ""equal holders share an address"" forall (x, y) where x == y {
    (x, y) == true
  }
{
  return x.Addr == y.Addr;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Ambiguity poison must key on the whole field signature. Two visible
    // declarations that agree on field NAMES but differ on field TYPES pin
    // neither equality — and must not let one declaration's plan run against
    // the other's field types, whichever import happens to be indexed last.
    // ----------------------------------------------------------------------

    [Theory]
    [InlineData("import B { W }\nimport C { W }")]
    [InlineData("import C { W }\nimport B { W }")]
    public void Refuses_EqualityWhenCollidingDeclarationsDifferOnlyInFieldTypes(string imports)
    {
        var r = Discharge(
            $@"
module A

{imports}

pure SameInner(x: W, y: W): Boolean
  verify ""equal wrappers share an inner name"" forall (x, y) where x == y {{
    (x, y) == true
  }}
{{
  return x.Inner.Name == y.Inner.Name;
}}
",
            @"
module B

entity Customer {
  Id: String
  Name: String
}

shape W {
  Inner: Customer
  K: String
}
",
            @"
module C

shape W {
  Inner: String
  K: String
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.EqualityInexpressible, r.Reason);
    }

    // ----------------------------------------------------------------------
    // The expansion is a DAG unfolding, so a diamond-shaped type graph is
    // exponential in its depth. Past a budget the obligation refuses — an
    // honest "can't-yet" — instead of degrading into a solver timeout.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_EqualityWhoseExpansionExceedsTheBudget()
    {
        var source = new System.Text.StringBuilder("module T\n\nshape L0 {\n  V: Integer\n}\n");
        for (int i = 1; i <= 16; i++)
        {
            source.Append($"\nshape L{i} {{\n  A: L{i - 1}\n  B: L{i - 1}\n}}\n");
        }
        source.Append(@"
pure SameDeep(x: L16, y: L16): Boolean
  verify ""deep equality"" forall (x, y) where x == y {
    (x, y) == true
  }
{
  return x == y;
}
");
        var r = Discharge(source.ToString());

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.EqualityInexpressible, r.Reason);
        Assert.Contains("budget", r.Detail!, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Verifies_DeepButAffordableExpansion()
    {
        // Control: the same shape of type graph, comfortably inside the budget,
        // still discharges — the budget must not swallow ordinary models.
        var source = new System.Text.StringBuilder("module T\n\nshape L0 {\n  V: Integer\n}\n");
        for (int i = 1; i <= 6; i++)
        {
            source.Append($"\nshape L{i} {{\n  A: L{i - 1}\n  B: L{i - 1}\n}}\n");
        }
        source.Append(@"
pure SameDeep(x: L6, y: L6): Boolean
  verify ""deep equality"" forall (x, y) where x == y {
    (x, y) == true
  }
{
  return x == y;
}
");
        var r = Discharge(source.ToString());

        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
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
  verify ""equal customers share a name"" forall (a, b) where a == b {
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
  verify ""equal customers share an id"" forall (a, b) where a == b {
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
  verify ""equal strings compare equal"" forall (s, t) where s == t {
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
  verify ""alias identity compares by value"" forall (a, b) where a.Id == b.Id {
    (a, b) == true
  }
{
  return a == b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }
}
