using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Unit tests for the EntityIdentityAnalyzer — identity resolution algorithm,
/// happy paths, and all error paths.
/// </summary>
public class EntityIdentityAnalyzerTests
{
    private static IReadOnlyList<Diagnostic> Analyze(
        string source,
        out Dictionary<string, IReadOnlyList<string>> resolved) =>
        EntityIdentityAnalyzer.Analyze(TrulicParser.Parse(source), out resolved);

    // =========================================================================
    // Happy path — conventional "Id"
    // =========================================================================

    [Fact]
    public void ConventionalId_ResolvesToId()
    {
        var diagnostics = Analyze("""
            module Test

            entity Order {
              Id: Uuid
              Status: String
            }
            """, out var resolved);

        Assert.Empty(diagnostics);
        Assert.True(resolved.ContainsKey("Order"));
        Assert.Equal(["Id"], resolved["Order"]);
    }

    [Fact]
    public void ConventionalEntityNameId_ResolvesToEntityNameId()
    {
        var diagnostics = Analyze("""
            module Test

            entity Product {
              ProductId: Uuid
              Name: String
            }
            """, out var resolved);

        Assert.Empty(diagnostics);
        Assert.Equal(["ProductId"], resolved["Product"]);
    }

    [Fact]
    public void ExplicitSingleField_UsedDirectly()
    {
        var diagnostics = Analyze("""
            module Test

            entity Customer(Email) {
              Email: Email
              Name: String
            }
            """, out var resolved);

        Assert.Empty(diagnostics);
        Assert.Equal(["Email"], resolved["Customer"]);
    }

    [Fact]
    public void ExplicitCompositeKey_UsedDirectly()
    {
        var diagnostics = Analyze("""
            module Test

            entity Enrollment(StudentId, CourseId) {
              StudentId: Uuid
              CourseId: Uuid
              Grade: String
            }
            """, out var resolved);

        Assert.Empty(diagnostics);
        Assert.Equal(["StudentId", "CourseId"], resolved["Enrollment"]);
    }

    [Fact]
    public void ExplicitClause_SameAsConvention_IsValid()
    {
        // Explicit clause selecting a conventionally-named field is always allowed.
        var diagnostics = Analyze("""
            module Test

            entity Order(Id) {
              Id: Uuid
              Status: String
            }
            """, out var resolved);

        Assert.Empty(diagnostics);
        Assert.Equal(["Id"], resolved["Order"]);
    }

    [Fact]
    public void GenericEntity_StripTypeParams_UsesBaseName()
    {
        // entity Page<T> — convention uses "Page" not "Page<T>"
        var diagnostics = Analyze("""
            module Test

            entity Page<T> {
              PageId: Uuid
            }
            """, out var resolved);

        Assert.Empty(diagnostics);
        Assert.Equal(["PageId"], resolved["Page"]);
    }

    // =========================================================================
    // Error: ambiguous convention
    // =========================================================================

    [Fact]
    public void AmbiguousConvention_EmitsTRULIC2031()
    {
        var diagnostics = Analyze("""
            module Test

            entity Order {
              Id: Uuid
              OrderId: Uuid
            }
            """, out _);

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
        var diagnostics = Analyze("""
            module Test

            entity Product {
              Name: String
              Price: Decimal
            }
            """, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityNoIdentityField, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(
            "entity 'Product' has no identity field. Identity is matched by exact field name: "
            + "declare 'Id' or 'ProductId', or specify it explicitly with 'entity Product(FieldName)'.",
            diag.Message);
        Assert.Equal(3, diag.Location.Line);
        Assert.Equal(1, diag.Location.Column);
    }

    [Fact]
    public void NoIdentityField_SubstringNearMiss_ListsCandidateAndExplainsRule()
    {
        // entity Enrollment { EnrollmentIdentifier: Uuid } — 'EnrollmentIdentifier'
        // is a substring near-miss for the exact convention 'EnrollmentId'.
        var diagnostics = Analyze("""
            module Test

            entity Enrollment {
              EnrollmentIdentifier: Uuid
              Grade: String
            }
            """, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityNoIdentityField, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(
            "entity 'Enrollment' has no identity field. Identity is matched by exact field name "
            + "('Id' or 'EnrollmentId'). Field 'EnrollmentIdentifier' is a near-miss; declare it "
            + "explicitly with 'entity Enrollment(EnrollmentIdentifier)', or rename it.",
            diag.Message);
        Assert.Equal(3, diag.Location.Line);
        Assert.Equal(1, diag.Location.Column);
    }

    [Fact]
    public void NoIdentityField_TerminalIdSegment_IsNearMiss()
    {
        // 'StudentId' — a token-terminal 'Id' segment that does not match 'EnrollmentId'.
        var diagnostics = Analyze("""
            module Test

            entity Enrollment {
              StudentId: Uuid
              Grade: String
            }
            """, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityNoIdentityField, diag.Code);
        Assert.Equal(
            "entity 'Enrollment' has no identity field. Identity is matched by exact field name "
            + "('Id' or 'EnrollmentId'). Field 'StudentId' is a near-miss; declare it "
            + "explicitly with 'entity Enrollment(StudentId)', or rename it.",
            diag.Message);
    }

    [Fact]
    public void NoIdentityField_AllCapsIdSuffix_IsNearMiss()
    {
        // 'UserID' — a token-terminal all-caps 'ID' segment; exact match is 'UserId'.
        var diagnostics = Analyze("""
            module Test

            entity User {
              UserID: Uuid
              Name: String
            }
            """, out _);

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
        var diagnostics = Analyze("""
            module Test

            entity Widget {
              Valid: Boolean
              Grid: String
              Middle: String
            }
            """, out _);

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
        var diagnostics = Analyze("""
            module Test

            entity Enrollment {
              EnrollmentIdentifier: Uuid
              EnrollmentIdentifier: String
              Grade: String
            }
            """, out _);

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
        var diagnostics = Analyze("""
            module Test

            entity Enrollment {
              EnrollmentIdentifier: Uuid
              EnrollmentKey: Uuid
              Grade: String
            }
            """, out _);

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
        var diagnostics = Analyze("""
            module Test

            entity Page<T> {
              Content: String
            }
            """, out _);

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
        var diagnostics = Analyze("""
            module Test

            entity Page<T> {
              PageIdentifier: Uuid
            }
            """, out _);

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
        var diagnostics = Analyze("""
            module Test

            entity Customer(UserId) {
              Email: Email
              Name: String
            }
            """, out _);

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
        var diagnostics = Analyze("""
            module Test

            entity Enrollment(StudentId, CourseId) {
              StudentId: Uuid
            }
            """, out _);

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
        var diagnostics = Analyze("""
            module Test

            entity Order {
              Id: Option<Uuid>
            }
            """, out _);

        Assert.Single(diagnostics);
        var diag = diagnostics[0];
        Assert.Equal(DiagnosticCodes.EntityOptionalIdentityField, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Order", diag.Message);
        Assert.Contains("Id", diag.Message);
        Assert.Equal(4, diag.Location.Line);
    }

    [Fact]
    public void ExplicitOptionalIdentityField_EmitsTRULIC2034()
    {
        var diagnostics = Analyze("""
            module Test

            entity Customer(Email) {
              Email: Option<Email>
            }
            """, out _);

        Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.EntityOptionalIdentityField, diagnostics[0].Code);
        Assert.Equal(4, diagnostics[0].Location.Line);
    }

    // =========================================================================
    // Error: collection identity field
    // =========================================================================

    [Fact]
    public void CollectionIdentityField_List_EmitsTRULIC2035()
    {
        var diagnostics = Analyze("""
            module Test

            entity Order {
              Id: List<Uuid>
            }
            """, out _);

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
        var diagnostics = Analyze("""
            module Test

            entity Order {
              Id: Map<String, Uuid>
            }
            """, out _);

        Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.EntityCollectionIdentityField, diagnostics[0].Code);
    }

    // =========================================================================
    // #399 case 3 — a generic (type-argument-bearing) type cannot be identity
    // =========================================================================

    [Fact]
    public void GenericIdentityField_Wrapper_EmitsTRULIC2090()
    {
        // `Id: Wrapper<Uuid>` — a user generic envelope as identity.
        var diagnostics = Analyze("""
            module Test

            entity Widget {
              Id: Wrapper<Uuid>
            }
            """, out var resolved);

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
        var diagnostics = Analyze("""
            module Test

            entity Widget(Key) {
              Key: Wrapper<Uuid>
              Name: String
            }
            """, out _);

        Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.GenericIdentityField, diagnostics[0].Code);
    }

    [Fact]
    public void GenericIdentityField_Result_EmitsTRULIC2090()
    {
        // Any type-argument-bearing type that is not Option/List/Map — including
        // a two-arg envelope like Result — is rejected as generic identity.
        var diagnostics = Analyze("""
            module Test

            entity Widget {
              Id: Result<Uuid, String>
            }
            """, out _);

        Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.GenericIdentityField, diagnostics[0].Code);
    }

    [Fact]
    public void BareTypeParameterIdentity_IsAllowed()
    {
        // A bare type parameter (no type arguments) is scalar-like and permitted;
        // only type-argument-bearing types are rejected.
        var diagnostics = Analyze("""
            module Test

            entity Widget<T> {
              Id: T
              Name: String
            }
            """, out var resolved);

        Assert.Empty(diagnostics);
        Assert.Equal(["Id"], resolved["Widget"]);
    }

    // =========================================================================
    // Multiple entities — each analyzed independently
    // =========================================================================

    [Fact]
    public void MultipleEntities_EachAnalyzedIndependently()
    {
        var diagnostics = Analyze("""
            module Test

            entity Order {
              Id: Uuid
            }

            entity Product {
              Name: String
            }
            """, out var resolved);

        Assert.True(resolved.ContainsKey("Order"));
        Assert.False(resolved.ContainsKey("Product"));
        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.EntityNoIdentityField);
    }

    // =========================================================================
    // Convention case-sensitivity
    // =========================================================================

    [Theory]
    [InlineData("ID")]
    [InlineData("OrderID")]
    [InlineData("Identifier")]
    [InlineData("ValidId")]      // substring — does not match convention for entity "Order"
    [InlineData("HybridId")]     // "HybridId" does NOT match "OrderId"
    public void NonConventionalFieldName_ProducesNoIdentityError(string fieldName)
    {
        var diagnostics = Analyze($$"""
            module Test

            entity Order {
              {{fieldName}}: Uuid
            }
            """, out _);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.EntityNoIdentityField);
    }

    // =========================================================================
    // Robustness — duplicate field names must not crash the analyzer
    // =========================================================================

    [Fact]
    public void DuplicateFieldNames_ExplicitIdentity_DoesNotCrash()
    {
        // decl.Fields.ToDictionary(...) throws on duplicate keys and would
        // terminate semantic analysis. The type
        // checker reports duplicates separately; this pass must not crash.
        var diagnostics = Analyze("""
            module Test

            entity Customer(Email) {
              Email: Email
              Email: String
              Name: String
            }
            """, out var resolved);

        // Explicit identity should still resolve to the first-declared Email.
        Assert.Equal(["Email"], resolved["Customer"]);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.EntityIdentityFieldNotFound);
    }
}
