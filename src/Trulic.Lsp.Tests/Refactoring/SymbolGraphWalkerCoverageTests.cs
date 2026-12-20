using Trulic.Compiler.Syntax.Views;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// Walker tests over the real-world corpus (examples/, stdlib/) and over
/// targeted sources for constructs the unit corpus doesn't reach: transitions,
/// facts, proofs/conjectures, implement blocks, decision tables, deep
/// paths, generics, and the long tail of expression forms. The walker is the
/// heart of the refactoring suite — every AST shape it mishandles is a
/// reference that silently goes missing from rename and find-all-references.
/// </summary>
public class SymbolGraphWalkerCoverageTests
{
    private static readonly string ExamplesDir = Path.Combine(AppContext.BaseDirectory, "examples");
    private static readonly string StdlibDir = Path.Combine(AppContext.BaseDirectory, "stdlib");

    private static TrulicWorkspace LoadDirectory(params string[] directories)
    {
        var workspace = new TrulicWorkspace();
        foreach (var directory in directories)
        {
            foreach (var file in Directory.GetFiles(directory, "*.trulic"))
                workspace.OpenDocument("file:///" + Path.GetFileName(file), File.ReadAllText(file));
        }
        return workspace;
    }

    // -------------------------------------------------------------------------
    // Examples corpus: every module, every declaration
    // -------------------------------------------------------------------------

    [Fact]
    public void ExamplesCorpus_EveryModuleAndTopLevelDeclarationHasADefinition()
    {
        var workspace = LoadDirectory(ExamplesDir);
        var graph = workspace.GetSymbolGraph();

        var modules = workspace.GetAllModules();
        Assert.Equal(17, modules.Count);

        foreach (var module in modules)
        {
            Assert.NotNull(graph.GetDefinition(new SymbolKey(SymbolKind.Module, "", "", module.Name)));

            // Every named top-level declaration is in the graph
            foreach (var decl in module.Declarations)
            {
                var (kind, name) = decl switch
                {
                    ShapeDeclarationSyntax s => (SymbolKind.Type, s.Name ?? ""),
                    EntityDeclarationSyntax e => (SymbolKind.Type, e.Name ?? ""),
                    UnionDeclarationSyntax u => (SymbolKind.Type, u.Name ?? ""),
                    ErrorDeclarationSyntax er => (SymbolKind.Type, er.Name ?? ""),
                    TraitDeclarationSyntax t => (SymbolKind.Type, t.Name ?? ""),
                    TypeAliasDeclarationSyntax a => (SymbolKind.Type, a.Name ?? ""),
                    TagDeclarationSyntax tag => (SymbolKind.Tag, tag.Name ?? ""),
                    FunctionDeclarationSyntax f => (SymbolKind.Function, f.Name ?? ""),
                    _ => (SymbolKind.Local, ""),
                };
                if (name.Length == 0)
                    continue;

                Assert.NotNull(graph.GetDefinition(new SymbolKey(kind, module.Name, "", name)));
            }
        }
    }

    [Fact]
    public void ExamplesCorpus_CrossModuleImportsResolveToDefiningModule()
    {
        var workspace = LoadDirectory(ExamplesDir);
        var graph = workspace.GetSymbolGraph();

        // Examples.Shared's Money is used across modules via full imports
        // (`import Examples.Shared` without a type list), so the per-symbol
        // references are type positions and the Import-kind reference is on
        // the module itself
        var moneyRefs = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Examples.Shared", "", "Money"));
        Assert.NotEmpty(moneyRefs);
        Assert.Contains(moneyRefs, r => r.Span.Uri == "file:///Core.trulic");

        var sharedModuleRefs = graph.GetReferences(new SymbolKey(SymbolKind.Module, "", "", "Examples.Shared"));
        Assert.True(sharedModuleRefs.Count(r => r.Usage == UsageKind.Import) >= 3,
            "Examples.Shared is imported by Core, Governance, EventsAndProjections, and FunctionImports");

        // Clamp is called by name and via qualified alias in FunctionImports
        var clampRefs = graph.GetReferences(new SymbolKey(SymbolKind.Function, "Examples.Shared", "", "Clamp"));
        Assert.Equal([(14, 10), (27, 17)], clampRefs
            .Where(r => r.Span.Uri == "file:///FunctionImports.trulic" && r.Usage == UsageKind.ValuePosition)
            .Select(r => (r.Span.Line, r.Span.Column)).Order());
    }

    [Fact]
    public void ValueMemberDoesNotReferenceAFunctionWithTheSameName()
    {
        const string uri = "file:///calls.trulic";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, """
            module Calls
            pure Length(n: Integer): Integer {
              return n
              verify "identity" { (2) == 2 }
            }
            pure Count(): Integer {
              return Length([1, 2].take(1).Length)
              verify "count" { () == 1 }
            }
            """);
        Assert.Empty(workspace.GetDiagnostics(uri));
        var references = workspace.GetSymbolGraph().GetReferences(new SymbolKey(SymbolKind.Function, "Calls", "", "Length"));
        Assert.Equal([(7, 10)], references.Select(r => (r.Span.Line, r.Span.Column)));
    }

    // -------------------------------------------------------------------------
    // Transitions: arrows, source/target variants, with-updates, never claims, verify
    // -------------------------------------------------------------------------

    [Fact]
    public void Transitions_VariantsReferencedFromArrowsAndForbiddenBlocks()
    {
        var workspace = LoadDirectory(ExamplesDir);
        var graph = workspace.GetSymbolGraph();

        // Core.trulic's Order entity transitions on OrderStatus:
        //   Draft => Confirmed, Confirmed => Paid, Paid => Shipped,
        //   [Draft, Confirmed, Paid] => Cancelled(reason)
        //   never Shipped => Draft
        //   never Cancelled => Paid
        var byVariant = new[] { "Draft", "Confirmed", "Paid", "Shipped", "Cancelled" }
            .ToDictionary(
                v => v,
                v => graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Examples.Core", "OrderStatus", v)));

        // Every variant is referenced at least once via transitions
        foreach (var (variant, refs) in byVariant)
            Assert.True(refs.Count > 0, $"variant {variant} has no references");

        // Pattern references come from transition arrows / never claims
        Assert.Contains(byVariant["Draft"], r => r.Usage == UsageKind.InPattern);
        Assert.Contains(byVariant["Shipped"], r => r.Usage == UsageKind.InPattern);

        // The transitions' target field (Status) is referenced
        var statusFieldRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Examples.Core", "Order", "Status"));
        Assert.NotEmpty(statusFieldRefs);
    }

    [Fact]
    public void Transitions_WithUpdatesReferenceFieldsAsInWith()
    {
        var workspace = LoadDirectory(ExamplesDir);
        var graph = workspace.GetSymbolGraph();

        // Pay/Ship/Cancel arrows update Audit.UpdatedAt via with { ... }
        var auditFieldRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Examples.Core", "Order", "Audit"));
        Assert.Contains(auditFieldRefs, r => r.Usage == UsageKind.InWith);
    }

    // -------------------------------------------------------------------------
    // Read models: facts of a `handles` group, and the events they fold
    // -------------------------------------------------------------------------

    [Fact]
    public void Facts_ReferenceEventVariantsAsPatterns()
    {
        var workspace = LoadDirectory(ExamplesDir);
        var graph = workspace.GetSymbolGraph();

        // EventsAndProjections: shape CustomerDashboard's transitions block
        // the OrderEvent fact group with `OrderSubmitted(evt): …` / `PaymentCaptured(evt): …`
        // facts (#744: re-expressed from the retired projection's handlers, D5)
        var submittedRefs = graph.GetReferences(
            new SymbolKey(SymbolKind.Variant, "Examples.EventsAndProjections", "OrderEvent", "OrderSubmitted"));
        var capturedRefs = graph.GetReferences(
            new SymbolKey(SymbolKind.Variant, "Examples.EventsAndProjections", "OrderEvent", "PaymentCaptured"));

        Assert.Contains(submittedRefs, r => r.Usage == UsageKind.InPattern);
        Assert.Contains(capturedRefs, r => r.Usage == UsageKind.InPattern);

        // The read model is a shape, and its group's union is a type reference
        Assert.NotNull(graph.GetDefinition(
            new SymbolKey(SymbolKind.Type, "Examples.EventsAndProjections", "", "CustomerDashboard")));
        Assert.NotEmpty(graph.GetReferences(
            new SymbolKey(SymbolKind.Type, "Examples.EventsAndProjections", "", "OrderEvent")));
    }

    [Fact]
    public void Events_EmitStatementsReferenceEventVariants()
    {
        var workspace = LoadDirectory(ExamplesDir);
        var graph = workspace.GetSymbolGraph();

        // SubmitOrder emits OrderEvent.OrderSubmitted(...)
        var submittedRefs = graph.GetReferences(
            new SymbolKey(SymbolKind.Variant, "Examples.EventsAndProjections", "OrderEvent", "OrderSubmitted"));

        // At least one reference is the emit's qualified constructor (value position)
        Assert.Contains(submittedRefs, r => r.Usage != UsageKind.InPattern);
    }

    // -------------------------------------------------------------------------
    // forall blocks: forall bindings, where clauses, fulfills
    // -------------------------------------------------------------------------

    [Fact]
    public void ProofBlocks_ForallBindingsAndWhereClausesAreWalked()
    {
        var workspace = LoadDirectory(ExamplesDir);
        var graph = workspace.GetSymbolGraph();

        // PropertyVerification.trulic: proofs over Double, Sum, Abs, ApplyDiscount.
        // Proof assertions reference the *enclosing* function implicitly; what
        // the graph records are the forall bindings used inside the assertions.
        var doubleKey = new SymbolKey(SymbolKind.Function, "Examples.PropertyVerification", "", "Double");
        Assert.NotNull(graph.GetDefinition(doubleKey));

        // Double's proof binds `forall (n)` and uses n in `(n) == n + n`; the
        // same name is also the function's parameter, referenced in the body
        // (`return n * 2`) as a plain value position
        var nRefs = graph.GetReferences(
            new SymbolKey(SymbolKind.Local, "Examples.PropertyVerification", "Double", "n"));
        Assert.NotEmpty(nRefs);
        Assert.Contains(nRefs, r => r.Usage == UsageKind.InVerify);
        Assert.Contains(nRefs, r => r.Usage == UsageKind.ValuePosition);

        // Abs's proof has a `where n >= 0` clause and explicit forall typing —
        // the where clause's reference to n is also recorded
        var absNRefs = graph.GetReferences(
            new SymbolKey(SymbolKind.Local, "Examples.PropertyVerification", "Abs", "n"));
        Assert.NotEmpty(absNRefs);
    }

    // -------------------------------------------------------------------------
    // Decision tables, rounded division, deep paths, generics
    // -------------------------------------------------------------------------

    [Fact]
    public void DecisionTablesAndRoundedDivision_AreWalkedWithoutLoss()
    {
        var workspace = LoadDirectory(ExamplesDir);
        var graph = workspace.GetSymbolGraph();

        // ShippingFee uses a decision table over (zip, subtotal); both params
        // are referenced as table inputs
        var zipRefs = graph.GetReferences(
            new SymbolKey(SymbolKind.Local, "Examples.Core", "ShippingFee", "zip"));
        Assert.NotEmpty(zipRefs);

        // PageCount/SplitBill use `rounded Ceiling/HalfUp to N`; their params
        // appear inside the rounded-division expression
        var totalItemsRefs = graph.GetReferences(
            new SymbolKey(SymbolKind.Local, "Examples.Core", "PageCount", "totalItems"));
        Assert.NotEmpty(totalItemsRefs);
    }

    [Fact]
    public void DeepPathWithUpdates_ReferenceNestedFields()
    {
        var workspace = LoadDirectory(ExamplesDir);
        var graph = workspace.GetSymbolGraph();

        // MarkPriority: order with { Flags.Priority: true } — the nested path
        // references both Order.Flags and Flags.Priority
        var flagsFieldRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Examples.Core", "Order", "Flags"));
        var priorityFieldRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Examples.Core", "Flags", "Priority"));

        Assert.Contains(flagsFieldRefs, r => r.Usage == UsageKind.InWith);
        Assert.Contains(priorityFieldRefs, r => r.Usage == UsageKind.InWith);
    }

    [Fact]
    public void GenericConstructsAndExplicitIdentity_AreWalked()
    {
        var workspace = LoadDirectory(ExamplesDir);
        var graph = workspace.GetSymbolGraph();

        // AdvancedPatterns: Page<Product> construct + List<Product> generic args
        var productRefs = graph.GetReferences(
            new SymbolKey(SymbolKind.Type, "Examples.AdvancedPatterns", "", "Product"));

        // Product appears as a generic argument in List<Product> / Page<Product>
        Assert.True(productRefs.Count >= 2, $"expected generic-argument references, got {productRefs.Count}");
    }

    // -------------------------------------------------------------------------
    // Stdlib corpus: extern modules
    // -------------------------------------------------------------------------

    [Fact]
    public void StdlibCorpus_ExternModulesAndFunctionsAreWalked()
    {
        var workspace = LoadDirectory(StdlibDir);
        var graph = workspace.GetSymbolGraph();

        // Standard.Encoding is an extern module with public extern functions
        Assert.NotNull(graph.GetDefinition(new SymbolKey(SymbolKind.Module, "", "", "Standard.Encoding")));
        Assert.NotNull(graph.GetDefinition(new SymbolKey(SymbolKind.Function, "Standard.Encoding", "", "ToHex")));

        // Standard.Security declares error/union types alongside its externs
        var securityModule = workspace.GetAllModules().FirstOrDefault(m => m.Name == "Standard.Security");
        Assert.NotNull(securityModule);
    }

    // -------------------------------------------------------------------------
    // Targeted constructs the example corpus doesn't include
    // -------------------------------------------------------------------------

    private const string ImplementBlockModule = """
        module Cov.Impl

        trait Taxable {
          TaxBase: Decimal
        }

        shape Invoice : Taxable {
          NetAmount: Decimal

          implement Taxable {
            TaxBase = NetAmount
          }
        }
        """;

    [Fact]
    public void ImplementBlocks_MapTraitFieldsToOwnFields()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///impl.trulic", ImplementBlockModule);
        var graph = workspace.GetSymbolGraph();

        // The implement block references the trait, the trait's field, and the
        // shape's own field
        var traitRefs = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Cov.Impl", "", "Taxable"));
        Assert.True(traitRefs.Count >= 2, "trait referenced by `: Taxable` and by the implement block");

        var traitFieldRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Cov.Impl", "Taxable", "TaxBase"));
        Assert.NotEmpty(traitFieldRefs);

        var ownFieldRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Cov.Impl", "Invoice", "NetAmount"));
        Assert.NotEmpty(ownFieldRefs);
    }

    private const string ExpressionFormsModule = """
        module Cov.Exprs

        shape Box {
          Items: List<Integer>
          Label: String
        }

        pure Pick(box: Box, idx: Integer, flag: Boolean): Integer
        {
          let chosen = flag ? box.Items[idx] : 0
          let scaled = -chosen * 2
          let label = box.Label
          return chosen + scaled
        }

        pure Tags(box: Box): List<String>
        {
          return [box.Label, "fixed"]
        }
        """;

    [Fact]
    public void ExpressionForms_IfIndexUnaryListMemberAccess_AllProduceReferences()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///exprs.trulic", ExpressionFormsModule);
        var graph = workspace.GetSymbolGraph();

        // box parameter referenced in: if-branch index expr, member accesses, list literal
        var boxRefs = graph.GetReferences(new SymbolKey(SymbolKind.Local, "Cov.Exprs", "Pick", "box"));
        Assert.True(boxRefs.Count >= 2, $"box should be referenced multiple times, got {boxRefs.Count}");

        // Box.Items / Box.Label fields referenced through member access
        var itemsRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Cov.Exprs", "Box", "Items"));
        var labelRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Cov.Exprs", "Box", "Label"));
        Assert.NotEmpty(itemsRefs);
        Assert.True(labelRefs.Count >= 2, "Label referenced in Pick and in Tags");

        // let bindings are locals with definitions and references
        var chosenRefs = graph.GetReferences(new SymbolKey(SymbolKind.Local, "Cov.Exprs", "Pick", "chosen"));
        Assert.True(chosenRefs.Count >= 2, "chosen used in scaled and in the return");
    }

    private const string StatementFormsModule = """
        module Cov.Stmts

        error AccessError {
          Denied(Reason: String)
        }

        union Decision {
          Approved
          Rejected
        }

        contextual Decide(score: Integer, threshold: Integer): Decision
          rejects AccessError
        {
          if (score < 0) {
            reject AccessError.Denied("negative score")
          }
          if (score >= threshold) {
            return Decision.Approved
          }
          return Decision.Rejected
        }
        """;

    [Fact]
    public void StatementForms_IfStatementsAndRejects_ProduceReferences()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///stmts.trulic", StatementFormsModule);
        var graph = workspace.GetSymbolGraph();

        // The reject statement references the error variant qualified
        var deniedRefs = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Cov.Stmts", "AccessError", "Denied"));
        Assert.NotEmpty(deniedRefs);

        // Decision variants referenced via qualified returns inside if statements
        var approvedRefs = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Cov.Stmts", "Decision", "Approved"));
        var rejectedRefs = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Cov.Stmts", "Decision", "Rejected"));
        Assert.Single(approvedRefs);
        Assert.Single(rejectedRefs);

        // score referenced in both if conditions
        var scoreRefs = graph.GetReferences(new SymbolKey(SymbolKind.Local, "Cov.Stmts", "Decide", "score"));
        Assert.Equal(2, scoreRefs.Count);

        // The rejects clause references the error type
        var errorRefs = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Cov.Stmts", "", "AccessError"));
        Assert.True(errorRefs.Count >= 2, "AccessError referenced by rejects clause and reject statement qualifier");
    }

    private const string TagFieldsModule = """
        module Cov.Tags

        tag Owner {
          Team: String
        }

        @Owner(Team: "Payments")
        shape Ledger {
          Balance: Decimal
        }
        """;

    [Fact]
    public void TagsWithFields_ApplicationArgumentsReferenceTagFields()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///tags.trulic", TagFieldsModule);
        var graph = workspace.GetSymbolGraph();

        // The tag and its field are defined
        Assert.NotNull(graph.GetDefinition(new SymbolKey(SymbolKind.Tag, "Cov.Tags", "", "Owner")));
        Assert.NotNull(graph.GetDefinition(new SymbolKey(SymbolKind.Field, "Cov.Tags", "Owner", "Team")));

        // The application references the tag and its Team field
        var ownerRefs = graph.GetReferences(new SymbolKey(SymbolKind.Tag, "Cov.Tags", "", "Owner"));
        Assert.Contains(ownerRefs, r => r.Usage == UsageKind.TagUse);

        var teamRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Cov.Tags", "Owner", "Team"));
        Assert.NotEmpty(teamRefs);
    }

    private const string VerifyFormsModule = """
        module Cov.Verify

        error CalcError {
          Overflow(Limit: Integer)
        }

        pure Add(a: Integer, b: Integer): Integer
          rejects CalcError
          check a < 1000 rejects CalcError.Overflow(1000)
        {
          return a + b

          verify "happy path" {
            (1, 2) == 3
          }
          verify "rejection" {
            (2000, 1) rejects CalcError.Overflow
          }
        }
        """;

    [Fact]
    public void VerifyExpectations_RejectsClausesReferenceErrorVariants()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///verify.trulic", VerifyFormsModule);
        var graph = workspace.GetSymbolGraph();

        // CalcError.Overflow referenced from: the check's rejects expression and
        // the verify "rejects" expectation
        var overflowRefs = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Cov.Verify", "CalcError", "Overflow"));
        Assert.Equal(2, overflowRefs.Count);
        Assert.Contains(overflowRefs, r => r.Usage == UsageKind.InVerify);
    }
}
