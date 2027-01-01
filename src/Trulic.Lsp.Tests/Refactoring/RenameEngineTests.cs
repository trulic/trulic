using System.Text.RegularExpressions;
using Trulic.Lsp.Refactoring;
using Trulic.Compiler.Hir;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// Tests for the Rename engine: prepareRename refusal vocabulary, workspace
/// edit generation across modules, conflict detection, and name validation.
/// Refusals never produce partial edits.
/// </summary>
public class RenameEngineTests
{
    private const string LibModule = """
        module Rn.Lib

        type Money: Decimal

        shape Item {
          Price: Money
          Count: Integer
        }

        pure Discount(amount: Money, rate: Decimal): Money
        {
          return amount * rate
        }
        """;

    private const string AppModule = """
        module Rn.App

        import Rn.Lib { Money, Discount }

        shape Cart {
          Total: Money
        }

        pure Checkout(cart: Cart): Money
        {
          return Discount(cart.Total, 0.1)
        }
        """;

    private const string StatesModule = """
        module Rn.States

        union Status {
          Draft
          Active
        }

        pure IsOpen(status: Status): Boolean
        {
          match status {
            Draft => return true
            Active => return false
          }
        }
        """;

    private const string SpecsModule = """
        module Rn.Specs

        pure Double(x: Integer): Integer
          fulfills("SPEC-001")
        {
          return x * 2
        }
        """;

    private static TrulicWorkspace CreateWorkspace()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///lib.trulic", LibModule, version: 3);
        workspace.OpenDocument("file:///app.trulic", AppModule, version: 5);
        workspace.OpenDocument("file:///states.trulic", StatesModule);
        workspace.OpenDocument("file:///specs.trulic", SpecsModule);
        return workspace;
    }

    // -------------------------------------------------------------------------
    // PrepareRename: happy path
    // -------------------------------------------------------------------------

    [Fact]
    public void PrepareRename_OnTypeDefinition_ReturnsRangeAndPlaceholder()
    {
        var workspace = CreateWorkspace();

        // "Money" definition at lib.trulic line 3, col 6
        var outcome = RenameEngine.PrepareRename(workspace, "file:///lib.trulic", 3, 8);

        Assert.NotNull(outcome.Range);
        Assert.Null(outcome.Refusal);
        Assert.Equal(3, outcome.Range.Line);
        Assert.Equal(6, outcome.Range.Column);
        Assert.Equal(5, outcome.Range.Length);
        Assert.Equal("Money", outcome.Range.Placeholder);
    }

    [Fact]
    public void PrepareRename_OnReference_ReturnsReferenceSpan()
    {
        var workspace = CreateWorkspace();

        // "Money" reference in app.trulic line 6 ("  Total: Money"), col 10
        var outcome = RenameEngine.PrepareRename(workspace, "file:///app.trulic", 6, 11);

        Assert.NotNull(outcome.Range);
        Assert.Equal(6, outcome.Range.Line);
        Assert.Equal(10, outcome.Range.Column);
        Assert.Equal("Money", outcome.Range.Placeholder);
    }

    // -------------------------------------------------------------------------
    // PrepareRename: refusal vocabulary
    // -------------------------------------------------------------------------

    [Fact]
    public void PrepareRename_OnBuiltInType_RefusedWithCodeAndName()
    {
        var workspace = CreateWorkspace();

        // "Decimal" in "type Money: Decimal" (line 3, col 13)
        var outcome = RenameEngine.PrepareRename(workspace, "file:///lib.trulic", 3, 14);

        Assert.Null(outcome.Range);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameBuiltInSymbol, outcome.Refusal.Code);
        Assert.Contains("Decimal", outcome.Refusal.Message);
    }

    [Fact]
    public void PrepareRename_OnFulfillsId_RefusedAsInformational()
    {
        var workspace = CreateWorkspace();

        // "SPEC-001" string on line 4 of specs.trulic
        var outcome = RenameEngine.PrepareRename(workspace, "file:///specs.trulic", 4, 14);

        Assert.Null(outcome.Range);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameInformationalSymbol, outcome.Refusal.Code);
        Assert.Contains("SPEC-001", outcome.Refusal.Message);
    }

    [Fact]
    public void PrepareRename_SymbolDefinedOutsideWorkspaceRoot_Refused()
    {
        // Set up a real workspace root with one file inside it; the provider
        // module lives outside the root and must be read-only.
        var root = Path.Combine(Path.GetTempPath(), "trulic-rename-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var insidePath = Path.Combine(root, "App.trulic");
            File.WriteAllText(insidePath, AppModule);

            var outsidePath = Path.Combine(Path.GetTempPath(), "trulic-outside-" + Guid.NewGuid().ToString("N") + ".trulic");
            File.WriteAllText(outsidePath, LibModule);

            try
            {
                var workspace = new TrulicWorkspace();
                workspace.InitializeRoot(root);
                workspace.LoadDiskDocument(TrulicWorkspace.PathToUri(outsidePath), LibModule);

                var insideUri = TrulicWorkspace.PathToUri(insidePath);

                // Cursor on the "Money" reference inside the root file (line 6, col 10):
                // the symbol's *definition* lives outside the root -> refuse
                var outcome = RenameEngine.PrepareRename(workspace, insideUri, 6, 11);

                Assert.Null(outcome.Range);
                Assert.NotNull(outcome.Refusal);
                Assert.Equal(DiagnosticCodes.RenameOutsideWorkspace, outcome.Refusal.Code);
                Assert.Contains("Money", outcome.Refusal.Message);
            }
            finally
            {
                File.Delete(outsidePath);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PrepareRename_OnKeyword_ReturnsNullWithoutRefusal()
    {
        var workspace = CreateWorkspace();

        // "type" keyword: not a symbol at all — null result, no refusal diagnostic
        var outcome = RenameEngine.PrepareRename(workspace, "file:///lib.trulic", 3, 2);

        Assert.Null(outcome.Range);
        Assert.Null(outcome.Refusal);
    }

    // -------------------------------------------------------------------------
    // Rename: workspace edits
    // -------------------------------------------------------------------------

    [Fact]
    public void Rename_Type_RewritesDefinitionAndAllReferencesAcrossModules()
    {
        var workspace = CreateWorkspace();

        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 3, 8, "Cash");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // Lib: definition + Item.Price field type + Discount param + return = 4
        // App: import entry + Cart.Total field type + Checkout return = 3
        Assert.Equal(7, outcome.Edits.Count);
        Assert.All(outcome.Edits, e => Assert.Equal("Cash", e.NewText));
        Assert.All(outcome.Edits, e => Assert.Equal(5, e.Length)); // "Money".Length

        Assert.Equal(4, outcome.Edits.Count(e => e.Uri == "file:///lib.trulic"));
        Assert.Equal(3, outcome.Edits.Count(e => e.Uri == "file:///app.trulic"));

        // The definition edit
        Assert.Contains(outcome.Edits, e =>
            e.Uri == "file:///lib.trulic" && e.Line == 3 && e.Column == 6);
    }

    [Fact]
    public void Rename_Function_RewritesCallAndImport()
    {
        var workspace = CreateWorkspace();

        // "Discount" definition at lib line 10, col 6
        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 10, 8, "ApplyRate");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // Definition + import entry + call site = 3
        Assert.Equal(3, outcome.Edits.Count);
        Assert.Contains(outcome.Edits, e => e.Uri == "file:///app.trulic" && e.Line == 3);  // import
        Assert.Contains(outcome.Edits, e => e.Uri == "file:///app.trulic" && e.Line == 11); // call
    }

    [Fact]
    public void RenameReachesAFieldOfAStructuralFoldResult()
    {
        const string uri = "file:///depth.trulic";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, """
            module Test
            union Tree { Leaf, More(Child: Tree) }
            shape Depth { Height: Integer }
            pure Deep(node: Tree): Depth {
              return fold node {
                Leaf => Depth { Height: 1 }
                More(sub) => Depth { Height: sub.Height + 1 }
              }
              verify "each" { (More(Leaf)) == Depth { Height: 2 } }
            }
            """);
        var outcome = RenameEngine.Rename(workspace, uri, 3, 16, "Amount");
        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.Equal([3, 6, 7, 7, 9], outcome.Edits.Select(edit => edit.Line).Order());
    }

    [Fact]
    public void Rename_Field_RewritesMemberAccess()
    {
        var workspace = CreateWorkspace();

        // "Total" field definition in app.trulic line 6, col 3
        var outcome = RenameEngine.Rename(workspace, "file:///app.trulic", 6, 4, "GrandTotal");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // Definition + cart.Total member access = 2
        Assert.Equal(2, outcome.Edits.Count);
        Assert.Contains(outcome.Edits, e => e.Line == 11 && e.Column == 24); // cart.Total
    }

    [Fact]
    public void Rename_Field_RewritesAClausesOnlyTransitionsWith()
    {
        // #744 Q5: a shape that decorates its union's graph writes clauses
        // under a transition's name; a field its `with` sets is renamed there,
        // as on an arrow.
        const string source = """
            module Decorated

            error OrderError {
              WrongAmount
            }

            union OrderStatus {
              Draft
              Paid

              transitions {
                Pay: Draft => Paid
              }
            }

            shape Order {
              Status: OrderStatus
              Total: Integer
              PaidAmount: Integer

              transitions on Status {
                Pay(amount: Integer)
                  check amount == Total rejects OrderError.WrongAmount
                  with { PaidAmount: amount }
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///decorated.trulic", source);

        // "PaidAmount" field definition at line 19
        var outcome = RenameEngine.Rename(workspace, "file:///decorated.trulic", 19, 4, "Received");

        Assert.Null(outcome.Refusal);
        Assert.Equal([19, 24], outcome.Edits!.Select(e => e.Line).Order());
    }

    [Fact]
    public void Rename_Variant_RewritesPatterns()
    {
        var workspace = CreateWorkspace();

        // "Draft" variant definition in states.trulic line 4, col 3
        var outcome = RenameEngine.Rename(workspace, "file:///states.trulic", 4, 4, "Pending");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // Definition + match pattern = 2
        Assert.Equal(2, outcome.Edits.Count);
        Assert.Contains(outcome.Edits, e => e.Line == 11); // match pattern
    }

    [Fact]
    public void Rename_Local_RewritesOnlyWithinFunction()
    {
        var workspace = CreateWorkspace();

        // "amount" parameter of Discount (lib line 10, col 15)
        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 10, 16, "value");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // Param definition + body reference = 2, all in lib
        Assert.Equal(2, outcome.Edits.Count);
        Assert.All(outcome.Edits, e => Assert.Equal("file:///lib.trulic", e.Uri));
    }

    [Fact]
    public void Rename_FindsTheElementAndTypeInASetLiteral()
    {
        const string uri = "file:///grants.trulic";
        const string source = """
            module Rn.Permissions
            type Code: String
            pure One(code: Code): Set<Code> {
              return Set<Code> { code }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);
        var value = RenameEngine.Rename(workspace, uri, 3, 11, "scope");
        Assert.Null(value.Refusal);
        Assert.Equal(new[] { 3, 4 }, value.Edits!.Select(e => e.Line).Order());
        var type = RenameEngine.Rename(workspace, uri, 2, 7, "Scope");
        Assert.Null(type.Refusal);
        Assert.Equal(new[] { 2, 3, 3, 4 }, type.Edits!.Select(e => e.Line).Order());
    }

    [Fact]
    public void Rename_FunctionParameter_RewritesSameNamedForallBinding()
    {
        const string uri = "file:///claim-rename.trulic";
        const string source = """
            module Rn.Claim
            pure Use(amount: Integer): Integer
            {
              return amount

              verify "scope" forall (amount) { (amount) == amount }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var outcome = RenameEngine.Rename(workspace, uri, 2, 11, "value");

        Assert.Null(outcome.Refusal);
        Assert.Equal(5, outcome.Edits!.Count);
        Assert.Contains(outcome.Edits, edit => edit.Line == 6 && edit.Column == 26);
    }

    [Fact]
    public void Rename_FunctionParameter_ToExistingForallBinding_IsRefused()
    {
        const string uri = "file:///claim-capture.trulic";
        const string source = """
            module Rn.ClaimCapture
            pure Use(amount: Integer): Integer
            {
              return amount

              verify "scope" forall (amount, n: Integer) { (amount) >= n }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var outcome = RenameEngine.Rename(workspace, uri, 2, 11, "n");

        Assert.Null(outcome.Edits);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal!.Code);
        Assert.Contains("'n' is already bound", outcome.Refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rename_FromForallBinding_ToExistingForallBinding_IsRefused()
    {
        const string uri = "file:///claim-capture-binding.trulic";
        const string source = """
            module Rn.ClaimCaptureBinding
            pure Use(amount: Integer): Integer
            {
              return amount

              verify "scope" forall (amount, n: Integer) { (amount) >= n }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var outcome = RenameEngine.Rename(workspace, uri, 6, 26, "n");

        Assert.Null(outcome.Edits);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal!.Code);
    }

    [Fact]
    public void Rename_FunctionParameter_ToNameBoundOnlyByAnotherClaim_IsApplied()
    {
        const string uri = "file:///claim-unrelated.trulic";
        const string source = """
            module Rn.ClaimUnrelated
            pure Use(amount: Integer): Integer
            {
              return amount

              verify "scope" forall (amount) { (amount) == amount }
              verify "other" forall (n: Integer) { (n) >= n }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var outcome = RenameEngine.Rename(workspace, uri, 2, 11, "n");

        Assert.Null(outcome.Refusal);
        Assert.NotEmpty(outcome.Edits!);
        Assert.DoesNotContain(outcome.Edits!, edit => edit.Line == 7);
        Assert.Contains(outcome.Edits!, edit => edit.Line == 6 && edit.Column == 26);
    }

    [Fact]
    public void Rename_FunctionParameter_ToUntypedBindingInAnotherClaim_IsRefused()
    {
        const string uri = "file:///claim-untyped-capture.trulic";
        const string source = """
            module Rn.ClaimUntypedCapture
            pure Use(amount: Integer): Boolean
            {
              return amount > 0

              verify "scope" forall (amount) { (amount: amount) == true }
              verify "other" forall (n) { (amount: 0) == n }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var outcome = RenameEngine.Rename(workspace, uri, 2, 11, "n");

        Assert.Null(outcome.Edits);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal!.Code);
        Assert.Contains("'n' is already bound", outcome.Refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rename_FunctionParameter_RewritesTheWholeDecomposedForallBinding()
    {
        const string uri = "file:///claim-nfd.trulic";
        const string source = "module Rn.ClaimNfd\n"
            + "pure Use(cafe\u0301: Integer): Integer {\n"
            + "  return cafe\u0301;\n\n"
            + "  verify \"scope\" forall (cafe\u0301) { (cafe\u0301) == cafe\u0301 }\n"
            + "}";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var outcome = RenameEngine.Rename(workspace, uri, 2, 11, "value");

        Assert.Null(outcome.Refusal);
        var binding = Assert.Single(outcome.Edits!, edit => edit.Line == 5 && edit.Column == 26);
        Assert.Equal("cafe\u0301".Length, binding.Length);
    }

    [Fact]
    public void Rename_EditsCarryDocumentVersions()
    {
        var workspace = CreateWorkspace();

        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 3, 8, "Cash");

        Assert.NotNull(outcome.Edits);
        // lib was opened with version 3, app with version 5
        Assert.Equal(3, outcome.DocumentVersions["file:///lib.trulic"]);
        Assert.Equal(5, outcome.DocumentVersions["file:///app.trulic"]);
    }

    // -------------------------------------------------------------------------
    // Rename: conflict detection — refuse, never partial-apply
    // -------------------------------------------------------------------------

    [Fact]
    public void Rename_ToExistingTypeNameInSameModule_RefusedWithConflictLocation()
    {
        var workspace = CreateWorkspace();

        // Rename Money -> Item: Item already exists in Rn.Lib (line 5)
        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 3, 8, "Item");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal.Code);
        Assert.Contains("Item", outcome.Refusal.Message);
        // The message points at the conflicting declaration's location
        Assert.Contains("5", outcome.Refusal.Message);
    }

    [Fact]
    public void Rename_ToNameConflictingInImportingModule_Refused()
    {
        var workspace = CreateWorkspace();

        // Rename Rn.Lib's Money -> Cart: Cart exists in Rn.App, which imports Money
        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 3, 8, "Cart");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal.Code);
        Assert.Contains("Cart", outcome.Refusal.Message);
    }

    [Fact]
    public void Rename_ToBuiltInTypeName_Refused()
    {
        var workspace = CreateWorkspace();

        // Renaming Money -> String would shadow the built-in
        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 3, 8, "String");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal.Code);
        Assert.Contains("String", outcome.Refusal.Message);
    }

    [Fact]
    public void Rename_FieldToExistingFieldName_Refused()
    {
        var workspace = CreateWorkspace();

        // Item.Price -> Count: Count already exists on Item
        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 6, 4, "Count");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal.Code);
        Assert.Contains("Count", outcome.Refusal.Message);
    }

    [Fact]
    public void Rename_VariantToExistingVariantName_Refused()
    {
        var workspace = CreateWorkspace();

        // Status.Draft -> Active: Active already exists on Status
        var outcome = RenameEngine.Rename(workspace, "file:///states.trulic", 4, 4, "Active");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal.Code);
    }

    // -------------------------------------------------------------------------
    // Rename: name validation
    // -------------------------------------------------------------------------

    [Fact]
    public void Rename_TypeToLowercaseName_RefusedAsInvalid()
    {
        var workspace = CreateWorkspace();

        // Types must start uppercase in Trulic
        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 3, 8, "cash");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameInvalidName, outcome.Refusal.Code);
    }

    [Fact]
    public void Rename_LocalToUppercaseName_RefusedAsInvalid()
    {
        var workspace = CreateWorkspace();

        // Locals must start lowercase
        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 10, 16, "Value");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameInvalidName, outcome.Refusal.Code);
    }

    [Fact]
    public void Rename_ToNameWithInvalidCharacters_Refused()
    {
        var workspace = CreateWorkspace();

        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 3, 8, "My Money");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameInvalidName, outcome.Refusal.Code);
    }

    [Fact]
    public void Rename_ToSameName_ProducesNoEdits()
    {
        var workspace = CreateWorkspace();

        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 3, 8, "Money");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.Empty(outcome.Edits);
    }

    // -------------------------------------------------------------------------
    // Rename: refusal targets carried over from prepareRename
    // -------------------------------------------------------------------------

    [Fact]
    public void Rename_OnBuiltIn_RefusedNotPartiallyApplied()
    {
        var workspace = CreateWorkspace();

        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 3, 14, "MyDecimal");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameBuiltInSymbol, outcome.Refusal.Code);
    }

    [Fact]
    public void Rename_OnFulfillsId_Refused()
    {
        var workspace = CreateWorkspace();

        var outcome = RenameEngine.Rename(workspace, "file:///specs.trulic", 4, 14, "SPEC-002");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameInformationalSymbol, outcome.Refusal.Code);
    }

    [Fact]
    public void Rename_OnNonSymbol_ReturnsNoEditsAndNoRefusal()
    {
        var workspace = CreateWorkspace();

        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 2, 1, "Anything");

        Assert.Null(outcome.Edits);
        Assert.Null(outcome.Refusal);
    }

    // -------------------------------------------------------------------------
    // Refusal: ambiguous symbols (more than one declaration per key)
    // -------------------------------------------------------------------------

    private const string DuplicatesModule = """
        module Rn.Dups

        shape Item {
          Price: Decimal
        }

        shape Item {
          Count: Integer
        }

        pure Describe(item: Item): Decimal
        {
          return item.Price
        }
        """;

    private const string FactsModule = """
        module Rn.Facts

        union OrderEvent {
          Submitted(Amount: Decimal)
          Captured(Amount: Decimal)
        }

        shape Dashboard {
          Total: Decimal
          transitions {
            init { Total: 0.00 }
            OrderEvent {
              Submitted evt: _ => with { Total: Total + evt.Amount }
              Captured evt: _ => with { Total: Total + evt.Amount }
            }
          }
        }
        """;

    /// <summary>A fact group is headed by its union's name (#744), so
    /// renaming the union rewrites the head.</summary>
    [Fact]
    public void Rename_UnionOfAFactGroup_RewritesTheGroupsHead()
    {
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///facts.trulic", FactsModule);

        var outcome = RenameEngine.Rename(workspace, "file:///facts.trulic", 3, 8, "PaymentEvent");

        Assert.NotNull(outcome.Edits);
        Assert.Equal([(3, 7), (12, 5)], outcome.Edits.Select(e => (e.Line, e.Column)).Order());
    }

    /// <summary>A group's error union is the one its facts' checks name, so
    /// renaming it rewrites each check once, and nothing at the head.</summary>
    [Fact]
    public void Rename_ErrorUnionAFactRejectsWith_RewritesEachCheckOnce()
    {
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///facts.trulic", FactsModule
            .Replace("union OrderEvent {", "error LedgerError {\n  Negative\n}\n\nunion OrderEvent {", StringComparison.Ordinal)
            .Replace(
                "Submitted evt: _ => with { Total: Total + evt.Amount }",
                "Submitted evt: _ => with { Total: Total + evt.Amount }\n        check evt.Amount > 0.00 rejects LedgerError.Negative",
                StringComparison.Ordinal));

        var outcome = RenameEngine.Rename(workspace, "file:///facts.trulic", 3, 8, "BookError");

        Assert.NotNull(outcome.Edits);
        Assert.Equal([(3, 7), (18, 41)], outcome.Edits.Select(e => (e.Line, e.Column)).Order());
    }

    [Fact]
    public void Rename_TypeWithDuplicateDeclarations_RefusedNotPartiallyApplied()
    {
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///dups.trulic", DuplicatesModule);

        // "Item" on the first duplicate declaration (line 3, cols 7-10)
        var outcome = RenameEngine.Rename(workspace, "file:///dups.trulic", 3, 8, "Product");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameAmbiguousSymbol, outcome.Refusal.Code);
        Assert.Contains("Item", outcome.Refusal.Message);
        Assert.Equal("file:///dups.trulic", outcome.Refusal.Uri);
        Assert.Equal(3, outcome.Refusal.Line);
        Assert.Equal(7, outcome.Refusal.Column);
    }

    [Fact]
    public void Rename_FromReferenceToDuplicateDeclaredType_Refused()
    {
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///dups.trulic", DuplicatesModule);

        // "Item" reference in Describe's parameter type (line 11, cols 21-24)
        var outcome = RenameEngine.Rename(workspace, "file:///dups.trulic", 11, 21, "Product");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameAmbiguousSymbol, outcome.Refusal.Code);
        Assert.Contains("Item", outcome.Refusal.Message);
    }

    [Fact]
    public void PrepareRename_TypeWithDuplicateDeclarations_Refused()
    {
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///dups.trulic", DuplicatesModule);

        var outcome = RenameEngine.PrepareRename(workspace, "file:///dups.trulic", 3, 8);

        Assert.Null(outcome.Range);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameAmbiguousSymbol, outcome.Refusal.Code);
        Assert.Contains("Item", outcome.Refusal.Message);
    }

    [Fact]
    public void Rename_LocalBoundInMultipleFacts_Refused()
    {
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///facts.trulic", FactsModule);

        // "evt" binding in the first fact (line 13, cols 17-19): both facts
        // bind the same name, so the keys collide and rename must refuse rather
        // than rewrite one fact's binding with the other's references (#744:
        // re-expressed from the retired projection handlers, D5)
        var outcome = RenameEngine.Rename(workspace, "file:///facts.trulic", 13, 17, "ev");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameAmbiguousSymbol, outcome.Refusal.Code);
        Assert.Contains("evt", outcome.Refusal.Message);
    }

    // A record seed (`init { ... }`, #744) names the record's own fields and
    // reads values like any construction: a rename of a field, a variant or a
    // function it uses must rewrite the seed too (Codex P2 on #1269).
    private const string SeedModule = """
        module Rn.Seed

        union Phase {
          Open
          Shut
        }

        union Tick {
          Bumped(By: Integer)
        }

        pure Start(): Integer
        {
          return 0
        }

        shape Meter {
          Status: Phase
          Count: Integer

          transitions on Status {
            init { Status: Phase.Open, Count: Start() }
            Close: Open => Shut
            Tick {
              Bumped t: _ => unchanged with { Count: Count + t.By }
            }
          }
        }
        """;

    [Theory]
    [InlineData(19, 4, "Ticks", "    init { Status: Phase.Open, Ticks: Start() }")]
    [InlineData(18, 4, "State", "    init { State: Phase.Open, Count: Start() }")]
    [InlineData(4, 4, "Opened", "    init { Status: Phase.Opened, Count: Start() }")]
    [InlineData(12, 7, "Origin", "    init { Status: Phase.Open, Count: Origin() }")]
    public void Rename_RewritesARecordSeed(int line, int column, string newName, string seed)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///seed.trulic", SeedModule);

        var outcome = RenameEngine.Rename(workspace, "file:///seed.trulic", line, column, newName);

        Assert.Null(outcome.Refusal);
        var rewritten = ApplyRename(SeedModule, outcome.Edits!, "file:///seed.trulic").Split('\n');
        Assert.Equal(seed, rewritten[21]);
    }

    // A row of facts that names its starting state (#744) names a variant of
    // the block's union: renaming the variant rewrites the row.
    private const string FromRowModule = """
        module Rn.From

        union Ev {
          Refund
        }

        union OrderStatus {
          Draft
          Paid
          Refunded

          transitions {
            init Draft
            Pay: Draft => Paid
            Ev {
              Refund {
                Paid => Refunded
                _ => unchanged
              }
            }
            verify "refund" {
              [Ev.Refund] from Paid == Refunded
              [Ev.Refund] from OrderStatus.Paid == Refunded
            }
          }
        }
        """;

    [Fact]
    public void Rename_Variant_RewritesTheStateARowOfFactsStartsFrom()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///from.trulic", FromRowModule);

        // "Paid" variant definition (line 9, col 3)
        var outcome = RenameEngine.Rename(workspace, "file:///from.trulic", 9, 4, "Settled");

        Assert.Null(outcome.Refusal);
        var rewritten = ApplyRename(FromRowModule, outcome.Edits!, "file:///from.trulic").Split('\n');
        Assert.Equal("      [Ev.Refund] from Settled == Refunded", rewritten[21]);
        Assert.Equal("      [Ev.Refund] from OrderStatus.Settled == Refunded", rewritten[22]);
    }

    // -------------------------------------------------------------------------
    // Rename: entity identity-field sync (#386)
    //
    // Renaming an entity carries its conventional identity field {Name}Id along,
    // so equality/hashing semantics don't break invisibly on a routine refactor.
    // -------------------------------------------------------------------------

    private const string EntityModule = """
        module Rn.Ent

        entity Product {
          ProductId: Uuid
          Name: String
        }

        pure IdOf(p: Product): Uuid
        {
          return p.ProductId
        }
        """;

    [Fact]
    public void Rename_Entity_AlsoRenamesConventionalIdentityField()
    {
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///ent.trulic", EntityModule);

        // "Product" entity definition at line 3, col 8
        var outcome = RenameEngine.Rename(workspace, "file:///ent.trulic", 3, 8, "Item");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // Entity name: definition (line 3) + parameter type (line 8) = 2 -> "Item"
        // Identity field: definition (line 4) + member access p.ProductId (line 10) = 2 -> "ItemId"
        Assert.Equal(4, outcome.Edits.Count);
        Assert.Equal(2, outcome.Edits.Count(e => e.NewText == "Item" && e.Length == "Product".Length));
        Assert.Equal(2, outcome.Edits.Count(e => e.NewText == "ItemId" && e.Length == "ProductId".Length));

        // The identity-field definition edit is present at line 4
        Assert.Contains(outcome.Edits, e => e.NewText == "ItemId" && e.Line == 4);
        // The member-access reference edit is present at line 10
        Assert.Contains(outcome.Edits, e => e.NewText == "ItemId" && e.Line == 10);
    }

    [Fact]
    public void Rename_Entity_AlsoRenamesIdentityFieldReadInChecks()
    {
        // A bare read of the identity field inside the entity's own check is
        // recorded by the graph as a field-as-local, not a field reference. The
        // sync must still carry it, or the check keeps a dangling `ProductId`.
        const string withCheck = """
            module Rn.Chk

            error BadId {
              Negative
            }

            entity Product {
              ProductId: Integer
              check ProductId > 0 rejects BadId.Negative
            }
            """;
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///chk.trulic", withCheck);

        // "Product" entity definition at line 7, col 8
        var outcome = RenameEngine.Rename(workspace, "file:///chk.trulic", 7, 8, "Item");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // Entity name -> "Item" once (the definition); identity field -> "ItemId"
        // twice: the field declaration (line 8) and the check read (line 9).
        Assert.Equal(1, outcome.Edits.Count(e => e.NewText == "Item"));
        Assert.Equal(2, outcome.Edits.Count(e => e.NewText == "ItemId"));
        Assert.Contains(outcome.Edits, e => e.NewText == "ItemId" && e.Line == 8);
        Assert.Contains(outcome.Edits, e => e.NewText == "ItemId" && e.Line == 9);
    }

    [Fact]
    public void Rename_Entity_RefusedWhenIdentityFieldShadowedByNestedBinding()
    {
        // The check reads ProductId (a field-as-local) AND binds a lambda param of
        // the same name. The graph conflates both under one local key, so the
        // field reads can't be renamed unambiguously — refuse rather than leave the
        // outer `ProductId` read dangling against an `ItemId` declaration.
        const string shadow = """
            module Rn.Shadow

            error BadId {
              Negative
            }

            entity Product {
              ProductId: Integer
              Items: List<Integer>
              check ProductId > 0 && Items.any(ProductId => ProductId > 0) rejects BadId.Negative
            }
            """;
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///shadow.trulic", shadow);

        // "Product" entity definition at line 7, col 8
        var outcome = RenameEngine.Rename(workspace, "file:///shadow.trulic", 7, 8, "Item");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal.Code);
        Assert.Contains("ProductId", outcome.Refusal.Message);
        Assert.Equal("file:///shadow.trulic", outcome.Refusal.Uri);
        Assert.Equal(7, outcome.Refusal.Line);
    }

    [Fact]
    public void Rename_Entity_RefusedWhenIdentityFieldShadowedByTransitionParam()
    {
        // A transition parameter named like the identity field shadows it, but the
        // graph records the param as a read WITHOUT a definition — so a
        // definition-based shadow check misses it. The refusal must be AST-based.
        const string txShadow = """
            module Rn.TxShadow

            union Phase {
              Draft
              Active
            }

            error TxErr {
              Bad
            }

            entity Product {
              ProductId: Uuid
              Phase: Phase
              transitions on Phase {
                Approve(ProductId: Uuid) {
                  Draft => Active
                    check ProductId > 0 rejects TxErr.Bad
                }
              }
            }
            """;
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///txshadow.trulic", txShadow);

        // "Product" entity definition at line 12, col 8
        var outcome = RenameEngine.Rename(workspace, "file:///txshadow.trulic", 12, 8, "Item");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal.Code);
        Assert.Contains("ProductId", outcome.Refusal.Message);
        Assert.Equal("file:///txshadow.trulic", outcome.Refusal.Uri);
        Assert.Equal(12, outcome.Refusal.Line);
    }

    /// <summary>
    /// A PascalCase name in a pattern is a case and binds nothing (#1241,
    /// D16), so <c>Done(ProductId)</c> does not shadow the identity field and
    /// the rename goes through, leaving the pattern as written. A binder
    /// starts lowercase, so no binder can be spelled like the field.
    /// </summary>
    [Fact]
    public void Rename_Entity_NotRefused_ByAPascalCaseNameInAMatchPattern()
    {
        const string matchShadow = """
            module Rn.MatchShadow

            union Outcome {
              Pending
              Done(Payload: Uuid)
            }

            error MErr {
              Bad
            }

            entity Product {
              ProductId: Uuid
              Phase: Outcome
              check (match Phase { Pending => true, Done(ProductId) => true }) rejects MErr.Bad
            }
            """;
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///matchshadow.trulic", matchShadow);

        // "Product" entity definition at line 12, col 8
        var outcome = RenameEngine.Rename(workspace, "file:///matchshadow.trulic", 12, 8, "Item");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.Contains(outcome.Edits, e => e.NewText == "ItemId");
        Assert.DoesNotContain(outcome.Edits, e => e.Line == 14);
    }

    // The binder owns which names a pattern binds (HirReader.After.BindersUnder):
    // under a union-qualified arm head and in a named-record sub-pattern a
    // PascalCase name is a case as surely as in `Done(ProductId)` (D16).
    [Theory]
    [InlineData("(match Phase { Outcome.Pending => true, Outcome.Done(ProductId) => true })")]
    [InlineData("(match Phase { Pending => true, Done { Payload: ProductId } => true })")]
    public void Rename_Entity_NotRefused_ByAPascalCaseNameInAnyPattern(string condition)
    {
        var source = $$"""
            module Rn.PatternShadow

            union Outcome {
              Pending
              Done(Payload: Uuid)
            }

            error MErr {
              Bad
            }

            entity Product {
              ProductId: Uuid
              Phase: Outcome
              check {{condition}} rejects MErr.Bad
            }
            """;
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///patternshadow.trulic", source);

        // "Product" entity definition at line 12, col 8
        var outcome = RenameEngine.Rename(workspace, "file:///patternshadow.trulic", 12, 8, "Item");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.Contains(outcome.Edits, e => e.NewText == "ItemId");
        Assert.DoesNotContain(outcome.Edits, e => e.Line == 14);
    }

    // A decision-table row reads a PascalCase name as a match arm does: a
    // case, which binds nothing (D16). A column is a lower-case name, so the
    // table reads a transition parameter; the arrow's `ProductId` is the field.
    [Fact]
    public void Rename_Entity_NotRefused_ByAPascalCaseNameInATableRow()
    {
        const string tableShadow = """
            module Rn.TableShadow

            union Outcome {
              Pending
              Done(Payload: Uuid)
            }

            error TErr {
              Bad
            }

            entity Product {
              ProductId: Uuid
              Phase: Outcome
              transitions on Phase {
                Finish(next: Outcome) {
                  Pending => Done(ProductId)
                    check (match (next, next) { (Done(ProductId), _) => true, (_, _) => false }) rejects TErr.Bad
                }
              }
            }
            """;
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///tableshadow.trulic", tableShadow);

        // "Product" entity definition at line 12, col 8
        var outcome = RenameEngine.Rename(workspace, "file:///tableshadow.trulic", 12, 8, "Item");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.Contains(outcome.Edits, e => e.NewText == "ItemId");
        Assert.DoesNotContain(outcome.Edits, e => e.Line == 18);
    }

    [Fact]
    public void Rename_Entity_WithExplicitIdentityClause_DoesNotRenameThatField()
    {
        // An explicit identity clause opts out of the {Name}Id convention: the
        // identity field is pinned to its explicit name. Renaming the entity must
        // NOT rewrite it — doing so (clause still says ProductId, field now ItemId)
        // would break identity resolution (TRULIC2033).
        const string explicitId = """
            module Rn.Explicit

            entity Product(ProductId) {
              ProductId: Uuid
              Name: String
            }
            """;
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///explicit.trulic", explicitId);

        var outcome = RenameEngine.Rename(workspace, "file:///explicit.trulic", 3, 8, "Item");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // Only the entity-name occurrence (the "Product" in "entity Product(...)")
        // is rewritten; the ProductId clause entry and field stay intact.
        Assert.All(outcome.Edits, e => Assert.Equal("Item", e.NewText));
        Assert.DoesNotContain(outcome.Edits, e => e.NewText == "ItemId");
        Assert.DoesNotContain(outcome.Edits, e => e.Length == "ProductId".Length);
    }

    [Fact]
    public void Rename_Entity_WithBareIdField_LeavesIdUntouched()
    {
        // A bare "Id" field is entity-name-independent: an entity rename must not
        // rewrite it (renaming Product -> Item leaves "Id" as "Id").
        const string bareId = """
            module Rn.BareId

            entity Product {
              Id: Uuid
              Name: String
            }
            """;
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///bareid.trulic", bareId);

        var outcome = RenameEngine.Rename(workspace, "file:///bareid.trulic", 3, 8, "Item");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // Only the entity name itself is rewritten; "Id" is never touched.
        Assert.Single(outcome.Edits);
        Assert.All(outcome.Edits, e => Assert.Equal("Item", e.NewText));
    }

    [Fact]
    public void Rename_Entity_RefusedWhenIdentityTargetFieldExists()
    {
        // ProductId is the conventional identity; an ItemId field already exists.
        // Renaming Product -> Item would orphan ProductId and silently shift the
        // {Name}Id convention onto the pre-existing ItemId — the exact footgun #386
        // guards. The rename must be REFUSED, not partially applied.
        const string collide = """
            module Rn.Collide

            entity Product {
              ProductId: Uuid
              ItemId: Uuid
              Name: String
            }
            """;
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///collide.trulic", collide);

        var outcome = RenameEngine.Rename(workspace, "file:///collide.trulic", 3, 8, "Item");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal.Code);
        // The reason names the colliding target identity field.
        Assert.Contains("ItemId", outcome.Refusal.Message);
        // Located at the entity-name occurrence the rename started from (line 3).
        Assert.Equal("file:///collide.trulic", outcome.Refusal.Uri);
        Assert.Equal(3, outcome.Refusal.Line);
    }

    // -------------------------------------------------------------------------
    // #579: NFC-normalized identifier VALUES vs raw source SPANS
    // -------------------------------------------------------------------------

    /// <summary>
    /// Applies rename edits to one document's source, right-to-left so earlier
    /// spans keep their coordinates.
    /// </summary>
    private static string ApplyRename(string source, IReadOnlyList<RenameEdit> edits, string uri)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n').ToList();
        foreach (var edit in edits
            .Where(e => e.Uri == uri)
            .OrderByDescending(e => e.Line)
            .ThenByDescending(e => e.Column))
        {
            var line = lines[edit.Line - 1];
            lines[edit.Line - 1] = line[..(edit.Column - 1)]
                + edit.NewText
                + line[(edit.Column - 1 + edit.Length)..];
        }
        return string.Join("\n", lines);
    }

    [Fact]
    public void Rename_NfdIdentifier_ConsumesTheWholeRawSpan()
    {
        // #579: identifier VALUES are NFC-normalized, so Value.Length is SHORTER
        // than the raw source span of an NFD name. Rename edits must be sized
        // from the token span (EndColumn - Column) or the trailing combining
        // mark survives and re-attaches to the new name ("Bistro" + U+0301).
        const string source = "module Rn.Nfd\n\ntype Cafe\u0301: Decimal\n\nshape Bar {\n  Price: Cafe\u0301\n}\n";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///nfd.trulic", source);

        var outcome = RenameEngine.Rename(workspace, "file:///nfd.trulic", 3, 7, "Bistro");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        // Definition + the field-type reference.
        Assert.Equal(2, outcome.Edits.Count);
        // Raw span is 5 chars ("Cafe" + U+0301), not the 4 of the NFC value.
        Assert.All(outcome.Edits, e => Assert.Equal(5, e.Length));

        var rewritten = ApplyRename(source, outcome.Edits, "file:///nfd.trulic");
        Assert.Equal(
            "module Rn.Nfd\n\ntype Bistro: Decimal\n\nshape Bar {\n  Price: Bistro\n}\n",
            rewritten,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Rename_HangulNfdIdentifier_ConsumesTheWholeRawSpan()
    {
        // The non-mark path: Hangul NFD (U+1112 U+1161 U+11AB) is three
        // conjoining jamo, all Unicode category Lo — already accepted by the
        // lexer BEFORE #579 widened identifier continue position. NFC composes
        // them into one syllable, so the Value.Length/span mismatch exists with
        // no combining mark involved at all: this is a strict regression the
        // Nfc() call alone would introduce.
        //
        // The name is a parameter, not a type: Hangul has no case, so a
        // syllable-initial name lexes as an Identifier and cannot fill a
        // PascalCase type slot.
        const string source =
            "module Rn.Hangul\n\npure Twice(\ud55c\u1112\u1161\u11ab: Integer): Integer\n{\n  return \ud55c\u1112\u1161\u11ab + \ud55c\u1112\u1161\u11ab\n}\n";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///hangul.trulic", source);

        // Column 13 is the first conjoining jamo \u2014 inside the raw name, past
        // the end of the 2-char NFC value.
        var outcome = RenameEngine.Rename(workspace, "file:///hangul.trulic", 3, 13, "won");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        // Declaration + both operand references.
        Assert.Equal(3, outcome.Edits.Count);
        // Raw span: 1 precomposed syllable + 3 jamo = 4 chars; NFC value is 2.
        Assert.All(outcome.Edits, e => Assert.Equal(4, e.Length));

        var rewritten = ApplyRename(source, outcome.Edits, "file:///hangul.trulic");
        Assert.Equal(
            "module Rn.Hangul\n\npure Twice(won: Integer): Integer\n{\n  return won + won\n}\n",
            rewritten,
            StringComparer.Ordinal);
    }

    [Fact]
    public void PrepareRename_AtLastRawColumnOfNfdIdentifier_ResolvesTheSymbol()
    {
        // Hit-testing rides on the raw span too: the final combining mark of an
        // NFD name is inside the identifier, so a cursor there must find the
        // symbol rather than fall off the (shorter) NFC value and return null.
        const string source = "module Rn.Hit\n\ntype Cafe\u0301: Decimal\n";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///hit.trulic", source);

        // Columns 6..10 are the raw name; column 10 is the combining mark.
        var outcome = RenameEngine.PrepareRename(workspace, "file:///hit.trulic", 3, 10);

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Range);
        Assert.Equal(6, outcome.Range.Column);
        Assert.Equal(5, outcome.Range.Length);
        Assert.Equal("Caf\u00e9", outcome.Range.Placeholder, StringComparer.Ordinal);
    }

    [Fact]
    public void Rename_ToNfdName_IsAcceptedAndWritesTheNfcForm()
    {
        // A new name typed in NFD is legal source (#579), so validation must not
        // refuse it — and since identifiers canonicalize to NFC, the edit writes
        // the canonical spelling rather than the decomposed one that was typed.
        var workspace = CreateWorkspace();

        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 3, 8, "Cafe\u0301");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.All(outcome.Edits, e => Assert.Equal("Caf\u00e9", e.NewText, StringComparer.Ordinal));
    }

    [Fact]
    public void Rename_ToUnderscoreLeadingValueName_IsAccepted()
    {
        // The lexer admits a single leading underscore \u2014 only `__` is reserved
        // (#483) \u2014 so rename must not re-derive a stricter start rule of its own.
        // Renaming a value symbol to `_total` is legal source and must not be
        // refused as an invalid name.
        var workspace = CreateWorkspace();

        // `amount`, the first parameter of Discount (lib.trulic line 10).
        var outcome = RenameEngine.Rename(workspace, "file:///lib.trulic", 10, 16, "_total");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.All(outcome.Edits, e => Assert.Equal("_total", e.NewText, StringComparer.Ordinal));
    }

    private const string PatternFieldSource = """
        module Rn.PatternFields

        shape Card {
          Number: Integer
        }

        shape Other {
          Number: Integer
        }

        shape Holder {
          Inner: Card
        }

        union Tender(Card, Holder) {
          Cash(Amount: Integer)
        }

        pure Paid(t: Tender, o: Other): Integer {
          return match t {
            Card { Number: n } => n + o.Number
            Holder { Inner: Card { Number: m } } => m
            Cash { Amount: a } => a
            _ => 0
          }
        }

        pure Five(t: Tender): Integer {
          return match (t, t) {
            (Cash { Amount: 5 }, _) => 1,
            (_, _) => 0
          }
        }
        """;

    /// <summary>
    /// A field renamed is renamed where a pattern writes it (#1241): a type
    /// case's destructure (<c>Card { Number: n }</c>), one nested in a held
    /// shape's field, an inline case's (<c>Cash { Amount: a }</c>), and a
    /// <c>table</c> cell's. A same-named field of another type
    /// (<c>Other.Number</c>, read as <c>o.Number</c>) keeps its name, and the
    /// renamed module analyses clean. An inline case renamed is renamed at
    /// the head of such a pattern too.
    /// </summary>
    [Theory]
    [InlineData(4, 3, "Digits", new[] { "Card { Digits: n } => n + o.Number", "Holder { Inner: Card { Digits: m } }", "  Digits: Integer\n}\n\nshape Other {\n  Number: Integer" })]
    [InlineData(16, 8, "Sum", new[] { "Cash { Sum: a } => a", "(Cash { Sum: 5 }, _) => 1", "Cash(Sum: Integer)" })]
    [InlineData(12, 3, "Held", new[] { "Holder { Held: Card { Number: m } }", "  Held: Card" })]
    [InlineData(16, 3, "Coins", new[] { "Coins { Amount: a } => a", "(Coins { Amount: 5 }, _) => 1", "Coins(Amount: Integer)" })]
    public void Rename_Field_RewritesItWhereAPatternWritesIt(int line, int column, string newName, string[] expected)
    {
        const string uri = "file:///patternfields.trulic";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, PatternFieldSource);

        var outcome = RenameEngine.Rename(workspace, uri, line, column, newName);

        Assert.Null(outcome.Refusal);
        var rewritten = ApplyRename(PatternFieldSource, outcome.Edits!, uri);
        foreach (var text in expected)
            Assert.Contains(text, rewritten, StringComparison.Ordinal);
        Assert.DoesNotContain(
            Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([Trulic.Compiler.Syntax.TrulicParser.Parse(rewritten)]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                 && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification);
    }

    private const string PathFieldSource = """
        module Rn.PathFields

        shape Inner {
          A: Integer
          N: Integer
          B: Integer
        }

        shape Box {
          N: Integer
          In: Inner
        }

        shape Outer {
          Bx: Box
        }

        pure Pick(b: Box, o: Outer): Integer {
          let x = match o {
            Outer { Bx.In.A: 6 } => 4
            _ => 0
          }
          return match b {
            Box { In.N: 1, N: 2 } => 1 + x
            Box { In.A: 3, N: 7, In.B: 4 } => 2
            Box { In: { A: 5 } } => 3
            _ => 0
          }
        }
        """;

    /// <summary>
    /// A field renamed is renamed at each segment of a record pattern's path
    /// that names it (§4.7.6): a path before a same-named outer field
    /// (<c>In.N: 1, N: 2</c>), paths that share a head (<c>In.A: 3, …, In.B: 4</c>),
    /// a path of three segments and the nested spelling (<c>In: { A: 5 }</c>).
    /// The whole rewritten module is pinned, and it analyses clean.
    /// </summary>
    [Theory]
    [InlineData(10, 3, "Count", new[] { "  N: Integer\n  In:", "  Count: Integer\n  In:", "In.N: 1, N: 2", "In.N: 1, Count: 2", "N: 7", "Count: 7" })]
    [InlineData(5, 3, "Nn", new[] { "  N: Integer\n  B:", "  Nn: Integer\n  B:", "In.N: 1", "In.Nn: 1" })]
    [InlineData(4, 3, "Aa", new[] { "  A: Integer", "  Aa: Integer", "Bx.In.A: 6", "Bx.In.Aa: 6", "In.A: 3", "In.Aa: 3", "{ A: 5 }", "{ Aa: 5 }" })]
    [InlineData(11, 3, "Body", new[] { "  In: Inner", "  Body: Inner", "Bx.In.A", "Bx.Body.A", "In.N: 1", "Body.N: 1", "In.A: 3", "Body.A: 3", "In.B: 4", "Body.B: 4", "In: { A: 5 }", "Body: { A: 5 }" })]
    public void Rename_Field_RewritesEverySegmentOfAPatternPath(int line, int column, string newName, string[] replacements)
    {
        var source = PathFieldSource.ReplaceLineEndings("\n");
        const string uri = "file:///pathfields.trulic";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var outcome = RenameEngine.Rename(workspace, uri, line, column, newName);

        Assert.Null(outcome.Refusal);
        var rewritten = ApplyRename(source, outcome.Edits!, uri);
        var expected = source;
        for (var i = 0; i < replacements.Length; i += 2)
            expected = expected.Replace(replacements[i], replacements[i + 1], StringComparison.Ordinal);
        Assert.Equal(expected, rewritten);
        Assert.DoesNotContain(
            Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([Trulic.Compiler.Syntax.TrulicParser.Parse(rewritten)]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                 && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification);
    }

    private const string PathWrapperSource = """
        module Rn.PathWrappers

        shape Inner {
          A: Integer
        }

        shape Box {
          In: Inner
        }

        union Wrap {
          Boxed(B: Box)
        }

        pure Pick(b: Box, w: Wrap): Integer {
          let s = match Some(b) {
            Some(Box { In.A: 3 }) => 1
            Some(Box { In: { A: 7 } }) => 2
            _ => 0
          }
          let p = match w {
            Boxed(Box { In.A: 2 }) => 1
            Wrap.Boxed(Box { In.A: 4 }) => 2
            _ => 0
          }
          return match (b, b) {
            (Box { In.A: 5 }, _) => s + p,
            (_, _) => 0
          }
        }
        """;

    /// <summary>
    /// A record pattern inside <c>Some(…)</c>, inside a case's positional
    /// payload (bare and qualified) and in a table cell is walked over the
    /// type of its position, so a field renamed is renamed in each: five
    /// pattern uses beside the declaration, as paths and as the nested
    /// spelling. The whole module is pinned, it analyses clean, and
    /// references count the same six places.
    /// </summary>
    [Theory]
    [InlineData(4, 3, "Aa", "A", new[] { "  A: Integer", "  Aa: Integer", "In.A:", "In.Aa:", "{ A: 7 }", "{ Aa: 7 }" })]
    [InlineData(8, 3, "Body", "In", new[] { "  In: Inner", "  Body: Inner", "In.A:", "Body.A:", "In: { A: 7 }", "Body: { A: 7 }" })]
    public void Rename_Field_ReachesAPatternInsideSomeAPayloadAndATableCell(
        int line, int column, string newName, string oldName, string[] replacements)
    {
        var source = PathWrapperSource.ReplaceLineEndings("\n");
        const string uri = "file:///pathwrappers.trulic";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var outcome = RenameEngine.Rename(workspace, uri, line, column, newName);
        var references = Trulic.Lsp.Handlers.ReferencesResolver.Resolve(workspace, uri, line, column, includeDeclaration: true);

        Assert.Null(outcome.Refusal);
        Assert.Equal(6, outcome.Edits!.Count);
        Assert.Equal(6, references.Count);
        Assert.All(references, r => Assert.Equal(oldName.Length, r.Length));
        var rewritten = ApplyRename(source, outcome.Edits!, uri);
        var expected = source;
        for (var i = 0; i < replacements.Length; i += 2)
            expected = expected.Replace(replacements[i], replacements[i + 1], StringComparison.Ordinal);
        Assert.Equal(expected, rewritten);
        Assert.DoesNotContain(
            Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([Trulic.Compiler.Syntax.TrulicParser.Parse(rewritten)]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                 && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification);
    }

    /// <summary>Each segment inside <c>Some(…)</c>, a positional payload and
    /// a table cell goes to the field it names.</summary>
    [Theory]
    [InlineData(17, 16, 8)] // In of Some(Box { In.A: 3 })
    [InlineData(17, 19, 4)] // A
    [InlineData(18, 22, 4)] // A of Some(Box { In: { A: 7 } })
    [InlineData(22, 17, 8)] // In of Boxed(Box { In.A: 2 })
    [InlineData(22, 20, 4)] // A
    [InlineData(23, 25, 4)] // A of Wrap.Boxed(Box { In.A: 4 })
    [InlineData(27, 15, 4)] // A of the table cell
    public void Definition_InsideSomeAPayloadOrATableCell_IsTheFieldItNames(int line, int column, int declaredLine)
    {
        const string uri = "file:///pathwrappers.trulic";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, PathWrapperSource);

        var definition = Trulic.Lsp.Handlers.DefinitionResolver.Resolve(workspace, uri, line, column);

        Assert.NotNull(definition);
        Assert.Equal((uri, declaredLine, 3), (definition.Uri, definition.Line, definition.Column));
    }

    /// <summary>Each segment of a record pattern's path goes to the field it
    /// names: the head to the outer record's field, each later segment to the
    /// field of the record before it, a repeated head to the same field.</summary>
    [Theory]
    [InlineData(20, 13, 15)] // Bx of Outer { Bx.In.A: 6 }
    [InlineData(20, 16, 11)] // In
    [InlineData(20, 19, 4)]  // A
    [InlineData(24, 11, 11)] // In of Box { In.N: 1, N: 2 }
    [InlineData(24, 14, 5)]  // Inner.N
    [InlineData(24, 20, 10)] // Box.N
    [InlineData(25, 14, 4)]  // A of In.A: 3
    [InlineData(25, 20, 10)] // N: 7
    [InlineData(25, 26, 11)] // the second In
    [InlineData(25, 29, 6)]  // B
    [InlineData(26, 17, 4)]  // A of In: { A: 5 }
    public void Definition_OfAPatternPathSegment_IsTheFieldItNames(int line, int column, int declaredLine)
    {
        const string uri = "file:///pathfields.trulic";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, PathFieldSource);

        var definition = Trulic.Lsp.Handlers.DefinitionResolver.Resolve(workspace, uri, line, column);

        Assert.NotNull(definition);
        Assert.Equal((uri, declaredLine, 3), (definition.Uri, definition.Line, definition.Column));
    }

    /// <summary>A field written between two paths that share a head
    /// (<c>In.A: 3, N: 7, In.B: 4</c>) hovers as itself: the destructure the
    /// paths share spans no source of its own.</summary>
    [Theory]
    [InlineData(23, "Integer")] // the 7 of N: 7
    [InlineData(17, "Integer")] // the 3 of In.A: 3
    public void Hover_BetweenPathsThatShareAHead_IsTheValueUnderTheCursor(int column, string type)
    {
        const string uri = "file:///pathfields.trulic";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, PathFieldSource);

        var hover = Trulic.Lsp.Handlers.HoverProvider.GetHover(workspace, uri, 25, column);

        Assert.NotNull(hover);
        Assert.Equal($"```trulic\n{type}\n```", hover.Markdown);
    }

    private const string TypeCaseModule = """
        module Rn.TypeCases

        shape Card {
          Number: Integer
        }

        union Ev(Card) {
          Stop
        }

        union St(Card) {
          Idle
          Running

          transitions {
            init Idle
            Park(c: Card): Running => c
            Resume: Card => Idle
            never Idle => Card
            Ev {
              Card held: Running => held when held.Number > 0
              Card held: _ => unchanged
              Stop: _ => unchanged
            }

          }
        }
        """;

    /// <summary>
    /// A type case (#744 with #1241, D8) is named by its type: in the
    /// union's head, as a fact member, and as a state in a source and in
    /// <c>never</c>. Renaming the type rewrites every one of those names,
    /// from its declaration or from any of them.
    /// </summary>
    [Theory]
    [InlineData(3, 8)]
    [InlineData(21, 8)]
    [InlineData(18, 13)]
    public void Rename_TypeHeldByATypeCase_RewritesTheCaseWhereverItIsNamed(int line, int column)
    {
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///tc.trulic", TypeCaseModule);

        var outcome = RenameEngine.Rename(workspace, "file:///tc.trulic", line, column, "Ticket");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Equal(
            [(3, 7), (7, 10), (11, 10), (17, 13), (18, 13), (19, 19), (21, 7), (22, 7)],
            outcome.Edits.Select(e => (e.Line, e.Column)).Order());
    }

    /// <summary>A type case's binding is the value it holds, so a field
    /// read on it is that type's field.</summary>
    [Fact]
    public void Rename_FieldOfATypeCase_RewritesItsReadOnTheFactsBinding()
    {
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///tc.trulic", TypeCaseModule);

        var outcome = RenameEngine.Rename(workspace, "file:///tc.trulic", 4, 4, "Digits");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Equal([(4, 3), (21, 44)], outcome.Edits.Select(e => (e.Line, e.Column)).Order());
    }

    // A fact's head and an arrow's source are patterns (#744 with #1241,
    // D16): each name one binds is a local of the arrow, defined at the
    // pattern and read in the guard, the target and the updates.
    private const string PatternModule = """
        module Rn.Patterns

        union Ev {
          Bumped(By: Integer)
          Reset
        }

        union St {
          Idle
          Holding(Count: Integer)

          transitions {
            init Idle
            Drop: Holding(held) => Idle when held > 0
            Ev {
              Bumped(amount): Holding(count) => Holding(count + amount)
              Bumped: Idle => unchanged
              Reset: _ => Idle
            }
          }
        }
        """;

    [Theory]
    [InlineData(16, 14, "step", new[] { 16, 14, 16, 57 })]
    [InlineData(14, 19, "kept", new[] { 14, 19, 14, 38 })]
    [InlineData(16, 31, "n", new[] { 16, 31, 16, 49 })]
    public void Rename_ANamePatternBinds_RewritesItsBinderAndItsReads(int line, int column, string newName, int[] expected)
    {
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///patterns.trulic", PatternModule);

        var outcome = RenameEngine.Rename(workspace, "file:///patterns.trulic", line, column, newName);

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Equal(
            expected.Chunk(2).Select(pair => (pair[0], pair[1])),
            outcome.Edits.Select(e => (e.Line, e.Column)).Order());
    }
    /// <summary>A source binds a type-case state's value, and the target is
    /// that value (#744 with #1241, D8 and D16): the target reads the
    /// binder, so a rename from either place rewrites both (Codex on
    /// ef640db8).</summary>
    private const string TypeCaseTargetModule = """
        module Rn.TypeCases

        shape Card {
          Number: Integer
        }

        union Seat(Card) {
          Open
          Taken

          transitions {
            init Open
            Stay: Card held => held
          }
        }
        """;

    [Theory]
    [InlineData(13, 16)]
    [InlineData(13, 24)]
    public void Rename_ABinderATargetReads_RewritesTheBinderAndTheTarget(int line, int column)
    {
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///typecases.trulic", TypeCaseTargetModule);

        var outcome = RenameEngine.Rename(workspace, "file:///typecases.trulic", line, column, "kept");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Equal([(13, 16), (13, 24)], outcome.Edits.Select(e => (e.Line, e.Column)).Order());
    }

    /// <summary>A target that is a function's result, or an `if` or a
    /// `match` whose branches call one, enters a type case (#744 with #1241,
    /// D8; Codex 4401337120): the target calls the function, so a rename of
    /// the function rewrites the target.</summary>
    private const string ValueTargetModule = """
        module Rn.ValueTargets

        shape Card {
          Number: Integer
        }

        pure Build(k: Integer): Card
        {
          return Card { Number: k }
        }

        union Seat(Card) {
          Open
          Taken

          transitions {
            init Open
            Park: Open => Build(1)
            Pick(n: Integer): Open => (n > 0 ? Build(n) : Build(0))
            Sort(n: Integer): Open => match n {
              0 => Build(0)
              _ => Build(n)
            }
            Take: Card => Taken
          }
        }
        """;

    /// <summary>Every place <paramref name="name"/> stands as a whole word,
    /// 1-based.</summary>
    private static IEnumerable<(int Line, int Column)> Occurrences(string source, string name)
    {
        var all = source.Split('\n');
        for (var i = 0; i < all.Length; i++)
        {
            foreach (System.Text.RegularExpressions.Match match in
                System.Text.RegularExpressions.Regex.Matches(all[i], $@"\b{name}\b"))
                yield return (i + 1, match.Index + 1);
        }
    }

    [Fact]
    public void Rename_AFunctionATargetCalls_RewritesTheTarget()
    {
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///valuetargets.trulic", ValueTargetModule);
        var (line, column) = Occurrences(ValueTargetModule, "Build").First();

        var outcome = RenameEngine.Rename(workspace, "file:///valuetargets.trulic", line, column, "Make");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Equal(Occurrences(ValueTargetModule, "Build"), outcome.Edits.Select(e => (e.Line, e.Column)).Order());
    }

    [Fact]
    public void Rename_FromAnImportedLabel_ChangesOnlyTheParameterAndItsUses()
    {
        const string library = """
            module Rn.Rates
            pure Margin(amount: Integer, cost: Integer): Integer {
              return amount - cost
              verify "margin" { (amount: 7, cost: 3) == 4 }
            }
            """;
        const string app = """
            module Rn.Purchase
            import Rn.Rates as P { Margin }
            private pure Net(amount: Integer): Integer {
              return P.Margin(cost: 2, amount: amount)
            }
            """;
        const string uri = "file:///purchase.trulic";
        const string rates = "file:///rates.trulic";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(rates, library);
        workspace.OpenDocument(uri, app);
        var (line, column) = Occurrences(app, "amount").Skip(1).First();
        var outcome = RenameEngine.Rename(workspace, uri, line, column, "gross");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Equal(Occurrences(library, "amount"),
            outcome.Edits.Where(e => e.Uri == rates).Select(e => (e.Line, e.Column)).Order());
        Assert.Equal([(line, column)], outcome.Edits.Where(e => e.Uri == uri).Select(e => (e.Line, e.Column)));
        var (declarationLine, declarationColumn) = Occurrences(library, "amount").First();
        Assert.Equal(new Handlers.DefinitionResult(rates, declarationLine, declarationColumn),
            Handlers.DefinitionResolver.Resolve(workspace, uri, line, column));
    }

    private const string ComputedTargetModule = """
        module Rn.ComputedTargets

        shape Card {
          Number: Integer
        }

        shape Hand {
          Top: Card
        }

        private pure ToCard(k: Integer): Card
        {
          return Card { Number: k }
        }

        private pure Twice(k: Integer): Integer
        {
          return k * 2
        }

        private pure Read(value: Option<Integer>): Integer {
          return match value { Some(v) => v, None => 0 }
        }

        union Seat(Card, Integer) {
          Open
          Taken

          transitions {
            init Open
            Deal(n: Integer): Open => ToCard(n)
            Sum(n: Integer): Open => (Twice(n) + 1)
            At(xs: List<Integer>, n: Integer): Open => Read(xs.get(Twice(n)))
            Peek(hand: Hand): Open => hand.Top
            Take: Card => Taken
          }
        }
        """;

    [Theory]
    [InlineData("ToCard", "Make")]
    [InlineData("Twice", "Double")]
    [InlineData("Top", "Head")]
    public void Rename_ANameAComputedTargetReads_RewritesTheTarget(string name, string renamed)
    {
        var workspace = CreateWorkspace();
        workspace.OpenDocument("file:///computedtargets.trulic", ComputedTargetModule);
        var (line, column) = Occurrences(ComputedTargetModule, name).First();

        var outcome = RenameEngine.Rename(workspace, "file:///computedtargets.trulic", line, column, renamed);

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Equal(Occurrences(ComputedTargetModule, name), outcome.Edits.Select(e => (e.Line, e.Column)).Order());
    }

    /// <summary>A module whose function shares a state's name.</summary>
    private const string TwiceModule = """
        module Rn.Twice

        pure Held(k: Integer): Integer
        {
          return k * 2
        }
        """;

    /// <summary>A union whose state <c>Held</c> shares its name with the
    /// function of <see cref="TwiceModule"/>: <c>Make</c> builds the state,
    /// <c>Call</c> calls the function through the module's qualifier.</summary>
    private const string StateLikeFunctionModule = """
        module Rn.Clash

        import Rn.Twice as Lib

        union State(Integer) {
          Idle
          Held(N: Integer)
          Done

          transitions {
            init Idle
            Make: Idle => Held(1)
            Call: Idle => Lib.Held(2)
            Finish: Held => Done
          }
        }
        """;

    /// <summary>
    /// A call through a module's qualifier whose last segment names a state
    /// is the module's function (#744; Codex 4408041126): the graph walked it
    /// as the state's pattern, so a rename of the function missed it and a
    /// rename of the state rewrote it. A bare head of the state's name builds
    /// the state, so it follows the state.
    /// </summary>
    [Fact]
    public void Rename_AFunctionCalledThroughItsModuleAtATarget_RewritesTheCall_NotTheState()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///twice.trulic", TwiceModule);
        workspace.OpenDocument("file:///clash.trulic", StateLikeFunctionModule);
        var (line, column) = Occurrences(TwiceModule, "Held").First();

        var outcome = RenameEngine.Rename(workspace, "file:///twice.trulic", line, column, "Double");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        var call = Occurrences(StateLikeFunctionModule, "Held").Single(o => StateLikeFunctionModule.Split('\n')[o.Line - 1].Contains("Lib.Held"));
        Assert.Equal(
            [("file:///clash.trulic", call.Line, call.Column), ("file:///twice.trulic", line, column)],
            outcome.Edits.Select(e => (e.Uri, e.Line, e.Column)).Order());
    }

    [Fact]
    public void Rename_AStateNamedLikeAFunction_RewritesTheStatesTargets_NotTheCall()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///twice.trulic", TwiceModule);
        workspace.OpenDocument("file:///clash.trulic", StateLikeFunctionModule);
        var states = Occurrences(StateLikeFunctionModule, "Held")
            .Where(o => !StateLikeFunctionModule.Split('\n')[o.Line - 1].Contains("Lib.Held"))
            .ToList();

        var outcome = RenameEngine.Rename(workspace, "file:///clash.trulic", states[0].Line, states[0].Column, "Kept");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Equal(states, outcome.Edits.Select(e => (e.Line, e.Column)).Order());
    }

    /// <summary>A union whose state <c>Held</c> shares its name with a local
    /// function, which <c>Sum</c> calls.</summary>
    private const string StateLikeLocalFunctionModule = """
        module Rn.LocalClash

        pure Held(k: Integer): Integer
        {
          return k * 2
        }

        pure Sum(k: Integer): Integer
        {
          return Held(k) + 1
        }

        union State {
          Idle
          Held(N: Integer)
          Done

          transitions {
            init Idle
            Make: Idle => Held(1)
            Finish: Held => Done
          }
        }
        """;

    /// <summary>A target whose bare head names a state builds it, though a
    /// local function shares the name (#744; Codex 4408041126): a rename of
    /// the function rewrites its definition and its call, not the target.</summary>
    [Fact]
    public void Rename_ALocalFunctionNamedLikeAState_LeavesTheTargetThatBuildsTheState()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///localclash.trulic", StateLikeLocalFunctionModule);
        var lines = StateLikeLocalFunctionModule.Split('\n');
        var function = Occurrences(StateLikeLocalFunctionModule, "Held")
            .Where(o => lines[o.Line - 1].Contains("pure Held") || lines[o.Line - 1].Contains("return Held"))
            .ToList();

        var outcome = RenameEngine.Rename(workspace, "file:///localclash.trulic", function[0].Line, function[0].Column, "Double");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Equal(function, outcome.Edits.Select(e => (e.Line, e.Column)).Order());
    }

    [Fact]
    public void Rename_EntityFieldInThreePartDottedReceiverCallInsideTransition_RenamesAllOccurrences()
    {
        const string source = """
            module Rn.TransitionDottedReceiver

            union Phase {
              Draft
              Active
            }

            entity Doc {
              DocId: Uuid
              Title: String
              Phase: Phase

              transitions on Phase {
                Approve {
                  Draft => Active when Title.Length.mod(2) == 0 && Title.Length > 0
                }
              }
            }
            """;

        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///doc.trulic", source);
        var expected = Occurrences(source, "Title").ToList();
        Assert.Equal(3, expected.Count);

        var outcome = RenameEngine.Rename(workspace, "file:///doc.trulic", expected[0].Line, expected[0].Column, "Heading");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Equal(expected, outcome.Edits.Select(e => (e.Line, e.Column)).Order());
    }

    // -------------------------------------------------------------------------
    // #1973: a transition's parameter
    // -------------------------------------------------------------------------

    private const string RetryModule = """
        module Rn.Retry

        union Status {
          Failed(N: Integer)
          Candidate

          transitions {
            init Candidate
            Retry(attempts: Integer, tries: Integer) {
              Failed(n) => Candidate when attempts < 3
              Failed(n) => Failed(n + tries)
            }
            Retry(attempts: Integer) {
              Failed(n) => Candidate when attempts < 3
              Failed(n) => Failed(n)
            }
            Again(attempts: Integer) {
              Failed(n) => Candidate when attempts < 3
              Failed(n) => Failed(n)
            }

            verify "retries" {
              Retry(Failed(0), 2, 2) == Candidate
              Retry(Failed(0), 3, 3) == Failed(3)
              Retry(Failed(0), 2, 3) == Candidate
              Retry(Failed(0), 2) == Candidate
              Retry(Failed(0), 3) == Failed(0)
              Again(Failed(0), 2) == Candidate
              Again(Failed(0), 3) == Failed(0)
            }
          }
        }
        """;

    /// <summary>A rename from the guard or the declaration of the first <c>Retry</c>'s <c>attempts</c> rewrites
    /// both and nothing in the other overload or in <c>Again</c>, and the rows still pass. The row
    /// <c>Retry(Failed(0), 2, 3)</c> tells the two parameters apart.</summary>
    [Theory]
    [InlineData(10, 35)]
    [InlineData(9, 11)]
    public void Rename_TransitionParameter_RewritesItsDeclarationAndReadsInItsOverloadOnly(int line, int column)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///retry.trulic", RetryModule);

        var outcome = RenameEngine.Rename(workspace, "file:///retry.trulic", line, column, "count");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        var renamed = ApplyRename(RetryModule, outcome.Edits, "file:///retry.trulic");
        Assert.Equal(
            RetryModule.Replace("\r\n", "\n")
                .Replace("Retry(attempts: Integer, tries", "Retry(count: Integer, tries")
                .Replace("Candidate when attempts < 3\n      Failed(n) => Failed(n + tries)",
                    "Candidate when count < 3\n      Failed(n) => Failed(n + tries)"),
            renamed);
        AssertRowsPass(renamed, rows: 7);
    }

    /// <summary>A new name that the transition already uses would collide with a parameter or capture a read:
    /// <c>tries</c> is the other parameter and <c>n</c> is bound by the sources the guard is read under.</summary>
    [Theory]
    [InlineData("tries")]
    [InlineData("n")]
    public void Rename_TransitionParameter_RefusedWhenItsTransitionUsesTheNewName(string newName)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///retry.trulic", RetryModule);

        var outcome = RenameEngine.Rename(workspace, "file:///retry.trulic", 10, 35, newName);

        Assert.Null(outcome.Edits);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal?.Code);
        Assert.Equal(
            $"Cannot rename 'attempts' to '{newName}': its transition already uses the name '{newName}', so the renamed parameter would collide with it or change what its reads name.",
            outcome.Refusal?.Message);
    }

    private const string DecoratedModule = """
        module Rn.Decorated

        error OrderError {
          WrongAmount
          BadReference
        }

        union OrderStatus {
          Draft
          Paid

          transitions {
            init Draft
            Pay(reference: Integer): Draft => Paid
              check reference > 0 rejects OrderError.BadReference

            verify "lifecycle" {
              Pay(Draft, 7) == Paid
              Pay(Draft, 0) rejects OrderError.BadReference
            }
          }
        }

        shape Order {
          Status: OrderStatus
          Total: Integer

          transitions on Status {
            Pay(amount: Integer)
              check amount == Total && reference < 100 rejects OrderError.WrongAmount

            verify "payment" {
              Pay(Order { Status: OrderStatus.Draft, Total: 5 }, 7, 5) is { Status: OrderStatus.Paid }
              Pay(Order { Status: OrderStatus.Draft, Total: 5 }, 7, 4) rejects OrderError.WrongAmount
              Pay(Order { Status: OrderStatus.Draft, Total: 5 }, 100, 5) rejects OrderError.WrongAmount
            }
          }
        }
        """;

    /// <summary>A shape's clause reads the parameter of the union transition it decorates: a rename from that read
    /// rewrites the union's declaration and both reads, and one to the shape's own parameter is refused.</summary>
    [Fact]
    public void Rename_UnionTransitionParameter_FromADecoratingClause_RewritesTheUnionsDeclaration()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///decorated.trulic", DecoratedModule);

        var outcome = RenameEngine.Rename(workspace, "file:///decorated.trulic", 30, 34, "code");
        var refused = RenameEngine.Rename(workspace, "file:///decorated.trulic", 30, 34, "amount");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        var renamed = ApplyRename(DecoratedModule, outcome.Edits, "file:///decorated.trulic");
        Assert.Equal(DecoratedModule.Replace("\r\n", "\n").Replace("reference", "code"), renamed);
        AssertRowsPass(renamed, rows: 5);
        Assert.Equal(DiagnosticCodes.RenameConflict, refused.Refusal?.Code);
    }

    private const string DecoratedOverloadsModule = """
        module Rn.Overloads

        error E { Bad }

        union St {
          Open
          Done

          transitions {
            init Open
            Go(limit: Integer) {
              Open => Done when limit > 0
              Open => Open
            }
            Go(limit: Integer, extra: Integer) {
              Open => Done when limit > extra
              Open => Open
            }
          }
        }

        shape Box {
          State: St
          Total: Integer

          transitions on State {
            Go(n: Integer)
              check n == Total READ rejects E.Bad
          }
        }
        """;

    /// <summary>A shape's clause decorates both overloads of <c>Go</c>. While it reads no <c>limit</c>, a rename
    /// rewrites one overload's <c>limit</c> only; once it reads <c>limit</c>, that read belongs to both overloads and
    /// the rename is refused.</summary>
    [Theory]
    [InlineData("", 12, "Go(limit: Integer) {|Done when limit > 0", "Go(cap: Integer) {|Done when cap > 0")]
    [InlineData("", 16, "Go(limit: Integer, extra|Done when limit > extra", "Go(cap: Integer, extra|Done when cap > extra")]
    [InlineData("&& limit > 0", 12, null, null)]
    public void Rename_ParameterOfAnOverloadADecoratingBlockTakesOver_StaysInItsOverload(
        string read, int line, string? before, string? after)
    {
        var source = DecoratedOverloadsModule.Replace("READ", read).Replace("Total  rejects", "Total rejects");
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///overloads.trulic", source);

        var outcome = RenameEngine.Rename(workspace, "file:///overloads.trulic", line, 25, "cap");

        if (before is null)
        {
            Assert.Null(outcome.Edits);
            Assert.Equal(DiagnosticCodes.RenameAmbiguousSymbol, outcome.Refusal?.Code);
            return;
        }
        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        var expected = source.Replace("\r\n", "\n");
        foreach (var (from, to) in before.Split('|').Zip(after!.Split('|')))
            expected = expected.Replace(from, to);
        Assert.Equal(expected, ApplyRename(source, outcome.Edits, "file:///overloads.trulic"));
    }

    /// <summary>Each name below names one thing, so a rename from any of its uses changes them all.</summary>
    private const string EveryUseModule = """
        module Test.Uses

        const Limit: Integer = 3

        tag Label {
          Title: String
        }

        trait Priced {
          Price: Integer
        }

        error Fault {
          Low(Least: Integer)
        }

        union Event {
          Sent(Count: Integer, Owner: String)
          Lost
        }

        type Happened: Event

        shape Slot {
          Held: Integer
          check Held >= 0 rejects Fault.Low { Least: Held }
        }

        shape Item: Priced {
          @Label(Title: "a")
          Price: Integer
          Slots: Map<String, Slot>
          check Price < 100 * Limit rejects Fault.Low(Price)
        }

        entity Customer(Email) {
          Email: String
          Age: Integer
        }

        union Any(Slot, Customer) {
          Nothing
        }

        shape Pair {
          First: Integer
          Second: Integer
          check First > Second || First > Limit rejects "order"
        }

        pure Told(e: Event, wrapped: Any): Integer {
          return match e {
            Sent { Count: 1, Owner: _ } => 1
            Sent s when s.Count > Limit => s.Count
            Sent { Count: _, Owner: _ } => 0
            Happened.Lost => match wrapped {
              Slot held => held.Held
              Customer { Email: _, Age: age } => age
              Nothing => 2
            }
          }

          verify "told" {
            (Event.Sent { Count: 5, Owner: "a" }, Any.Nothing) == 5
            (Event.Lost, Slot { Held: 4 }) == 4
            (Happened.Lost, Customer { Email: "a", Age: 7 }) == 7
          }
        }

        pure Stocked(item: Item, key: String, n: Integer): Item
          rejects Fault
          check n > 0 rejects Fault.Low { Least: n }
        {
          emit Event.Sent { Count: n, Owner: key }
          return item with { Slots["a"].Held: n }

          verify "stocked" {
            (Item { Price: 1, Slots: Map { "a": Slot { Held: 1 } } }, "k", 2) == Item { Price: 1, Slots: Map { "a": Slot { Held: 2 } } } emits [Event.Sent { Count: 2, Owner: "k" }]
            (Item { Price: 1, Slots: Map { } }, "k", 0) rejects Fault.Low { Least: 0 }
          }
        }

        pure Weighed(lower: Integer, upper: Integer): Map<Integer, Integer> {
          return match (lower, upper) {
            (0, high) => Map<Integer, Integer> { high: 0 }
            (low, _) => Map<Integer, Integer> { low: upper }
          }

          verify "weighed" {
            (0, 2) == Map { 2: 0 }
            (1, 2) == Map { 1: 2 }
          }
          verify "keeps the first" forall (kept: Integer, given: Integer) where kept > 0 {
            (kept, given) == Map<Integer, Integer> { kept: given }
          }
          verify "keeps none" forall (given: Integer) {
            (0, given) == Map<Integer, Integer> { given: 0 }
          }
        }
        """;

    [Theory]
    [InlineData("Limit", "Bound")]
    [InlineData("Title", "Heading")]
    [InlineData("Price", "Cost")]
    [InlineData("Least", "Floor")]
    [InlineData("Count", "Number")]
    [InlineData("Owner", "Holder")]
    [InlineData("Held", "Kept")]
    [InlineData("Slot", "Place")]
    [InlineData("Email", "Address")]
    [InlineData("Age", "Years")]
    [InlineData("First", "Left")]
    [InlineData("Lost", "Gone")]
    [InlineData("Customer", "Person")]
    [InlineData("Happened", "Seen")]
    [InlineData("lower", "bottom")]
    [InlineData("high", "top")]
    [InlineData("low", "least")]
    [InlineData("kept", "held")]
    public void Rename_FromEachUse_ChangesEveryUse(string name, string newName)
    {
        const string uri = "file:///uses.trulic";
        var source = EveryUseModule.Replace("\r\n", "\n");
        var expected = Regex.Replace(source, $@"\b{name}\b", newName);
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(expected)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Message));

        foreach (var (line, column) in Occurrences(source, name))
        {
            var workspace = new TrulicWorkspace();
            workspace.OpenDocument(uri, source);
            var outcome = RenameEngine.Rename(workspace, uri, line, column, newName);

            Assert.True(outcome.Edits is not null, $"{line}:{column} {outcome.Refusal?.Message}");
            Assert.Equal(expected, ApplyRename(source, outcome.Edits, uri));
        }
    }

    [Fact]
    public void Rename_ClaimBinder_LeavesTheOtherClaimAlone()
    {
        const string uri = "file:///uses.trulic";
        var source = EveryUseModule.Replace("\r\n", "\n");
        var claim = source.IndexOf("verify \"keeps none\"", StringComparison.Ordinal);
        var expected = source[..claim] + source[claim..].Replace("given", "taken", StringComparison.Ordinal);

        foreach (var (line, column) in Occurrences(source, "given").Skip(3))
        {
            var workspace = new TrulicWorkspace();
            workspace.OpenDocument(uri, source);
            var outcome = RenameEngine.Rename(workspace, uri, line, column, "taken");

            Assert.True(outcome.Edits is not null, $"{line}:{column} {outcome.Refusal?.Message}");
            Assert.Equal(expected, ApplyRename(source, outcome.Edits, uri));
        }
    }

    [Fact]
    public void Rename_TheValueOfAnAliasCheck_IsRefused()
    {
        const string uri = "file:///amount.trulic";
        const string source = "module Test.Amount\n\ntype Amount: Integer\n  check value > 0 rejects \"positive\"\n";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);

        var outcome = RenameEngine.Rename(workspace, uri, 4, 9, "amount");

        Assert.Null(outcome.Edits);
        Assert.Equal(DiagnosticCodes.RenameBuiltInSymbol, outcome.Refusal?.Code);
        Assert.Equal("'value' is a name that the language gives, so it cannot be renamed.", outcome.Refusal!.Message);
    }

    /// <summary>Builds <paramref name="source"/> as <c>trulic compile</c> does: no error, and every row passes, of at
    /// least <paramref name="rows"/>.</summary>
    private static void AssertRowsPass(string source, int rows)
    {
        var directory = Directory.CreateTempSubdirectory("trulic-rename-").FullName;
        try
        {
            var path = Path.Combine(directory, "Renamed.trulic");
            File.WriteAllText(path, source);
            var run = Trulic.Verification.VerifyRunner.RunFiles([path]);
            Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
            Assert.Empty(run.Results.Where(r => r.State != Trulic.Verification.VerificationState.Verified)
                .Select(r => $"{r.EntryName} {r.State}: {r.Message}"));
            Assert.True(run.Results.Count(r => r.Claim == Trulic.Verification.ModuleVcClaim.None) >= rows,
                string.Join("\n", run.Results.Select(r => $"{r.EntryName} {r.Claim}")));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { /* best-effort */ }
        }
    }
}
