using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Unit tests for the EntityIdentityAnalyzer — identity resolution algorithm,
/// happy paths, and all error paths.
/// </summary>
public class EntityIdentityAnalyzerTests
{
    private static SourceLocation Loc => new(1, 1);

    private static FieldDecl Field(string name, string type, int line = 1) =>
        new(name, TypeRef.Simple(type), [], null, null, new SourceLocation(line, 1));

    private static FieldDecl OptionField(string name, string inner, int line = 1) =>
        new(name, new TypeRef("Option", [TypeRef.Simple(inner)], new SourceLocation(line, 1)), [], null, null, new SourceLocation(line, 1));

    private static FieldDecl ListField(string name, string inner, int line = 1) =>
        new(name, new TypeRef("List", [TypeRef.Simple(inner)], new SourceLocation(line, 1)), [], null, null, new SourceLocation(line, 1));

    private static EntityDecl Entity(string name, IReadOnlyList<string>? explicitIdentity, params FieldDecl[] fields) =>
        new(name, [], [], fields, [], null, [], [], [], explicitIdentity, null, Loc);

    private static ModuleDecl Module(params EntityDecl[] entities) =>
        new("Test", [], entities, null, Loc);

    // =========================================================================
    // Happy path — conventional "Id"
    // =========================================================================

    [Fact]
    public void ConventionalId_ResolvesToId()
    {
        var entity = Entity("Order", null, Field("Id", "Uuid"), Field("Status", "String"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out var resolved);

        Assert.Empty(diagnostics);
        Assert.True(resolved.ContainsKey("Order"));
        Assert.Equal(["Id"], resolved["Order"]);
    }

    [Fact]
    public void ConventionalEntityNameId_ResolvesToEntityNameId()
    {
        var entity = Entity("Product", null, Field("ProductId", "Uuid"), Field("Name", "String"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out var resolved);

        Assert.Empty(diagnostics);
        Assert.Equal(["ProductId"], resolved["Product"]);
    }

    [Fact]
    public void ExplicitSingleField_UsedDirectly()
    {
        var entity = Entity("Customer", ["Email"], Field("Email", "Email"), Field("Name", "String"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out var resolved);

        Assert.Empty(diagnostics);
        Assert.Equal(["Email"], resolved["Customer"]);
    }

    [Fact]
    public void ExplicitCompositeKey_UsedDirectly()
    {
        var entity = Entity("Enrollment", ["StudentId", "CourseId"],
            Field("StudentId", "Uuid"),
            Field("CourseId", "Uuid"),
            Field("Grade", "String"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out var resolved);

        Assert.Empty(diagnostics);
        Assert.Equal(["StudentId", "CourseId"], resolved["Enrollment"]);
    }

    [Fact]
    public void ExplicitClause_SameAsConvention_IsValid()
    {
        // Explicit clause selecting a conventionally-named field is always allowed.
        var entity = Entity("Order", ["Id"], Field("Id", "Uuid"), Field("Status", "String"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out var resolved);

        Assert.Empty(diagnostics);
        Assert.Equal(["Id"], resolved["Order"]);
    }

    [Fact]
    public void GenericEntity_StripTypeParams_UsesBaseName()
    {
        // entity Page<T> — convention uses "Page" not "Page<T>"
        var entity = new EntityDecl("Page", ["T"], [], [Field("PageId", "Uuid")], [], null, [], [], [], null, null, Loc);
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out var resolved);

        Assert.Empty(diagnostics);
        Assert.Equal(["PageId"], resolved["Page"]);
    }

    // =========================================================================
    // Error: ambiguous convention
    // =========================================================================

    [Fact]
    public void AmbiguousConvention_EmitsTRULIC2031()
    {
        var entity = Entity("Order", null, Field("Id", "Uuid"), Field("OrderId", "Uuid"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityAmbiguousIdentity, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Order", diag.Message);
        Assert.Contains("Id", diag.Message);
        Assert.Contains("OrderId", diag.Message);
    }

    // =========================================================================
    // Error: no identity field
    // =========================================================================

    [Fact]
    public void NoIdentityField_NoCandidate_UsesBaseMessage()
    {
        var entity = Entity("Product", null, Field("Name", "String"), Field("Price", "Decimal"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityNoIdentityField, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(
            "entity 'Product' has no identity field. Identity is matched by exact field name: "
            + "declare 'Id' or 'ProductId', or specify it explicitly with 'entity Product(FieldName)'.",
            diag.Message);
        Assert.Equal(1, diag.Location.Line);
        Assert.Equal(1, diag.Location.Column);
    }

    [Fact]
    public void NoIdentityField_SubstringNearMiss_ListsCandidateAndExplainsRule()
    {
        // entity Enrollment { EnrollmentIdentifier: Uuid } — 'EnrollmentIdentifier'
        // is a substring near-miss for the exact convention 'EnrollmentId'.
        var entity = Entity("Enrollment", null,
            Field("EnrollmentIdentifier", "Uuid"),
            Field("Grade", "String"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityNoIdentityField, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(
            "entity 'Enrollment' has no identity field. Identity is matched by exact field name "
            + "('Id' or 'EnrollmentId'). Field 'EnrollmentIdentifier' is a near-miss; declare it "
            + "explicitly with 'entity Enrollment(EnrollmentIdentifier)', or rename it.",
            diag.Message);
        Assert.Equal(1, diag.Location.Line);
        Assert.Equal(1, diag.Location.Column);
    }

    [Fact]
    public void NoIdentityField_CamelCaseCasingSlip_IsNearMiss()
    {
        // 'enrollmentId' — right shape, wrong case: a token-terminal 'Id' segment.
        var entity = Entity("Enrollment", null,
            Field("enrollmentId", "Uuid"),
            Field("Grade", "String"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityNoIdentityField, diag.Code);
        Assert.Equal(
            "entity 'Enrollment' has no identity field. Identity is matched by exact field name "
            + "('Id' or 'EnrollmentId'). Field 'enrollmentId' is a near-miss; declare it "
            + "explicitly with 'entity Enrollment(enrollmentId)', or rename it.",
            diag.Message);
    }

    [Fact]
    public void NoIdentityField_AllCapsIdSuffix_IsNearMiss()
    {
        // 'UserID' — a token-terminal all-caps 'ID' segment; exact match is 'UserId'.
        var entity = Entity("User", null,
            Field("UserID", "Uuid"),
            Field("Name", "String"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityNoIdentityField, diag.Code);
        Assert.Equal(
            "entity 'User' has no identity field. Identity is matched by exact field name "
            + "('Id' or 'UserId'). Field 'UserID' is a near-miss; declare it explicitly with "
            + "'entity User(UserID)', or rename it.",
            diag.Message);
    }

    [Fact]
    public void NoIdentityField_MidWordIdLetters_NotFlaggedAsNearMiss()
    {
        // 'Valid', 'Grid', 'Middle' merely contain the letters "id" mid-word; none
        // is an identity token, so no near-miss is suggested — base message only.
        var entity = Entity("Widget", null,
            Field("Valid", "Boolean"),
            Field("Grid", "String"),
            Field("Middle", "String"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityNoIdentityField, diag.Code);
        Assert.Equal(
            "entity 'Widget' has no identity field. Identity is matched by exact field name: "
            + "declare 'Id' or 'WidgetId', or specify it explicitly with 'entity Widget(FieldName)'.",
            diag.Message);
    }

    [Fact]
    public void NoIdentityField_DuplicateNearMissFields_ListedOnce()
    {
        // Duplicate field decls (reported separately by the type checker) must not
        // produce repeated entries in the near-miss list.
        var entity = Entity("Enrollment", null,
            Field("EnrollmentIdentifier", "Uuid"),
            Field("EnrollmentIdentifier", "String"),
            Field("Grade", "String"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityNoIdentityField, diag.Code);
        Assert.Equal(
            "entity 'Enrollment' has no identity field. Identity is matched by exact field name "
            + "('Id' or 'EnrollmentId'). Field 'EnrollmentIdentifier' is a near-miss; declare it "
            + "explicitly with 'entity Enrollment(EnrollmentIdentifier)', or rename it.",
            diag.Message);
    }

    [Fact]
    public void NoIdentityField_MultipleNearMisses_ListsAllAndSuggestsFirst()
    {
        var entity = Entity("Enrollment", null,
            Field("EnrollmentIdentifier", "Uuid"),
            Field("EnrollmentKey", "Uuid"),
            Field("Grade", "String"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityNoIdentityField, diag.Code);
        Assert.Equal(
            "entity 'Enrollment' has no identity field. Identity is matched by exact field name "
            + "('Id' or 'EnrollmentId'). Fields 'EnrollmentIdentifier', 'EnrollmentKey' are "
            + "near-misses; declare one explicitly with 'entity Enrollment(EnrollmentIdentifier)', "
            + "or rename it.",
            diag.Message);
    }

    [Fact]
    public void NoIdentityField_GenericEntity_SuggestionKeepsTypeParams()
    {
        // entity Page<T> { ... } — the suggested explicit-identity clause must
        // carry the type params ('entity Page<T>(...)'), or it isn't valid to paste.
        var entity = new EntityDecl("Page", ["T"], [], [Field("Content", "String")],
            [], null, [], [], [], null, null, Loc);
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityNoIdentityField, diag.Code);
        Assert.Equal(
            "entity 'Page<T>' has no identity field. Identity is matched by exact field name: "
            + "declare 'Id' or 'PageId', or specify it explicitly with 'entity Page<T>(FieldName)'.",
            diag.Message);
    }

    [Fact]
    public void NoIdentityField_GenericEntity_NearMissSuggestionKeepsTypeParams()
    {
        var entity = new EntityDecl("Page", ["T"], [], [Field("PageIdentifier", "Uuid")],
            [], null, [], [], [], null, null, Loc);
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityNoIdentityField, diag.Code);
        Assert.Equal(
            "entity 'Page<T>' has no identity field. Identity is matched by exact field name "
            + "('Id' or 'PageId'). Field 'PageIdentifier' is a near-miss; declare it explicitly "
            + "with 'entity Page<T>(PageIdentifier)', or rename it.",
            diag.Message);
    }

    // =========================================================================
    // Error: explicit field not found in body
    // =========================================================================

    [Fact]
    public void ExplicitFieldNotFound_EmitsTRULIC2033()
    {
        var entity = Entity("Customer", ["UserId"], Field("Email", "Email"), Field("Name", "String"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityIdentityFieldNotFound, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Customer", diag.Message);
        Assert.Contains("UserId", diag.Message);
    }

    [Fact]
    public void ExplicitCompositePartiallyMissing_ReportsEachMissing()
    {
        var entity = Entity("Enrollment", ["StudentId", "CourseId"],
            Field("StudentId", "Uuid")
            // CourseId is missing
        );
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.EntityIdentityFieldNotFound &&
            d.Message.Contains("CourseId"));
    }

    // =========================================================================
    // Error: optional identity field
    // =========================================================================

    [Fact]
    public void OptionalIdentityField_EmitsTRULIC2034()
    {
        var entity = Entity("Order", null, OptionField("Id", "Uuid", 2));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityOptionalIdentityField, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Order", diag.Message);
        Assert.Contains("Id", diag.Message);
        Assert.Equal(2, diag.Location.Line);
    }

    [Fact]
    public void ExplicitOptionalIdentityField_EmitsTRULIC2034()
    {
        var entity = Entity("Customer", ["Email"], OptionField("Email", "Email", 3));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.EntityOptionalIdentityField, diagnostics[0].Code);
        Assert.Equal(3, diagnostics[0].Location.Line);
    }

    // =========================================================================
    // Error: collection identity field
    // =========================================================================

    [Fact]
    public void CollectionIdentityField_List_EmitsTRULIC2035()
    {
        var entity = Entity("Order", null, ListField("Id", "Uuid", 4));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityCollectionIdentityField, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Order", diag.Message);
        Assert.Contains("Id", diag.Message);
        Assert.Equal(4, diag.Location.Line);
    }

    [Fact]
    public void CollectionIdentityField_Map_EmitsTRULIC2035()
    {
        var id = new FieldDecl("Id",
            new TypeRef("Map", [TypeRef.Simple("String"), TypeRef.Simple("Uuid")], Loc),
            [], null, null, new SourceLocation(5, 1));
        var entity = Entity("Order", null, id);
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.EntityCollectionIdentityField, diagnostics[0].Code);
    }

    // =========================================================================
    // #399 case 3 — a generic (type-argument-bearing) type cannot be identity
    // =========================================================================

    private static FieldDecl GenericField(string name, string outer, string inner, int line = 1) =>
        new(name, new TypeRef(outer, [TypeRef.Simple(inner)], new SourceLocation(line, 1)),
            [], null, null, new SourceLocation(line, 1));

    [Fact]
    public void GenericIdentityField_Wrapper_EmitsTRULIC2090()
    {
        // `Id: Wrapper<Uuid>` — a user generic envelope as identity.
        var entity = Entity("Widget", null, GenericField("Id", "Wrapper", "Uuid", 4));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out var resolved);

        var diag = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.GenericIdentityField, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Widget", diag.Message);
        Assert.Contains("Id", diag.Message);
        Assert.Contains("Wrapper<Uuid>", diag.Message);
        Assert.Equal(4, diag.Location.Line);
        Assert.False(resolved.ContainsKey("Widget"));
    }

    [Fact]
    public void ExplicitGenericIdentityField_EmitsTRULIC2090()
    {
        var entity = Entity("Widget", ["Key"],
            GenericField("Key", "Wrapper", "Uuid", 4), Field("Name", "String", 5));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.GenericIdentityField, diagnostics[0].Code);
    }

    [Fact]
    public void GenericIdentityField_Result_EmitsTRULIC2090()
    {
        // Any type-argument-bearing type that is not Option/List/Map — including
        // a two-arg envelope like Result — is rejected as generic identity.
        var id = new FieldDecl("Id",
            new TypeRef("Result", [TypeRef.Simple("Uuid"), TypeRef.Simple("String")], Loc),
            [], null, null, new SourceLocation(4, 1));
        var module = Module(Entity("Widget", null, id));

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.GenericIdentityField, diagnostics[0].Code);
    }

    [Fact]
    public void BareTypeParameterIdentity_IsAllowed()
    {
        // A bare type parameter (no type arguments) is scalar-like and permitted;
        // only type-argument-bearing types are rejected.
        var entity = new EntityDecl("Widget", ["T"], [],
            [Field("Id", "T", 4), Field("Name", "String", 5)],
            [], null, [], [], [], null, null, Loc);
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out var resolved);

        Assert.Empty(diagnostics);
        Assert.Equal(["Id"], resolved["Widget"]);
    }

    // =========================================================================
    // Multiple entities — each analyzed independently
    // =========================================================================

    [Fact]
    public void MultipleEntities_EachAnalyzedIndependently()
    {
        var order = Entity("Order", null, Field("Id", "Uuid"));
        var product = Entity("Product", null, Field("Name", "String")); // no identity → error
        var module = Module(order, product);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out var resolved);

        Assert.True(resolved.ContainsKey("Order"));
        Assert.False(resolved.ContainsKey("Product"));
        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.EntityNoIdentityField);
    }

    // =========================================================================
    // Convention case-sensitivity
    // =========================================================================

    [Theory]
    [InlineData("ID")]
    [InlineData("id")]
    [InlineData("Identifier")]
    [InlineData("ValidId")]      // substring — does not match convention for entity "Order"
    [InlineData("HybridId")]    // "HybridId" does NOT match "OrderId"
    public void NonConventionalFieldName_ProducesNoIdentityError(string fieldName)
    {
        var entity = Entity("Order", null, Field(fieldName, "Uuid"));
        var module = Module(entity);

        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out _);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.EntityNoIdentityField);
    }

    // =========================================================================
    // Robustness — duplicate field names must not crash the analyzer
    // =========================================================================

    [Fact]
    public void DuplicateFieldNames_ExplicitIdentity_DoesNotCrash()
    {
        // Regression: Analyze used to call decl.Fields.ToDictionary(...) which
        // throws on duplicate keys and terminated semantic analysis. The type
        // checker reports duplicates separately; this pass must not crash.
        var entity = Entity("Customer", ["Email"],
            Field("Email", "Email"),
            Field("Email", "String"),
            Field("Name", "String"));
        var module = Module(entity);

        // Must not throw ArgumentException.
        var diagnostics = EntityIdentityAnalyzer.Analyze(module, out var resolved);

        // Explicit identity should still resolve to the first-declared Email.
        Assert.Equal(["Email"], resolved["Customer"]);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.EntityIdentityFieldNotFound);
    }
}
