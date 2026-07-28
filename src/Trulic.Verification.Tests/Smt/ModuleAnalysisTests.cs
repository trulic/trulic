using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Coverage for <see cref="ModuleAnalysis"/>'s member-projection typing (#364).
/// The declared field type drives the SMT projection sort; if it isn't resolved
/// across module boundaries, a proof projecting a field on an imported
/// shape/entity falls back to the unsound name heuristic.
/// </summary>
public class ModuleAnalysisTests
{
    [Fact]
    public void MemberBaseTypeName_ResolvesLocalDecimalField()
    {
        var module = TrulicParser.Parse("module M\nshape Order {\n  Rate: Decimal\n}");
        var analysis = ModuleAnalysis.Build(module);
        Assert.Equal("Decimal", analysis.MemberBaseTypeName("Order", "Rate"));
    }

    [Fact]
    public void VariantFieldIndexing_DoesNotClobberACollidingShapeField()
    {
        // #394 review: variant fields index add-if-absent, so a variant whose
        // name collides with a shape (both `Paid`, both field `Amount`, but
        // different types) must not overwrite the shape's declared field type —
        // otherwise a downstream VC would reason over the wrong sort.
        var module = TrulicParser.Parse(
            "module M\n" +
            "shape Paid {\n  Amount: Decimal\n}\n" +
            "union Ev {\n  Paid(Amount: String)\n}\n");
        var analysis = ModuleAnalysis.Build(module);

        Assert.Equal("Decimal", analysis.MemberDeclaredTypeName("Paid", "Amount"));
        Assert.Equal("Decimal", analysis.MemberBaseTypeName("Paid", "Amount"));
    }

    [Fact]
    public void VariantFieldIndexing_ResolvesANonCollidingVariantField()
    {
        // The round-6 fix still works: a variant field whose name collides with
        // nothing resolves to the variant's declared payload type.
        var module = TrulicParser.Parse(
            "module M\nunion Ev {\n  Bumped(Amount: Integer)\n}\n");
        var analysis = ModuleAnalysis.Build(module);

        Assert.Equal("Integer", analysis.MemberDeclaredTypeName("Bumped", "Amount"));
        Assert.Equal("Integer", analysis.MemberBaseTypeName("Bumped", "Amount"));
    }

    [Fact]
    public void VariantFieldIndexing_CrossUnionSameNameDifferentType_IsPoisonedToNull()
    {
        // #394 review: two `Bumped` variants in different unions with the same
        // field name but DIFFERENT types are ambiguous — the key is poisoned so
        // the resolver returns null (column un-types → table Refuses honestly),
        // never a silent wrong sort from an unrelated variant.
        var module = TrulicParser.Parse(
            "module M\n" +
            "union A {\n  Bumped(Amount: Integer)\n}\n" +
            "union B {\n  Bumped(Amount: String)\n}\n");
        var analysis = ModuleAnalysis.Build(module);

        Assert.Null(analysis.MemberDeclaredTypeName("Bumped", "Amount"));
        Assert.Null(analysis.MemberBaseTypeName("Bumped", "Amount"));
    }

    [Fact]
    public void VariantFieldIndexing_CrossUnionSameNameSameType_StillResolves()
    {
        // Identical-type duplicates are harmless — no false poison.
        var module = TrulicParser.Parse(
            "module M\n" +
            "union A {\n  Bumped(Amount: Integer)\n}\n" +
            "union B {\n  Bumped(Amount: Integer)\n}\n");
        var analysis = ModuleAnalysis.Build(module);

        Assert.Equal("Integer", analysis.MemberDeclaredTypeName("Bumped", "Amount"));
    }

    [Fact]
    public void VariantFieldIndexing_UniqueVariant_ResolvesEvenAlongsideAnotherUnion()
    {
        // A variant that appears in exactly one union still resolves, even when
        // an unrelated poisoned collision exists elsewhere.
        var module = TrulicParser.Parse(
            "module M\n" +
            "union A {\n  Zapped(Amount: Integer)\n}\n" +
            "union B {\n  Other(Amount: String)\n}\n");
        var analysis = ModuleAnalysis.Build(module);

        Assert.Equal("Integer", analysis.MemberDeclaredTypeName("Zapped", "Amount"));
    }

    [Fact]
    public void MemberBaseTypeName_ResolvesImportedField_WhenBuiltWithAllModules()
    {
        // #364 cross-module: a field on an imported shape must still type to its
        // declared base, or the projection sort silently degrades to the name
        // heuristic across the module boundary.
        var lib = TrulicParser.Parse("module Lib\nshape Order {\n  Rate: Decimal\n}");
        var main = TrulicParser.Parse("module Main\nimport Lib\npure F(o: Order): Decimal { return o.Rate; }");

        var crossModule = ModuleAnalysis.Build(main, new[] { main, lib });
        Assert.Equal("Decimal", crossModule.MemberBaseTypeName("Order", "Rate"));

        // The single-module build cannot see the imported shape (documents why
        // the dispatcher passes the full module set).
        var single = ModuleAnalysis.Build(main);
        Assert.Null(single.MemberBaseTypeName("Order", "Rate"));
    }

    [Fact]
    public void MemberBaseTypeName_ResolvesImportedAliasFieldThroughChain()
    {
        // A field typed as an alias defined in another module resolves through
        // the cross-module alias chain to its primitive base.
        var lib = TrulicParser.Parse("module Lib\ntype Money: Decimal\nshape Invoice {\n  Total: Money\n}");
        var main = TrulicParser.Parse("module Main\nimport Lib\npure F(i: Invoice): Decimal { return i.Total; }");

        var crossModule = ModuleAnalysis.Build(main, new[] { main, lib });
        Assert.Equal("Decimal", crossModule.MemberBaseTypeName("Invoice", "Total"));
    }

    [Fact]
    public void MemberBaseTypeName_ReturnsNull_ForUnknownMember()
    {
        var module = TrulicParser.Parse("module M\nshape Order {\n  Rate: Decimal\n}");
        var analysis = ModuleAnalysis.Build(module);
        Assert.Null(analysis.MemberBaseTypeName("Order", "Nope"));
        Assert.Null(analysis.MemberBaseTypeName("Ghost", "Rate"));
    }

    [Fact]
    public void VariantPayloadTypeName_ResolvesPositionalField()
    {
        var module = TrulicParser.Parse(
            "module M\nunion Ev {\n  Bumped(Amount: Integer)\n}\n");
        var analysis = ModuleAnalysis.Build(module);
        Assert.Equal("Integer", analysis.VariantPayloadTypeName("Bumped", 0));
        Assert.Null(analysis.VariantPayloadTypeName("Bumped", 1)); // out of range
        Assert.Null(analysis.VariantPayloadTypeName("Ghost", 0));  // unknown variant
    }

    [Fact]
    public void VariantIndexing_UnrelatedNonImportedModule_DoesNotPoison()
    {
        // #394 review: a same-named variant in a DIFFERENT, non-imported module
        // must not poison this module's variant payload type. Only `module` and
        // its import closure are visible for variant indexing, so an unrelated
        // sibling merely parsed in the same run cannot make A's `Bumped`
        // ambiguous — a real completeness regression otherwise.
        var a = TrulicParser.Parse("module A\nunion Ev {\n  Bumped(Amount: Integer)\n}");
        var b = TrulicParser.Parse("module B\nunion Ev2 {\n  Bumped(Amount: String)\n}");

        var analysis = ModuleAnalysis.Build(a, new[] { a, b });
        Assert.Equal("Integer", analysis.MemberDeclaredTypeName("Bumped", "Amount"));
        Assert.Equal("Integer", analysis.VariantPayloadTypeName("Bumped", 0));
    }

    [Fact]
    public void VariantIndexing_ImportedDifferingVariant_StillPoisonsHonestly()
    {
        // The genuinely-imported case still poisons: A imports B, so B's differing
        // `Bumped(String)` is visible and the collision is real ambiguity.
        var a = TrulicParser.Parse("module A\nimport B\nunion Ev {\n  Bumped(Amount: Integer)\n}");
        var b = TrulicParser.Parse("module B\nunion Ev2 {\n  Bumped(Amount: String)\n}");

        var analysis = ModuleAnalysis.Build(a, new[] { a, b });
        Assert.Null(analysis.MemberDeclaredTypeName("Bumped", "Amount"));
        Assert.Null(analysis.VariantPayloadTypeName("Bumped", 0));
    }

    [Fact]
    public void ShapeIndexing_UnrelatedNonImportedShape_DoesNotOccupyVariantKey()
    {
        // #394 review: pass-1 shape/entity indexing is scoped to the import
        // closure too, so an unrelated non-imported module's shape named like a
        // visible variant no longer occupies the (variant, field) key and shadow
        // the real variant field with a wrong sort (the pass-1 twin of the
        // round-13 pass-2 poison leak).
        var a = TrulicParser.Parse("module A\nunion Ev {\n  Bumped(Amount: String)\n}");
        var b = TrulicParser.Parse("module B\nshape Bumped {\n  Amount: Decimal\n}");

        var analysis = ModuleAnalysis.Build(a, new[] { a, b });
        // B is not imported by A → A's variant Bumped(Amount: String) types the
        // key, NOT B's unrelated shape field (Decimal).
        Assert.Equal("String", analysis.MemberDeclaredTypeName("Bumped", "Amount"));
        Assert.Equal("String", analysis.VariantPayloadTypeName("Bumped", 0));
    }

    [Fact]
    public void ImportedShape_StillWinsVariantKey_364Preserved()
    {
        // Control: an IMPORTED shape is in the closure, so it still wins the key
        // (declared aggregate types take precedence) — #364 cross-module shape
        // typing is preserved; only genuinely non-imported modules drop out.
        var a = TrulicParser.Parse("module A\nimport B\nunion Ev {\n  Bumped(Amount: String)\n}");
        var b = TrulicParser.Parse("module B\nshape Bumped {\n  Amount: Decimal\n}");

        var analysis = ModuleAnalysis.Build(a, new[] { a, b });
        Assert.Equal("Decimal", analysis.MemberDeclaredTypeName("Bumped", "Amount"));
    }

    [Fact]
    public void AliasIndexing_UnrelatedNonImportedModule_DoesNotOverwriteBase()
    {
        // Coherence: alias-chain indexing is scoped to the closure too, so an
        // unrelated non-imported module's same-named alias cannot overwrite a
        // visible alias's base type (the alias twin of the shape/variant leak).
        var a = TrulicParser.Parse(
            "module A\ntype Money: Decimal\nshape Bill {\n  Total: Money\n}");
        var b = TrulicParser.Parse("module B\ntype Money: Integer");

        var analysis = ModuleAnalysis.Build(a, new[] { a, b });
        // A.Bill.Total resolves through A's Money (Decimal), not B's Money (Integer).
        Assert.Equal("Decimal", analysis.MemberBaseTypeName("Bill", "Total"));
    }

    [Fact]
    public void ShapeIndexing_SelectiveImport_HiddenAggregateDoesNotOverwriteEntry()
    {
        // Codex #394 review: aggregate field-type ENTRIES honor selective
        // imports. A imports only `Visible` from B, but B ALSO declares a
        // non-selected shape `Local`; that hidden `B.Local` must not overwrite
        // A's own `Local` entry (last-wins pass-1 leak → a false Failed/Refused).
        var a = TrulicParser.Parse(
            "module A\nimport B { Visible }\nshape Local {\n  Amount: String\n}");
        var b = TrulicParser.Parse(
            "module B\nshape Visible {\n  X: Integer\n}\nshape Local {\n  Amount: Decimal\n}");

        var analysis = ModuleAnalysis.Build(a, new[] { a, b });
        // A's own Local wins its key; B's hidden Local (Decimal) never contributes.
        Assert.Equal("String", analysis.MemberDeclaredTypeName("Local", "Amount"));
        Assert.Equal("String", analysis.MemberBaseTypeName("Local", "Amount"));
    }

    [Fact]
    public void ShapeIndexing_SelectivelyImportedShape_AliasFieldStillResolvesThroughChain()
    {
        // Control (#364 preserved): a SELECTED imported shape whose field is typed
        // by an alias — the entry comes from the selected shape (visible), and the
        // alias base still resolves through the transitive closure.
        var a = TrulicParser.Parse(
            "module A\nimport B { Invoice }\npure F(i: Invoice): Decimal { return i.Total; }");
        var b = TrulicParser.Parse(
            "module B\ntype Money: Decimal\nshape Invoice {\n  Total: Money\n}");

        var analysis = ModuleAnalysis.Build(a, new[] { a, b });
        Assert.Equal("Money", analysis.MemberDeclaredTypeName("Invoice", "Total"));
        Assert.Equal("Decimal", analysis.MemberBaseTypeName("Invoice", "Total"));
    }

    [Fact]
    public void VariantNamedFieldType_CollidingVisibleShape_ResolvesVariantField_NotAggregate()
    {
        // Codex #394 review (named sibling of the positional fix): a NAMED variant
        // field lookup resolves the VARIANT's own payload even when a same-named
        // (visible) shape OWNS the aggregate (name, field) key. The aggregate
        // lookup keeps returning the shape's type (shapes win pass-1).
        var a = TrulicParser.Parse("module A\nimport B\nunion Ev {\n  Bumped(Amount: Integer)\n}");
        var b = TrulicParser.Parse("module B\nshape Bumped {\n  Amount: String\n}");

        var analysis = ModuleAnalysis.Build(a, new[] { a, b });
        // The shape owns the aggregate key...
        Assert.Equal("String", analysis.MemberDeclaredTypeName("Bumped", "Amount"));
        // ...but the variant-specific named lookup resolves the variant's field.
        Assert.Equal("Integer", analysis.VariantNamedFieldTypeName("Bumped", "Amount"));
    }

    [Fact]
    public void VariantNamedFieldType_NoCollision_Resolves()
    {
        var module = TrulicParser.Parse("module M\nunion Ev {\n  Bumped(Amount: Integer)\n}");
        var analysis = ModuleAnalysis.Build(module);
        Assert.Equal("Integer", analysis.VariantNamedFieldTypeName("Bumped", "Amount"));
        Assert.Null(analysis.VariantNamedFieldTypeName("Bumped", "Ghost"));
        Assert.Null(analysis.VariantNamedFieldTypeName("Ghost", "Amount"));
    }

    [Fact]
    public void VariantNamedFieldType_CrossVariantDifferingType_IsPoisoned()
    {
        // Two visible variants declare `Bumped.Amount` differently → ambiguous,
        // so the named lookup un-types honestly (mirrors the positional poison).
        var module = TrulicParser.Parse(
            "module M\n" +
            "union A {\n  Bumped(Amount: Integer)\n}\n" +
            "union B {\n  Bumped(Amount: String)\n}\n");
        var analysis = ModuleAnalysis.Build(module);
        Assert.Null(analysis.VariantNamedFieldTypeName("Bumped", "Amount"));
    }

    [Fact]
    public void OwnerQualifiedPayload_BypassesBareNamePoison()
    {
        // Codex #394 :1449: two visible unions each declare a `Bumped` of differing
        // payload → the BARE-name index is poisoned (ambiguous). The OWNER-keyed
        // lookup disambiguates, so a qualified pattern types from its own union.
        var module = TrulicParser.Parse(
            "module M\n" +
            "union SomeUnion {\n  Bumped(Amount: Integer)\n}\n" +
            "union OtherUnion {\n  Bumped(Amount: String)\n}\n");
        var analysis = ModuleAnalysis.Build(module);

        // Bare name is poisoned...
        Assert.Null(analysis.VariantPayloadTypeName("Bumped", 0));
        Assert.Null(analysis.VariantNamedFieldTypeName("Bumped", "Amount"));
        // ...but the owner-qualified lookup resolves each union's own field.
        Assert.Equal("Integer", analysis.VariantPayloadTypeName("SomeUnion", "Bumped", 0));
        Assert.Equal("String", analysis.VariantPayloadTypeName("OtherUnion", "Bumped", 0));
        Assert.Equal("Integer", analysis.VariantNamedFieldTypeName("SomeUnion", "Bumped", "Amount"));
        Assert.Equal("String", analysis.VariantNamedFieldTypeName("OtherUnion", "Bumped", "Amount"));
        // Unknown owner / field / index → null.
        Assert.Null(analysis.VariantPayloadTypeName("Ghost", "Bumped", 0));
        Assert.Null(analysis.VariantPayloadTypeName("SomeUnion", "Bumped", 1));
        Assert.Null(analysis.VariantNamedFieldTypeName("SomeUnion", "Bumped", "Ghost"));
    }

    [Fact]
    public void VariantIndexing_TransitiveNonDirectImport_DoesNotPoison()
    {
        // Variant visibility is DIRECT-import only (own-only, #469): A imports B,
        // B imports C, but A does not import C — A cannot name C's `Bumped`, so
        // C's differing variant must NOT poison A's own `Bumped`.
        var a = TrulicParser.Parse("module A\nimport B\nunion Ev {\n  Bumped(Amount: Integer)\n}");
        var b = TrulicParser.Parse("module B\nimport C\nunion Evb {\n  Idle\n}");
        var c = TrulicParser.Parse("module C\nunion Evc {\n  Bumped(Amount: String)\n}");

        var analysis = ModuleAnalysis.Build(a, new[] { a, b, c });
        Assert.Equal("Integer", analysis.VariantPayloadTypeName("Bumped", 0));
    }

    [Fact]
    public void VariantIndexing_SelectiveImport_NonSelectedUnionDoesNotPoison()
    {
        // Codex #394 review: selective imports are honored. A imports only union
        // `Helper` from B, so B's OTHER (non-imported) union `Other` — which also
        // declares a `Bumped` — is invisible to A and cannot poison A's own
        // `Bumped(Integer)`.
        var a = TrulicParser.Parse(
            "module A\nimport B { Helper }\nunion Ev {\n  Bumped(Amount: Integer)\n}");
        var b = TrulicParser.Parse(
            "module B\nunion Helper {\n  Ping\n}\nunion Other {\n  Bumped(Amount: String)\n}");

        var analysis = ModuleAnalysis.Build(a, new[] { a, b });
        Assert.Equal("Integer", analysis.MemberDeclaredTypeName("Bumped", "Amount"));
        Assert.Equal("Integer", analysis.VariantPayloadTypeName("Bumped", 0));
    }

    [Fact]
    public void VariantIndexing_SelectivelyImportedDifferingUnion_StillPoisonsHonestly()
    {
        // Control: the union IS selectively imported and genuinely differs — so
        // the collision is real ambiguity and still poisons honestly.
        var a = TrulicParser.Parse(
            "module A\nimport B { Other }\nunion Ev {\n  Bumped(Amount: Integer)\n}");
        var b = TrulicParser.Parse(
            "module B\nunion Other {\n  Bumped(Amount: String)\n}");

        var analysis = ModuleAnalysis.Build(a, new[] { a, b });
        Assert.Null(analysis.VariantPayloadTypeName("Bumped", 0));
    }

    // ------------------------------------------------------------------
    // #367 — the declared-equality model backing the SMT identity projection.
    // ------------------------------------------------------------------

    [Fact]
    public void AggregateEquality_Shape_ComparesEveryDeclaredField()
    {
        var module = TrulicParser.Parse("module M\nshape Order {\n  Buyer: String\n  Qty: Integer\n}");
        var model = ModuleAnalysis.Build(module).AggregateEqualityFor("Order");

        Assert.NotNull(model);
        Assert.False(model!.IsEntity);
        Assert.Equal(new[] { "Buyer", "Qty" }, model.DeclaredFields);
        Assert.Empty(model.IdentityFields);
        Assert.Equal(new[] { "Buyer", "Qty" }, model.EqualityFields);
    }

    [Fact]
    public void AggregateEquality_Entity_ComparesConventionIdentityOnly()
    {
        var module = TrulicParser.Parse("module M\nentity Customer {\n  Id: String\n  Name: String\n}");
        var model = ModuleAnalysis.Build(module).AggregateEqualityFor("Customer");

        Assert.NotNull(model);
        Assert.True(model!.IsEntity);
        Assert.Equal(new[] { "Id", "Name" }, model.DeclaredFields);
        Assert.Equal(new[] { "Id" }, model.EqualityFields);
    }

    [Fact]
    public void AggregateEquality_Entity_HonorsTheExplicitIdentityClause()
    {
        var module = TrulicParser.Parse(
            "module M\nentity Booking(Region, Number) {\n  Region: String\n  Number: Integer\n  Note: String\n}");
        var model = ModuleAnalysis.Build(module).AggregateEqualityFor("Booking");

        Assert.Equal(new[] { "Region", "Number" }, model!.EqualityFields);
    }

    [Fact]
    public void AggregateEquality_Entity_WithUnresolvableIdentity_ComparesOnNothing()
    {
        // No `Id` / `{Name}Id` field and no explicit clause: the semantic
        // analyzer reports that separately, and the equality model exposes an
        // EMPTY decider set so the encoder refuses rather than treat every
        // value as equal.
        var module = TrulicParser.Parse("module M\nentity Ghost {\n  Label: String\n}");
        var model = ModuleAnalysis.Build(module).AggregateEqualityFor("Ghost");

        Assert.True(model!.IsEntity);
        Assert.Empty(model.EqualityFields);
    }

    [Fact]
    public void AggregateEquality_ImportedType_IsVisible()
    {
        var a = TrulicParser.Parse("module A\nimport B { Customer }\nshape Wrap {\n  C: Customer\n}");
        var b = TrulicParser.Parse("module B\nentity Customer {\n  Id: String\n  Name: String\n}");
        var analysis = ModuleAnalysis.Build(a, new[] { a, b });

        Assert.Equal(new[] { "Id" }, analysis.AggregateEqualityFor("Customer")!.EqualityFields);
    }

    [Fact]
    public void AggregateEquality_ConflictingVisibleDeclarations_ArePoisoned()
    {
        // Two visible declarations claim `Customer` with a DIFFERENT equality
        // (entity by identity vs shape structurally). The name cannot pin one
        // declared equality, so it is poisoned and the site refuses.
        var a = TrulicParser.Parse(
            "module A\nimport B { Customer }\nshape Customer {\n  Id: String\n  Name: String\n}");
        var b = TrulicParser.Parse("module B\nentity Customer {\n  Id: String\n  Name: String\n}");
        var analysis = ModuleAnalysis.Build(a, new[] { a, b });

        Assert.True(analysis.IsAmbiguousAggregate("Customer"));
        Assert.Null(analysis.AggregateEqualityFor("Customer"));
    }

    [Fact]
    public void AggregateEquality_IdenticalDuplicateDeclarations_StayPinned()
    {
        // Control: the same model declared twice is not ambiguity — the name
        // still pins one declared equality.
        var a = TrulicParser.Parse(
            "module A\nimport B { Customer }\nentity Customer {\n  Id: String\n  Name: String\n}");
        var b = TrulicParser.Parse("module B\nentity Customer {\n  Id: String\n  Name: String\n}");
        var analysis = ModuleAnalysis.Build(a, new[] { a, b });

        Assert.False(analysis.IsAmbiguousAggregate("Customer"));
        Assert.Equal(new[] { "Id" }, analysis.AggregateEqualityFor("Customer")!.EqualityFields);
    }

    [Fact]
    public void AggregateEquality_UndeclaredName_HasNoModel()
    {
        var module = TrulicParser.Parse("module M\nunion Status {\n  Draft\n  Paid\n}");
        var analysis = ModuleAnalysis.Build(module);

        Assert.Null(analysis.AggregateEqualityFor("Status"));
        Assert.Null(analysis.AggregateEqualityFor("String"));
        Assert.False(analysis.IsAmbiguousAggregate("Status"));
    }
}
