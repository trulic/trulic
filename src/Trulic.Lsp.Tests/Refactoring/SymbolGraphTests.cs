using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// Tests for the workspace-wide symbol graph: every declaration (definition)
/// and every reference to it, with usage kinds, across all documents.
/// The graph is the shared engine behind References, Rename, Move, and Extract.
/// </summary>
public class SymbolGraphTests
{
    // Columns are 1-based and verified by hand against these sources; tests
    // assert exact (line, column, length) spans because rename rewrites text
    // by span — an off-by-one corrupts identifiers.

    private const string LibModule = """
        module Refs.Lib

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
        module Refs.App

        import Refs.Lib { Money, Discount }

        shape Cart {
          Total: Money
        }

        pure Checkout(cart: Cart): Money
        {
          return Discount(cart.Total, 0.1)
        }
        """;

    private const string StatesModule = """
        module Refs.States

        union Status {
          Draft
          Active
          Closed(Reason: String)
        }

        pure IsOpen(status: Status): Boolean
        {
          match status {
            Draft => return true
            Active => return true
            Closed(reason) => return false
          }
        }

        pure Close(status: Status): Status
        {
          return Status.Closed("done")
        }
        """;

    private const string GovernanceModule = """
        module Refs.Governance

        tag PII propagates
        tag Audited

        @Audited
        shape Person {
          @PII
          Email: String
          Name: String

          example Standard {
            Email: "a@example.com"
            Name: "Alice"
          }
        }

        pure Anonymize(person: Person): Person
        {
          return person with { Email: "" }

          verify "clears email" {
            (Person.Standard) is { Email: "" }
          }
        }
        """;

    private const string FulfillsModule = """
        module Refs.Specs

        pure Double(x: Integer): Integer
          fulfills("SPEC-001", "SPEC-002")
        {
          return x * 2

          verify "doubles" {
            (2) == 4
          }
        }

        pure Triple(x: Integer): Integer
          fulfills("SPEC-001")
        {
          return x * 3
        }
        """;

    // Subject fields referenced bare inside `is { … }` predicate items: `Total`
    // and `Items` must resolve to Order's fields (not vanish) so rename and
    // go-to-definition reach them.
    private const string PredicateModule = """
        module Refs.Pred

        shape Order {
          Total: Decimal
          Items: List<String>
        }

        pure Build(): Order
        {
          return Order { Total: 60.00, Items: ["widget"] }

          verify "constraints" {
            () is {
              Total > 50.00,
              Items.contains("widget"),
            }
          }
        }
        """;

    private static TrulicWorkspace CreateWorkspace(params (string Uri, string Content)[] docs)
    {
        var workspace = new TrulicWorkspace();
        foreach (var (uri, content) in docs)
            workspace.OpenDocument(uri, content);
        return workspace;
    }

    private static SymbolGraph BuildGraph(params (string Uri, string Content)[] docs) =>
        CreateWorkspace(docs).GetSymbolGraph();

    // -------------------------------------------------------------------------
    // Definitions: every declaration kind gets a definition with an exact
    // name span (not the keyword span)
    // -------------------------------------------------------------------------

    [Fact]
    public void Definition_TypeAlias_HasExactNameSpan()
    {
        var graph = BuildGraph(("file:///lib.trulic", LibModule));

        var key = new SymbolKey(SymbolKind.Type, "Refs.Lib", "", "Money");
        var def = graph.GetDefinition(key);

        Assert.NotNull(def);
        Assert.Equal("file:///lib.trulic", def.NameSpan.Uri);
        Assert.Equal(3, def.NameSpan.Line);
        Assert.Equal(6, def.NameSpan.Column);
        Assert.Equal(5, def.NameSpan.Length);
    }

    [Fact]
    public void Definition_Shape_HasExactNameSpan()
    {
        var graph = BuildGraph(("file:///lib.trulic", LibModule));

        var def = graph.GetDefinition(new SymbolKey(SymbolKind.Type, "Refs.Lib", "", "Item"));

        Assert.NotNull(def);
        Assert.Equal(5, def.NameSpan.Line);
        Assert.Equal(7, def.NameSpan.Column);
        Assert.Equal(4, def.NameSpan.Length);
    }

    [Fact]
    public void Definition_Function_HasExactNameSpan()
    {
        var graph = BuildGraph(("file:///lib.trulic", LibModule));

        var def = graph.GetDefinition(new SymbolKey(SymbolKind.Function, "Refs.Lib", "", "Discount"));

        Assert.NotNull(def);
        Assert.Equal(10, def.NameSpan.Line);
        Assert.Equal(6, def.NameSpan.Column);
        Assert.Equal(8, def.NameSpan.Length);
    }

    [Fact]
    public void Definition_Field_KeyedByContainerType()
    {
        var graph = BuildGraph(("file:///lib.trulic", LibModule));

        var def = graph.GetDefinition(new SymbolKey(SymbolKind.Field, "Refs.Lib", "Item", "Price"));

        Assert.NotNull(def);
        Assert.Equal(6, def.NameSpan.Line);
        Assert.Equal(3, def.NameSpan.Column);
        Assert.Equal(5, def.NameSpan.Length);
    }

    [Fact]
    public void Definition_Module_SpansDottedName()
    {
        var graph = BuildGraph(("file:///lib.trulic", LibModule));

        var def = graph.GetDefinition(new SymbolKey(SymbolKind.Module, "", "", "Refs.Lib"));

        Assert.NotNull(def);
        Assert.Equal(1, def.NameSpan.Line);
        Assert.Equal(8, def.NameSpan.Column);
        Assert.Equal(8, def.NameSpan.Length);
    }

    [Fact]
    public void Definition_UnionVariants_KeyedByContainerUnion()
    {
        var graph = BuildGraph(("file:///states.trulic", StatesModule));

        var draft = graph.GetDefinition(new SymbolKey(SymbolKind.Variant, "Refs.States", "Status", "Draft"));
        var closed = graph.GetDefinition(new SymbolKey(SymbolKind.Variant, "Refs.States", "Status", "Closed"));

        Assert.NotNull(draft);
        Assert.Equal(4, draft.NameSpan.Line);
        Assert.Equal(3, draft.NameSpan.Column);

        Assert.NotNull(closed);
        Assert.Equal(6, closed.NameSpan.Line);
        Assert.Equal(3, closed.NameSpan.Column);
        Assert.Equal(6, closed.NameSpan.Length);
    }

    [Fact]
    public void Definition_Tag_HasExactNameSpan()
    {
        var graph = BuildGraph(("file:///gov.trulic", GovernanceModule));

        var def = graph.GetDefinition(new SymbolKey(SymbolKind.Tag, "Refs.Governance", "", "PII"));

        Assert.NotNull(def);
        Assert.Equal(3, def.NameSpan.Line);
        Assert.Equal(5, def.NameSpan.Column);
        Assert.Equal(3, def.NameSpan.Length);
    }

    [Fact]
    public void Definition_Example_KeyedByContainerType()
    {
        var graph = BuildGraph(("file:///gov.trulic", GovernanceModule));

        var def = graph.GetDefinition(new SymbolKey(SymbolKind.Example, "Refs.Governance", "Person", "Standard"));

        Assert.NotNull(def);
        Assert.Equal(12, def.NameSpan.Line);
        Assert.Equal(11, def.NameSpan.Column);
        Assert.Equal(8, def.NameSpan.Length);
    }

    [Fact]
    public void Definition_FulfillsId_HasNoDefinition()
    {
        var graph = BuildGraph(("file:///specs.trulic", FulfillsModule));

        // Fulfills IDs are informational symbols: referenced but never defined
        var def = graph.GetDefinition(new SymbolKey(SymbolKind.FulfillsId, "", "", "SPEC-001"));

        Assert.Null(def);
    }

    // -------------------------------------------------------------------------
    // References: type positions
    // -------------------------------------------------------------------------

    [Fact]
    public void References_TypeAlias_AllTypePositions()
    {
        var graph = BuildGraph(("file:///lib.trulic", LibModule));

        var refs = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Refs.Lib", "", "Money"));

        // Line 6 (field), line 10 (param + return type)
        Assert.Equal(3, refs.Count);
        Assert.Equal(3, refs.Count(r => r.Usage == UsageKind.TypePosition));
        Assert.Contains(refs, r => r.Span.Line == 6 && r.Span.Column == 10);
        Assert.Contains(refs, r => r.Span.Line == 10 && r.Span.Column == 23);
        Assert.Contains(refs, r => r.Span.Line == 10 && r.Span.Column == 46);
    }

    [Fact]
    public void References_LocalAliasCall_BindsToTheAlias()
    {
        var graph = BuildGraph(("file:///alias-call.trulic", """
            module Refs.AliasCall
            type Marker: String
            pure Make(): Marker
            {
              return Marker("x")

              verify "marker" { () == Marker("x") }
            }
            """));

        var refs = graph.GetReferences(
            new SymbolKey(SymbolKind.Type, "Refs.AliasCall", "", "Marker"));

        Assert.Equal(3, refs.Count);
        Assert.Single(refs, reference => reference.Usage == UsageKind.ValuePosition);
        Assert.Single(refs, reference => reference.Usage == UsageKind.InVerify);
    }

    [Fact]
    public void References_LocalFunctionCall_WinsOverASameNamedAlias()
    {
        var graph = BuildGraph(("file:///alias-function-call.trulic", """
            module Refs.AliasFunctionCall
            type Marker: String
            pure Marker(value: String): String { return value }
            pure Use(): String { return Marker("x") }
            """));

        var aliasValues = graph.GetReferences(
                new SymbolKey(SymbolKind.Type, "Refs.AliasFunctionCall", "", "Marker"))
            .Where(reference => reference.Usage == UsageKind.ValuePosition)
            .ToList();
        var functionValues = graph.GetReferences(
                new SymbolKey(SymbolKind.Function, "Refs.AliasFunctionCall", "", "Marker"))
            .Where(reference => reference.Usage == UsageKind.ValuePosition)
            .ToList();

        Assert.Empty(aliasValues);
        Assert.Single(functionValues);
    }

    [Fact]
    public void References_BuiltInType_TrackedUnderBuiltinModule()
    {
        var graph = BuildGraph(("file:///lib.trulic", LibModule));

        var refs = graph.GetReferences(new SymbolKey(SymbolKind.Type, "builtin", "", "Decimal"));

        // Line 3 (alias base) and line 10 (rate param)
        Assert.Equal(2, refs.Count);
    }

    // -------------------------------------------------------------------------
    // References: cross-module binding
    // -------------------------------------------------------------------------

    [Fact]
    public void References_CrossModule_TypeBindsToDefiningModule()
    {
        var graph = BuildGraph(
            ("file:///lib.trulic", LibModule),
            ("file:///app.trulic", AppModule));

        var refs = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Refs.Lib", "", "Money"));

        // Lib: field + param + return = 3.
        // App: import list entry + Cart.Total field type + Checkout return type = 3.
        Assert.Equal(6, refs.Count);
        Assert.Equal(3, refs.Count(r => r.Span.Uri == "file:///app.trulic"));

        var importRef = refs.Single(r => r.Usage == UsageKind.Import);
        Assert.Equal("file:///app.trulic", importRef.Span.Uri);
        Assert.Equal(3, importRef.Span.Line);
    }

    [Fact]
    public void References_CrossModule_FunctionCallBindsToDefiningModule()
    {
        var graph = BuildGraph(
            ("file:///lib.trulic", LibModule),
            ("file:///app.trulic", AppModule));

        var refs = graph.GetReferences(new SymbolKey(SymbolKind.Function, "Refs.Lib", "", "Discount"));

        // Import list entry + call in Checkout
        Assert.Equal(2, refs.Count);
        Assert.Equal(1, refs.Count(r => r.Usage == UsageKind.Import));
        Assert.Equal(1, refs.Count(r => r.Usage == UsageKind.ValuePosition));

        var call = refs.Single(r => r.Usage == UsageKind.ValuePosition);
        Assert.Equal(11, call.Span.Line);
        Assert.Equal(10, call.Span.Column);
    }

    [Fact]
    public void References_Module_ImportStatementsReferenceIt()
    {
        var graph = BuildGraph(
            ("file:///lib.trulic", LibModule),
            ("file:///app.trulic", AppModule));

        var refs = graph.GetReferences(new SymbolKey(SymbolKind.Module, "", "", "Refs.Lib"));

        Assert.Single(refs);
        Assert.Equal(UsageKind.Import, refs[0].Usage);
        Assert.Equal("file:///app.trulic", refs[0].Span.Uri);
        Assert.Equal(3, refs[0].Span.Line);
        Assert.Equal(8, refs[0].Span.Column);
        Assert.Equal(8, refs[0].Span.Length);
    }

    // -------------------------------------------------------------------------
    // References: variants, patterns, qualified constructors
    // -------------------------------------------------------------------------

    [Fact]
    public void References_Variant_InMatchPattern_HasInPatternKind()
    {
        var graph = BuildGraph(("file:///states.trulic", StatesModule));

        var refs = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Refs.States", "Status", "Draft"));

        Assert.Single(refs);
        Assert.Equal(UsageKind.InPattern, refs[0].Usage);
        Assert.Equal(12, refs[0].Span.Line);
        Assert.Equal(5, refs[0].Span.Column);
    }

    [Fact]
    public void References_Variant_QualifiedConstructor_HasValuePositionKind()
    {
        var graph = BuildGraph(("file:///states.trulic", StatesModule));

        var refs = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Refs.States", "Status", "Closed"));

        // Pattern (line 14) + qualified constructor Status.Closed (line 21)
        Assert.Equal(2, refs.Count);
        Assert.Equal(1, refs.Count(r => r.Usage == UsageKind.InPattern));

        var ctor = refs.Single(r => r.Usage == UsageKind.ValuePosition);
        Assert.Equal(20, ctor.Span.Line);
        Assert.Equal(17, ctor.Span.Column);
        Assert.Equal(6, ctor.Span.Length);
    }

    [Fact]
    public void References_ExampleType_CountsItsHeadAndArguments()
    {
        // #700: `example One: Box<Money>` names the shape and the alias in type
        // position, so a rename of either reaches the annotation.
        var graph = BuildGraph(("file:///box.trulic", """
            module Refs.Box

            type Money: Decimal

            shape Box<T> {
              Payload: T

              example One: Box<Money> {
                Payload: 1.0
              }
            }
            """));

        var box = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Refs.Box", "", "Box"));
        var money = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Refs.Box", "", "Money"));

        var head = Assert.Single(box, r => r.Usage == UsageKind.TypePosition);
        Assert.Equal((8, 16, 3), (head.Span.Line, head.Span.Column, head.Span.Length));
        var argument = Assert.Single(money);
        Assert.Equal(UsageKind.TypePosition, argument.Usage);
        Assert.Equal((8, 20, 5), (argument.Span.Line, argument.Span.Column, argument.Span.Length));
    }

    [Fact]
    public void References_UnionType_QualifierInConstructorCounts()
    {
        var graph = BuildGraph(("file:///states.trulic", StatesModule));

        var refs = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Refs.States", "", "Status"));

        // Line 9:  pure IsOpen(status: Status): Boolean        -> 1 type position
        // Line 18: pure Close(status: Status): Status          -> 2 type positions
        // Line 20: return Status.Closed("done") qualifier      -> 1 value position
        Assert.Equal(4, refs.Count);
        Assert.Equal(3, refs.Count(r => r.Usage == UsageKind.TypePosition));
        Assert.Equal(1, refs.Count(r => r.Usage == UsageKind.ValuePosition));
    }

    // -------------------------------------------------------------------------
    // References: fields, with-expressions, member access, examples
    // -------------------------------------------------------------------------

    [Fact]
    public void References_Field_MemberAccessOnTypedParameter()
    {
        var graph = BuildGraph(
            ("file:///lib.trulic", LibModule),
            ("file:///app.trulic", AppModule));

        var refs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Refs.App", "Cart", "Total"));

        // cart.Total in Checkout body
        Assert.Single(refs);
        Assert.Equal(UsageKind.ValuePosition, refs[0].Usage);
        Assert.Equal(11, refs[0].Span.Line);
        Assert.Equal(24, refs[0].Span.Column);
    }

    [Fact]
    public void References_Field_InWithExpression_HasInWithKind()
    {
        var graph = BuildGraph(("file:///gov.trulic", GovernanceModule));

        var refs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Refs.Governance", "Person", "Email"));

        // Email refs: example assignment (line 13), verify pattern field (line 20),
        // with-expression (line 23)
        Assert.Equal(3, refs.Count);
        Assert.Equal(1, refs.Count(r => r.Usage == UsageKind.InWith));

        var withRef = refs.Single(r => r.Usage == UsageKind.InWith);
        Assert.Equal(20, withRef.Span.Line);
    }

    [Fact]
    public void References_Example_QualifiedReferenceInVerify()
    {
        var graph = BuildGraph(("file:///gov.trulic", GovernanceModule));

        var refs = graph.GetReferences(new SymbolKey(SymbolKind.Example, "Refs.Governance", "Person", "Standard"));

        // (Person.Standard) in the verify block
        Assert.Single(refs);
        Assert.Equal(UsageKind.InVerify, refs[0].Usage);
        Assert.Equal(23, refs[0].Span.Line);
    }

    [Fact]
    public void References_Field_InVerifyPredicate_RootsSubjectMembers()
    {
        var graph = BuildGraph(("file:///pred.trulic", PredicateModule));

        var totalRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Refs.Pred", "Order", "Total"));
        var itemsRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Refs.Pred", "Order", "Items"));

        // `Total` (bare, line 14) and `Items` (call head, line 15) each resolve to
        // the subject field exactly once, classified as a verify usage.
        var totalInVerify = totalRefs.Where(r => r.Usage == UsageKind.InVerify).ToList();
        var itemsInVerify = itemsRefs.Where(r => r.Usage == UsageKind.InVerify).ToList();

        Assert.Single(totalInVerify);
        Assert.Equal(14, totalInVerify[0].Span.Line);
        Assert.Single(itemsInVerify);
        Assert.Equal(15, itemsInVerify[0].Span.Line);
    }

    [Fact]
    public void References_Field_InVerifyPredicate_WinsOverCollidingTypeName()
    {
        // A subject field whose name collides with a type (`Priority` field vs
        // `Priority` union; `Flags` field vs `Flags` shape) must still resolve as
        // the subject field inside a predicate — mirroring codegen's
        // RootSubjectMembers precedence — so rename/go-to-def target the field,
        // not the type. Bare (`Priority`) and dotted-head (`Flags.Level`) forms
        // are both exercised.
        var graph = BuildGraph(("file:///collide.trulic", """
            module Refs.Collide

            union Priority {
              Low
              High
            }

            shape Flags {
              Level: Integer
            }

            shape Account {
              Priority: Integer
              Flags: Flags
            }

            pure Build(): Account
            {
              return Account { Priority: 1, Flags: Flags { Level: 1 } }

              verify "constraints" {
                () is {
                  Priority > 0,
                  Flags.Level > 0,
                }
              }
            }
            """));

        var priorityInVerify = graph
            .GetReferences(new SymbolKey(SymbolKind.Field, "Refs.Collide", "Account", "Priority"))
            .Where(r => r.Usage == UsageKind.InVerify).ToList();
        var flagsInVerify = graph
            .GetReferences(new SymbolKey(SymbolKind.Field, "Refs.Collide", "Account", "Flags"))
            .Where(r => r.Usage == UsageKind.InVerify).ToList();

        // The bare `Priority` (line 23, colliding with the union) and the dotted
        // `Flags` head (line 24, colliding with the shape) each record exactly
        // one verify-usage field reference rather than a type reference.
        Assert.Single(priorityInVerify);
        Assert.Equal(23, priorityInVerify[0].Span.Line);
        Assert.Single(flagsInVerify);
        Assert.Equal(24, flagsInVerify[0].Span.Line);
    }

    // A binder starts lowercase (#1241, D16), so the nested binder is the
    // field's spelling less its case, and its read is no field reference.
    [Fact]
    public void References_Field_InVerifyPredicate_NestedPatternBindingShadowsField()
    {
        var graph = BuildGraph(("file:///nested-shadow.trulic", """
            module Refs.NestedShadow

            shape Account {
              Priority: Integer
            }

            pure Build(value: Option<Option<Integer>>): Account
            {
              return Account { Priority: 1 }

              verify "nested shadow" {
                () is {
                  match value {
                    Some(Some(priority)) => priority > 0
                    None => true
                  },
                }
              }
            }
            """));

        var priorityInVerify = graph
            .GetReferences(new SymbolKey(
                SymbolKind.Field, "Refs.NestedShadow", "Account", "Priority"))
            .Where(reference => reference.Usage == UsageKind.InVerify)
            .ToList();

        Assert.Empty(priorityInVerify);
    }

    [Fact]
    public void References_Field_InVerifyPredicate_WinsOverEnclosingFunctionParameter()
    {
        var graph = BuildGraph(("file:///parameter-collision.trulic", """
            module Refs.ParameterCollision

            shape Account {
              Priority: Integer
            }

            pure Build(Priority: Integer): Account
            {
              return Account { Priority: Priority }

              verify "result field" {
                (Priority) is { Priority: > 0 }
              }
            }
            """));

        var fieldReferences = graph
            .GetReferences(new SymbolKey(
                SymbolKind.Field, "Refs.ParameterCollision", "Account", "Priority"))
            .Where(reference => reference.Usage == UsageKind.InVerify)
            .ToList();

        var parameterReferences = graph
            .GetReferences(new SymbolKey(
                SymbolKind.Local, "Refs.ParameterCollision", "Build", "Priority"))
            .Where(reference => reference.Span.Line == 12)
            .ToList();

        Assert.Single(fieldReferences);
        Assert.Equal(12, fieldReferences[0].Span.Line);
        Assert.Equal(21, fieldReferences[0].Span.Column);
        var inputReference = Assert.Single(parameterReferences);
        Assert.Equal(6, inputReference.Span.Column);
    }

    // An alias's `Value` over a record reaches the record's fields (#1353).
    [Fact]
    public void References_Field_InVerifyPredicate_ThroughAnAliasValue()
    {
        var graph = BuildGraph(("file:///alias-value.trulic", """
            module Refs.AliasValue

            shape Box {
              Price: Integer
            }

            type Wrapped: Box

            pure Make(): Wrapped
            {
              return Box { Price: 1 }

              verify "through the alias" {
                () is { Value.Price: > 0 }
              }
            }
            """));

        var priceInVerify = graph
            .GetReferences(new SymbolKey(SymbolKind.Field, "Refs.AliasValue", "Box", "Price"))
            .Where(reference => reference.Usage == UsageKind.InVerify)
            .ToList();

        var reference = Assert.Single(priceInVerify);
        Assert.Equal(14, reference.Span.Line);
    }

    // A built-in member (`Text`) is no reference to a function or a
    // parameter that shares its name (#1353).
    [Fact]
    public void References_VerifyPredicate_ABuiltInMemberIsNoReferenceToItsNamesake()
    {
        var graph = BuildGraph(("file:///member-namesake.trulic", """
            module Refs.MemberNamesake

            pure Text(n: Integer): String {
              return "x"
            }

            pure Keep(Length: String): String
            {
              let shown = Text(1)
              return Length

              verify "members" {
                ("ab") is { Text: == "ab", Length: >= 2 }
              }
            }
            """));

        var function = graph.GetReferences(new SymbolKey(SymbolKind.Function, "Refs.MemberNamesake", "", "Text"));
        var parameter = graph.GetReferences(new SymbolKey(SymbolKind.Local, "Refs.MemberNamesake", "Keep", "Length"));

        // The keys are right: the reads in the body are references.
        Assert.Contains(function, reference => reference.Span.Line == 9);
        Assert.Contains(parameter, reference => reference.Span.Line == 10);
        Assert.DoesNotContain(function, reference => reference.Span.Line == 13);
        Assert.DoesNotContain(parameter, reference => reference.Span.Line == 13);
    }

    [Fact]
    public void References_VerifyPredicate_DistinguishesFunctionCallFromSameNamedFieldValue()
    {
        var graph = BuildGraph(("file:///call-collision.trulic", """
            module Refs.CallCollision

            shape Account {
              Ready: Boolean
            }

            pure Ready(): Boolean {
              return true
            }

            pure Build(): Account
            {
              return Account { Ready: true }

              verify "call and value" {
                () is {
                  Ready(),
                  Ready,
                }
              }
            }
            """));

        var functionReferences = graph
            .GetReferences(new SymbolKey(
                SymbolKind.Function, "Refs.CallCollision", "", "Ready"))
            .Where(reference => reference.Usage == UsageKind.InVerify)
            .ToList();
        var fieldReferences = graph
            .GetReferences(new SymbolKey(
                SymbolKind.Field, "Refs.CallCollision", "Account", "Ready"))
            .Where(reference => reference.Usage == UsageKind.InVerify)
            .ToList();

        var functionReference = Assert.Single(functionReferences);
        Assert.Equal(17, functionReference.Span.Line);
        var fieldReference = Assert.Single(fieldReferences);
        Assert.Equal(18, fieldReference.Span.Line);
    }

    // A binder starts lowercase (#1241, D16), so the pattern local is the
    // colliding names' spelling less its case, and each read of it is the
    // local's, never the field's, the function's or the type's.
    [Theory]
    [InlineData("Some(ready)", "ready")]
    [InlineData("Some(ready)", "ready()")]
    [InlineData("Some(ready)", "ready.Level")]
    [InlineData("Some(Some(ready))", "ready")]
    [InlineData("Some(Some(ready))", "ready()")]
    [InlineData("Some(Some(ready))", "ready.Level")]
    public void References_VerifyPredicate_PatternLocalWinsEveryCollidingNameClass(
        string pattern,
        string use)
    {
        var graph = BuildGraph(("file:///pattern-local-collision.trulic", $$"""
            module Refs.PatternLocalCollision

            shape Ready {
              Level: Boolean
            }

            shape Account {
              Ready: Ready
            }

            pure Ready(): Boolean { return true }

            pure Build(value: Option<Option<Ready>>): Account
            {
              return Account { Ready: Ready { Level: true } }

              verify "pattern local" {
                () is {
                  match value {
                    {{pattern}} => {{use}}
                    _ => false
                  },
                }
              }
            }
            """));

        var localKey = new SymbolKey(
            SymbolKind.Local, "Refs.PatternLocalCollision", "Build", "ready");
        var definition = graph.GetDefinition(localKey);
        Assert.NotNull(definition);
        Assert.Equal((20, pattern.LastIndexOf("ready", StringComparison.Ordinal) + 9, 5),
            (definition.NameSpan.Line, definition.NameSpan.Column, definition.NameSpan.Length));

        var reference = Assert.Single(graph.GetReferences(localKey));
        Assert.Equal(UsageKind.InVerify, reference.Usage);
        var useColumn = pattern.Length + 13;
        Assert.Equal((20, useColumn, 5),
            (reference.Span.Line, reference.Span.Column, reference.Span.Length));
        Assert.Equal(localKey, graph.FindSymbolAt(reference.Span.Uri, 20, useColumn));

        var collisions = new[]
        {
            new SymbolKey(SymbolKind.Field, "Refs.PatternLocalCollision", "Account", "Ready"),
            new SymbolKey(SymbolKind.Function, "Refs.PatternLocalCollision", "", "Ready"),
            new SymbolKey(SymbolKind.Type, "Refs.PatternLocalCollision", "", "Ready"),
        };
        Assert.All(collisions, key => Assert.DoesNotContain(
            graph.GetReferences(key), candidate => candidate.Span.Line == 17));
    }

    // -------------------------------------------------------------------------
    // References: tags
    // -------------------------------------------------------------------------

    [Fact]
    public void References_Tag_ApplicationsOnShapeAndField()
    {
        var graph = BuildGraph(("file:///gov.trulic", GovernanceModule));

        var piiRefs = graph.GetReferences(new SymbolKey(SymbolKind.Tag, "Refs.Governance", "", "PII"));
        var auditedRefs = graph.GetReferences(new SymbolKey(SymbolKind.Tag, "Refs.Governance", "", "Audited"));

        Assert.Single(piiRefs);
        Assert.Equal(UsageKind.TagUse, piiRefs[0].Usage);
        Assert.Equal(8, piiRefs[0].Span.Line);

        Assert.Single(auditedRefs);
        Assert.Equal(UsageKind.TagUse, auditedRefs[0].Usage);
        Assert.Equal(6, auditedRefs[0].Span.Line);
    }

    [Fact]
    public void References_ImportedDestinationIncludesTheBareName()
    {
        var graph = BuildGraph(("file:///policy.trulic", "module Policy\ntag Public"),
            ("file:///app.trulic", "module App\nimport Policy\ntag Contact propagates blocks [Public]"));
        var use = Assert.Single(graph.GetReferences(new SymbolKey(SymbolKind.Tag, "Policy", "", "Public")));
        Assert.Equal((UsageKind.TagUse, 3, 32), (use.Usage, use.Span.Line, use.Span.Column));
    }

    [Fact]
    public void References_Tag_OnReturnTypeAndVariantField_Found()
    {
        // #117: tags applied on a function's return type and on union/error
        // variant fields must participate in find-references (and therefore
        // rename) — a missed reference produces broken code on rename.
        var graph = BuildGraph(("file:///declass.trulic", """
            module Refs.Declass

            tag PII propagates
            tag Public

            union AuditEvent {
              UserSeen(@PII Email: String)
            }

            pure Anonymize(input: @PII String): @Public String
            {
              return "REDACTED"
            }
            """));

        var publicRefs = graph.GetReferences(new SymbolKey(SymbolKind.Tag, "Refs.Declass", "", "Public"));
        var publicRef = Assert.Single(publicRefs);
        Assert.Equal(UsageKind.TagUse, publicRef.Usage);
        // `): @Public String` on the function signature line.
        Assert.Equal(10, publicRef.Span.Line);

        var piiRefs = graph.GetReferences(new SymbolKey(SymbolKind.Tag, "Refs.Declass", "", "PII"));
        // Param application + variant-field application.
        Assert.Equal(2, piiRefs.Count);
        Assert.All(piiRefs, r => Assert.Equal(UsageKind.TagUse, r.Usage));
    }

    // -------------------------------------------------------------------------
    // References: fulfills IDs (informational, definition-less)
    // -------------------------------------------------------------------------

    [Fact]
    public void References_FulfillsId_GroupsAcrossDeclarations()
    {
        var graph = BuildGraph(("file:///specs.trulic", FulfillsModule));

        var spec1 = graph.GetReferences(new SymbolKey(SymbolKind.FulfillsId, "", "", "SPEC-001"));
        var spec2 = graph.GetReferences(new SymbolKey(SymbolKind.FulfillsId, "", "", "SPEC-002"));

        // SPEC-001 is fulfilled by both Double and Triple
        Assert.Equal(2, spec1.Count);
        Assert.Equal(2, spec1.Count(r => r.Usage == UsageKind.Fulfills));
        Assert.Contains(spec1, r => r.Span.Line == 4);
        Assert.Contains(spec1, r => r.Span.Line == 14);

        Assert.Single(spec2);
        Assert.Equal(4, spec2[0].Span.Line);
    }

    [Fact]
    public void References_FulfillsId_OnAVerifyHeader_ResolvesToTheReference()
    {
        var graph = BuildGraph(("file:///verify-specs.trulic", """
            module Refs.VerifySpecs

            pure Double(x: Integer): Integer
            {
              return x * 2

              verify "doubles" fulfills("SPEC-001", "SPEC-002") {
                (2) == 4
              }
            }
            """));

        var spec1 = Assert.Single(graph.GetReferences(new SymbolKey(SymbolKind.FulfillsId, "", "", "SPEC-001")));
        var spec2 = Assert.Single(graph.GetReferences(new SymbolKey(SymbolKind.FulfillsId, "", "", "SPEC-002")));
        Assert.Equal(UsageKind.Fulfills, spec1.Usage);
        Assert.Equal(7, spec1.Span.Line);
        Assert.Equal(7, spec2.Span.Line);
        Assert.True(spec2.Span.Column > spec1.Span.Column);
    }

    // -------------------------------------------------------------------------
    // References: locals (parameters, let bindings)
    // -------------------------------------------------------------------------

    [Fact]
    public void References_Parameter_ReferencedInBody()
    {
        var graph = BuildGraph(("file:///lib.trulic", LibModule));

        var refs = graph.GetReferences(
            new SymbolKey(SymbolKind.Local, "Refs.Lib", "Discount", "amount"));

        Assert.Single(refs);
        Assert.Equal(12, refs[0].Span.Line);
        Assert.Equal(10, refs[0].Span.Column);
    }

    /// <summary>
    /// The handling form's success binding (language reference §4.2) is a
    /// local of the arm: it has a definition at the pattern, and the arm's
    /// reads are its references, so go-to-definition and rename reach it.
    /// </summary>
    [Fact]
    public void References_HandlingFormSuccessBinding_IsALocal()
    {
        const string source = """
            module Refs.Handling

            error MathError {
              DivideByZero
            }

            pure Predecessor(n: Integer): Integer
              rejects MathError
              check n > 0 rejects MathError.DivideByZero
            {
              return n - 1
            }

            pure PredecessorOr(n: Integer): Integer
            {
              return match Predecessor(n) {
                DivideByZero => -1
                previous when previous > 2 => previous
                _ => 0
              }
            }
            """;
        var graph = BuildGraph(("file:///handling.trulic", source));
        var key = new SymbolKey(SymbolKind.Local, "Refs.Handling", "PredecessorOr", "previous");

        var definition = graph.GetDefinition(key);
        Assert.NotNull(definition);
        Assert.Equal(18, definition!.NameSpan.Line);
        Assert.Equal(5, definition.NameSpan.Column);

        var refs = graph.GetReferences(key);
        Assert.Equal(2, refs.Count);
        Assert.All(refs, r => Assert.Equal(18, r.Span.Line));
        Assert.Equal([19, 35], refs.Select(r => r.Span.Column).OrderBy(c => c).ToArray());
    }

    private const string HandlingKindsModule = """
        module Refs.Kinds

        shape Box {
          Size: Integer
        }

        error Fault {
          Empty
          Bad(Item: Box)
        }

        pure Take(n: Integer): Integer
          rejects Fault
          check n > 0 rejects Fault.Empty
        {
          return n
        }

        pure TakeOr(n: Integer): Integer
        {
          return match Take(n) {
            Empty => 0
            Bad(item) => item.Size
            taken => taken
          }
        }
        """;

    /// <summary>
    /// A kind arm of the handling form names a variant of the callee's error
    /// union, not of the success type, so a bare kind reaches the variant's
    /// declaration.
    /// </summary>
    [Fact]
    public void References_HandlingFormKindArm_ReachesTheErrorVariant()
    {
        var graph = BuildGraph(("file:///kinds.trulic", HandlingKindsModule));

        var empty = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Refs.Kinds", "Fault", "Empty"));
        Assert.Contains(empty, r => r.Span.Line == 22 && r.Span.Column == 5);
        var bad = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Refs.Kinds", "Fault", "Bad"));
        Assert.Contains(bad, r => r.Span.Line == 23 && r.Span.Column == 5);
    }

    /// <summary>
    /// A kind's payload binding has the payload field's declared type, so a
    /// member read through it resolves to the field.
    /// </summary>
    [Fact]
    public void References_HandlingFormPayloadLocal_ResolvesItsMembers()
    {
        var graph = BuildGraph(("file:///kinds.trulic", HandlingKindsModule));

        var size = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Refs.Kinds", "Box", "Size"));
        Assert.Contains(size, r => r.Span.Line == 23 && r.Span.Column == 23);
    }

    /// <summary>
    /// The same typing for the qualified and the named-record spellings of a
    /// kind's payload.
    /// </summary>
    [Theory]
    [InlineData("Fault.Bad(item) => item.Size", 29)]
    [InlineData("Bad { Item: item } => item.Size", 32)]
    public void References_HandlingFormPayloadLocal_ResolvesItsMembers_InEverySpelling(string arm, int column)
    {
        var source = HandlingKindsModule.Replace("Bad(item) => item.Size", arm, StringComparison.Ordinal);
        Assert.Contains(arm, source, StringComparison.Ordinal);
        var graph = BuildGraph(("file:///kinds.trulic", source));

        var size = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Refs.Kinds", "Box", "Size"));
        Assert.Contains(size, r => r.Span.Line == 23 && r.Span.Column == column);
    }

    private const string HandlingLibraryModule = """
        module Refs.HfLib

        error Fault {
          Empty
          Bad(Why: String)
        }

        pure Take(n: Integer): Integer
          rejects Fault
          check n > 0 rejects Fault.Empty
        {
          return n
        }
        """;

    /// <summary>
    /// A kind spelled through an import that names only the callee reaches
    /// the callee's variant, in the positional and the named-record spelling,
    /// also beside a local union of the error union's name, which the arm
    /// does not reference.
    /// </summary>
    [Theory]
    [InlineData("L.Fault.Bad(why) => why.Length", false)]
    [InlineData("L.Fault.Bad { Why: why } => why.Length", false)]
    [InlineData("L.Fault.Bad(why) => why.Length", true)]
    [InlineData("L.Fault.Bad { Why: why } => why.Length", true)]
    public void References_HandlingFormQualifiedKind_UnderASelectiveImport_ReachesTheCalleesVariant(
        string arm, bool localUnion)
    {
        var local = localUnion ? "error Fault {\n  Empty\n  Bad(Why: Integer)\n}\n\n" : "";
        var app = $$"""
            module Refs.HfApp

            import Refs.HfLib as L { Take }

            {{local}}pure TakeOr(n: Integer): Integer
            {
              return match L.Take(n) {
                L.Fault.Empty => 0
                {{arm}}
                taken => taken
              }
            }
            """;
        var graph = BuildGraph(("file:///hflib.trulic", HandlingLibraryModule), ("file:///hfapp.trulic", app));
        var lines = app.Split('\n');
        var armLine = Array.FindIndex(lines, l => l.Contains(arm, StringComparison.Ordinal)) + 1;
        var emptyLine = Array.FindIndex(lines, l => l.Contains("L.Fault.Empty", StringComparison.Ordinal)) + 1;
        var badColumn = lines[armLine - 1].IndexOf("Bad", StringComparison.Ordinal) + 1;
        var emptyColumn = lines[emptyLine - 1].IndexOf("Empty", StringComparison.Ordinal) + 1;

        var bad = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Refs.HfLib", "Fault", "Bad"));
        Assert.Contains(bad, r => r.Span.Uri == "file:///hfapp.trulic" && r.Span.Line == armLine && r.Span.Column == badColumn);
        var empty = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Refs.HfLib", "Fault", "Empty"));
        Assert.Contains(empty, r => r.Span.Uri == "file:///hfapp.trulic" && r.Span.Line == emptyLine && r.Span.Column == emptyColumn);
        var faultColumn = lines[armLine - 1].IndexOf("Fault", StringComparison.Ordinal) + 1;
        var fault = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Refs.HfLib", "", "Fault"));
        Assert.Contains(fault, r => r.Span.Uri == "file:///hfapp.trulic" && r.Span.Line == armLine && r.Span.Column == faultColumn);
        if (localUnion)
        {
            var localBad = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Refs.HfApp", "Fault", "Bad"));
            Assert.DoesNotContain(localBad, r => r.Span.Uri == "file:///hfapp.trulic" && r.Span.Line == armLine);
        }
    }

    private const string CardsLibraryModule = """
        module Refs.Cards

        error Miss {
          Absent
        }

        shape Holder {
          Name: String
        }

        shape Card {
          Label: String
          Owner: Holder
        }

        union Fig {
          Circle(Of: Holder)
        }

        pure Find(n: Integer): Card
          rejects Miss
          check n > 0 rejects Miss.Absent
        {
          return Card { Label: "visa", Owner: Holder { Name: "a" } }
        }

        pure Make(n: Integer): Card
        {
          return Card { Label: "visa", Owner: Holder { Name: "a" } }
        }

        pure Draw(n: Integer): Fig
        {
          return Fig.Circle(Holder { Name: "a" })
        }

        type Purse: Card

        pure Pick(n: Integer): Purse
        {
          return Card { Label: "visa", Owner: Holder { Name: "a" } }
        }
        """;

    /// <summary>
    /// A local typed from a module this one does not import (a handling form's
    /// success binding, a <c>let</c> of a call, a payload of the call's union,
    /// and a field read through one of them) resolves its fields where its type
    /// is declared, also beside same-named types of this module, which it does
    /// not reference.
    /// </summary>
    [Theory]
    [InlineData("return match Find(n) {\n    Absent => \"none\"\n    c => c.Label\n  };", "Card", "Label")]
    [InlineData("let d = Make(n);\n  return d.Label;", "Card", "Label")]
    [InlineData("let d = Cards.Make(n);\n  return d.Label;", "Card", "Label")]
    [InlineData("return match n.Find() {\n    Absent => \"none\"\n    c => c.Label\n  };", "Card", "Label")]
    [InlineData("let d = Make(n);\n  return d.Owner.Name;", "Holder", "Name")]
    [InlineData("return match Draw(n) {\n    Circle(h) => h.Name\n  };", "Holder", "Name")]
    [InlineData("return match Draw(n) {\n    Circle { Of: h } => h.Name\n  };", "Holder", "Name")]
    [InlineData("return match Find(n) {\n    Absent => \"none\"\n    c => c.Owner.Name\n  };", "Holder", "Name")]
    [InlineData("let d = Pick(n);\n  return d.Label;", "Card", "Label")]
    [InlineData("let d = Pick(n);\n  return d.Owner.Name;", "Holder", "Name")]
    public void References_ALocalTypedFromAnUnimportedModule_ReachTheDeclaringModulesField(
        string body, string type, string field)
    {
        var app = $$"""
            module Refs.Wallet

            import Refs.Cards { Find, Make, Draw, Pick }

            shape Holder {
              Name: String
            }

            shape Card {
              Label: String
              Owner: Holder
            }

            pure Shown(n: Integer): String
            {
              {{body}}
            }
            """;
        var graph = BuildGraph(("file:///cards.trulic", CardsLibraryModule), ("file:///wallet.trulic", app));
        var lines = app.Split('\n');
        var line = Array.FindLastIndex(lines, l => l.Contains("." + field, StringComparison.Ordinal)) + 1;
        var column = lines[line - 1].LastIndexOf("." + field, StringComparison.Ordinal) + 2;

        var foreign = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Refs.Cards", type, field));
        Assert.Contains(foreign, r => r.Span.Uri == "file:///wallet.trulic" && r.Span.Line == line && r.Span.Column == column);
        var local = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Refs.Wallet", type, field));
        Assert.DoesNotContain(local, r => r.Span.Uri == "file:///wallet.trulic" && r.Span.Line == line);
    }

    // -------------------------------------------------------------------------
    // Verify context
    // -------------------------------------------------------------------------

    [Fact]
    public void References_InsideVerifyBlock_HaveInVerifyKind()
    {
        var graph = BuildGraph(("file:///gov.trulic", GovernanceModule));

        // Person.Standard example reference and Email pattern field both sit
        // inside the verify block of Anonymize
        var exampleRefs = graph.GetReferences(
            new SymbolKey(SymbolKind.Example, "Refs.Governance", "Person", "Standard"));
        var fieldRefs = graph.GetReferences(
            new SymbolKey(SymbolKind.Field, "Refs.Governance", "Person", "Email"));

        Assert.All(exampleRefs, r => Assert.Equal(UsageKind.InVerify, r.Usage));
        Assert.Contains(fieldRefs, r => r.Usage == UsageKind.InVerify && r.Span.Line == 23);
    }

    [Fact]
    public void References_InsideAliasVerifyBlock_AreIndexed()
    {
        var graph = BuildGraph(("file:///alias.trulic", """
            module Refs.Alias

            error BoundaryError { TooSmall }
            type Bounded: Integer
              check value > 0 rejects BoundaryError.TooSmall
              verify "boundary" { (0) rejects BoundaryError.TooSmall }
            """));

        var refs = graph.GetReferences(
            new SymbolKey(SymbolKind.Variant, "Refs.Alias", "BoundaryError", "TooSmall"));

        Assert.Equal(2, refs.Count);
        Assert.Contains(refs, r => r.Usage == UsageKind.InVerify && r.Span.Line == 6);
    }

    // -------------------------------------------------------------------------
    // Position lookup: FindSymbolAt
    // -------------------------------------------------------------------------

    [Fact]
    public void FindSymbolAt_OnDefinitionName_ReturnsKey()
    {
        var graph = BuildGraph(("file:///lib.trulic", LibModule));

        // "Money" in "type Money: Decimal" (line 3, col 6-10)
        var key = graph.FindSymbolAt("file:///lib.trulic", 3, 8);

        Assert.NotNull(key);
        Assert.Equal(SymbolKind.Type, key.Kind);
        Assert.Equal("Money", key.Name);
        Assert.Equal("Refs.Lib", key.Module);
    }

    [Fact]
    public void FindSymbolAt_OnReference_ReturnsKey()
    {
        var graph = BuildGraph(
            ("file:///lib.trulic", LibModule),
            ("file:///app.trulic", AppModule));

        // "Money" in "  Total: Money" of app.trulic (line 6, col 10)
        var key = graph.FindSymbolAt("file:///app.trulic", 6, 12);

        Assert.NotNull(key);
        Assert.Equal(SymbolKind.Type, key.Kind);
        Assert.Equal("Money", key.Name);
        Assert.Equal("Refs.Lib", key.Module);
    }

    [Fact]
    public void FindSymbolAt_OnFulfillsString_ReturnsFulfillsKey()
    {
        var graph = BuildGraph(("file:///specs.trulic", FulfillsModule));

        // "SPEC-001" string literal on line 4
        var key = graph.FindSymbolAt("file:///specs.trulic", 4, 14);

        Assert.NotNull(key);
        Assert.Equal(SymbolKind.FulfillsId, key.Kind);
        Assert.Equal("SPEC-001", key.Name);
    }

    [Fact]
    public void FindSymbolAt_OnKeyword_ReturnsNull()
    {
        var graph = BuildGraph(("file:///lib.trulic", LibModule));

        // "type" keyword on line 3, col 1
        Assert.Null(graph.FindSymbolAt("file:///lib.trulic", 3, 2));
    }

    [Fact]
    public void FindSymbolAt_OnWhitespace_ReturnsNull()
    {
        var graph = BuildGraph(("file:///lib.trulic", LibModule));

        Assert.Null(graph.FindSymbolAt("file:///lib.trulic", 2, 1));
    }

    // -------------------------------------------------------------------------
    // Usage kind full mapping: a single source exercising every kind, with
    // exact counts per kind (existence checks alone can hide mis-mapping)
    // -------------------------------------------------------------------------

    [Fact]
    public void UsageKinds_FullMapping_ExactCountsPerKind()
    {
        var graph = BuildGraph(
            ("file:///lib.trulic", LibModule),
            ("file:///app.trulic", AppModule),
            ("file:///states.trulic", StatesModule),
            ("file:///gov.trulic", GovernanceModule),
            ("file:///specs.trulic", FulfillsModule));

        var allRefs = graph.AllReferences.ToList();
        var byKind = allRefs
            .GroupBy(r => r.Usage)
            .ToDictionary(g => g.Key, g => g.Count());

        // Every usage kind the issue names must appear in this corpus
        Assert.True(byKind.ContainsKey(UsageKind.TypePosition), "no TypePosition refs");
        Assert.True(byKind.ContainsKey(UsageKind.ValuePosition), "no ValuePosition refs");
        Assert.True(byKind.ContainsKey(UsageKind.InVerify), "no InVerify refs");
        Assert.True(byKind.ContainsKey(UsageKind.InWith), "no InWith refs");
        Assert.True(byKind.ContainsKey(UsageKind.InPattern), "no InPattern refs");
        Assert.True(byKind.ContainsKey(UsageKind.Import), "no Import refs");
        Assert.True(byKind.ContainsKey(UsageKind.TagUse), "no TagUse refs");
        Assert.True(byKind.ContainsKey(UsageKind.Fulfills), "no Fulfills refs");

        // Definition is never a reference usage: definitions live in
        // GetDefinition, not GetReferences
        Assert.False(byKind.ContainsKey(UsageKind.Definition));

        // Exact counts for the kinds that are easy to mis-map
        Assert.Equal(3, byKind[UsageKind.InPattern]);   // Draft, Active, Closed patterns
        Assert.Equal(2, byKind[UsageKind.TagUse]);      // @Audited, @PII
        Assert.Equal(3, byKind[UsageKind.Fulfills]);    // SPEC-001 x2, SPEC-002 x1
        Assert.Equal(3, byKind[UsageKind.Import]);      // Refs.Lib module + Money + Discount
    }

    // -------------------------------------------------------------------------
    // Incrementality: graph refreshes when documents change
    // -------------------------------------------------------------------------

    [Fact]
    public void GetSymbolGraph_SameInstanceUntilDocumentChanges()
    {
        var workspace = CreateWorkspace(("file:///lib.trulic", LibModule));

        var graph1 = workspace.GetSymbolGraph();
        var graph2 = workspace.GetSymbolGraph();
        Assert.Same(graph1, graph2);

        workspace.UpdateDocument("file:///lib.trulic", LibModule + "\n");
        var graph3 = workspace.GetSymbolGraph();
        Assert.NotSame(graph1, graph3);
    }

    [Fact]
    public void UpdateDocument_GraphReflectsNewContent()
    {
        var workspace = CreateWorkspace(("file:///lib.trulic", LibModule));

        var graph1 = workspace.GetSymbolGraph();
        Assert.NotNull(graph1.GetDefinition(new SymbolKey(SymbolKind.Type, "Refs.Lib", "", "Money")));

        var renamed = LibModule.Replace("Money", "Cash");
        workspace.UpdateDocument("file:///lib.trulic", renamed);

        var graph2 = workspace.GetSymbolGraph();
        Assert.Null(graph2.GetDefinition(new SymbolKey(SymbolKind.Type, "Refs.Lib", "", "Money")));
        Assert.NotNull(graph2.GetDefinition(new SymbolKey(SymbolKind.Type, "Refs.Lib", "", "Cash")));
    }

    [Fact]
    public void CloseDocument_RemovesItsSymbolsFromGraph()
    {
        var workspace = CreateWorkspace(
            ("file:///lib.trulic", LibModule),
            ("file:///app.trulic", AppModule));

        workspace.CloseDocument("file:///app.trulic");

        var graph = workspace.GetSymbolGraph();
        var refs = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Refs.Lib", "", "Money"));

        // Only lib's own references remain
        Assert.Equal(3, refs.Count);
        Assert.All(refs, r => Assert.Equal("file:///lib.trulic", r.Span.Uri));
    }

    // -------------------------------------------------------------------------
    // All definitions enumeration (used by conflict detection)
    // -------------------------------------------------------------------------

    [Fact]
    public void AllDefinitions_CoversEveryDeclarationKind()
    {
        var graph = BuildGraph(
            ("file:///lib.trulic", LibModule),
            ("file:///states.trulic", StatesModule),
            ("file:///gov.trulic", GovernanceModule));

        var byKind = graph.AllDefinitions
            .GroupBy(d => d.Key.Kind)
            .ToDictionary(g => g.Key, g => g.Count());

        Assert.Equal(3, byKind[SymbolKind.Module]);   // Refs.Lib, Refs.States, Refs.Governance
        Assert.Equal(4, byKind[SymbolKind.Type]);     // Money, Item, Status, Person
        Assert.Equal(3, byKind[SymbolKind.Variant]);  // Draft, Active, Closed
        Assert.Equal(2, byKind[SymbolKind.Tag]);      // PII, Audited
        Assert.Equal(1, byKind[SymbolKind.Example]);  // Person.Standard
    }

    /// <summary>
    /// A fact (#744) is walked as a transition is: its variant is a pattern
    /// reference to the union's member, the union its group handles is a type
    /// reference, its binding is a local of the host, and its <c>with</c>
    /// writes the host's field. Rename and find-all-references read exactly
    /// these, so a fact the walk skipped would keep its old names.
    /// </summary>
    [Fact]
    public void AFact_ReferencesItsVariantItsUnionItsBindingAndItsField()
    {
        var graph = BuildGraph(("file:///facts.trulic", """
            module Refs.Facts

            union Evt {
              Bumped(By: Integer)
            }

            shape Counter {
              Count: Integer
              transitions {
                init { Count: 0 }
                Evt {
                  Bumped evt: _ => with { Count: Count + evt.By }
                }
              }
            }
            """));

        var variant = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Refs.Facts", "Evt", "Bumped"));
        Assert.Contains(variant, r => r.Usage == UsageKind.InPattern && r.Span.Line == 12 && r.Span.Column == 7);

        var union = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Refs.Facts", "", "Evt"));
        Assert.Contains(union, r => r.Span.Line == 11 && r.Span.Column == 5);

        var binding = new SymbolKey(SymbolKind.Local, "Refs.Facts", "Counter", "evt");
        Assert.NotNull(graph.GetDefinition(binding));
        Assert.Contains(graph.GetReferences(binding), r => r.Span.Line == 12);

        var field = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Refs.Facts", "Counter", "Count"));
        Assert.Contains(field, r => r.Usage == UsageKind.InWith && r.Span.Line == 12);
    }
}
