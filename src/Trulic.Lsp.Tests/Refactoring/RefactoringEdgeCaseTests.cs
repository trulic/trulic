using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// Edge cases across the refactoring suite: unresolvable references, degenerate
/// inputs, and the long tail of declaration kinds. The contract under test is
/// "skip silently or refuse cleanly — never crash, never emit a bogus edit".
/// </summary>
public class RefactoringEdgeCaseTests
{
    private static TrulicWorkspace Workspace(params (string Uri, string Content)[] docs)
    {
        var workspace = new TrulicWorkspace();
        foreach (var (uri, content) in docs)
            workspace.OpenDocument(uri, content);
        return workspace;
    }

    // -------------------------------------------------------------------------
    // Walker: unresolvable and degenerate inputs
    // -------------------------------------------------------------------------

    [Fact]
    public void Walker_UnresolvableReferences_AreSkippedWithoutCrashing()
    {
        var source = """
            module Edge.Unresolved

            shape Holder {
              Field: CompletelyUnknownType
            }

            pure Use(h: Holder): UnknownReturn
            {
              let x = UnknownFunction(h)
              return Unknown.Qualified.Thing(x)
            }
            """;
        var workspace = Workspace(("file:///u.trulic", source));
        var graph = workspace.GetSymbolGraph();

        // The known symbols are still indexed; unknown ones produce no keys
        Assert.NotNull(graph.GetDefinition(new SymbolKey(SymbolKind.Type, "Edge.Unresolved", "", "Holder")));
        Assert.NotNull(graph.GetDefinition(new SymbolKey(SymbolKind.Function, "Edge.Unresolved", "", "Use")));

        // No reference was invented for the unknown names
        Assert.DoesNotContain(graph.AllReferences, r => r.Key.Name == "CompletelyUnknownType");
        Assert.DoesNotContain(graph.AllReferences, r => r.Key.Name == "UnknownFunction");
    }

    [Fact]
    public void Walker_MatchOnUntypedSubject_BindsNothing()
    {
        var source = """
            module Edge.Untyped

            union Light {
              Red
              Green
            }

            pure Describe(anything: Unknown): String
            {
              match anything {
                Red => return "stop"
                Green => return "go"
                _ => return "?"
              }
            }
            """;
        var workspace = Workspace(("file:///m.trulic", source));
        var graph = workspace.GetSymbolGraph();

        // The subject's type is unknown. A name that is unique in the workspace
        // is still not evidence of the subject's union, so the arms bind
        // nothing (#611): a guess can attach them to an unrelated declaration.
        Assert.Empty(graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Edge.Untyped", "Light", "Red")));
        Assert.Empty(graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Edge.Untyped", "Light", "Green")));
    }

    [Fact]
    public void Walker_AmbiguousBareVariantPattern_IsNotBound()
    {
        var source = """
            module Edge.Ambiguous

            union TrafficLight {
              Red
              Green
            }

            union Wine {
              Red
              White
            }

            pure Pick(anything: Unknown): String
            {
              match anything {
                Red => return "ambiguous"
                _ => return "?"
              }
            }
            """;
        var workspace = Workspace(("file:///a.trulic", source));
        var graph = workspace.GetSymbolGraph();

        // "Red" exists on two unions and the subject type is unknown:
        // binding would be a guess, so neither variant gets the reference
        Assert.Empty(graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Edge.Ambiguous", "TrafficLight", "Red")));
        Assert.Empty(graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Edge.Ambiguous", "Wine", "Red")));
    }

    // -------------------------------------------------------------------------
    // A bare variant pattern answers to the subject's union, as the binder
    // types it (#611). A name that only some other declaration carries is no
    // evidence, so such a pattern references nothing.
    // -------------------------------------------------------------------------

    private static SymbolKey Variant(string module, string union, string name) =>
        new(SymbolKind.Variant, module, union, name);

    private static List<string> PatternRefs(SymbolGraph graph, SymbolKey key) =>
        graph.GetReferences(key)
            .Where(r => r.Usage == UsageKind.InPattern)
            .Select(r => $"{r.Span.Uri}:{r.Span.Line}:{r.Span.Column}")
            .ToList();

    [Fact]
    public void Walker_BareVariantOverAnAliasWithAHiddenBase_BindsTheBaseUnion_NotALocalNamesake()
    {
        // A legal program: the alias admits its base union's variants although
        // the selective import hides the base. An edge to the local
        // `Mine.Active` would let its rename rewrite this arm and break it.
        var workspace = Workspace(
            ("file:///lib.trulic", """
                module A.Lib
                union Status {
                  Active
                  Idle
                }
                type SA: Status
                """),
            ("file:///z.trulic", """
                module Z.Consumer
                import A.Lib { SA }
                union Mine {
                  Active
                }
                pure F(x: SA): Integer {
                  return match x {
                    Active => 1
                    _ => 0
                  }
                }
                """));
        var graph = workspace.GetSymbolGraph();

        Assert.Empty(PatternRefs(graph, Variant("Z.Consumer", "Mine", "Active")));
        Assert.Equal(["file:///z.trulic:8:5"], PatternRefs(graph, Variant("A.Lib", "Status", "Active")));
    }

    [Fact]
    public void Walker_BareVariantOverAnAliasSubject_BindsTheAliasedUnion_WhenTheNameIsShared()
    {
        // `Active` is declared twice, so only the alias chain says which one
        // the arm names. Without the edge, a rename of `Status.Active` leaves
        // the arm behind.
        var workspace = Workspace(("file:///a.trulic", """
            module Edge.Alias
            union Status {
              Active
              Idle
            }
            type S: Status
            union Mine {
              Active
            }
            pure F(x: S): Integer {
              return match x {
                Active => 1
                _ => 0
              }
            }
            """));
        var graph = workspace.GetSymbolGraph();

        Assert.Equal(["file:///a.trulic:12:5"], PatternRefs(graph, Variant("Edge.Alias", "Status", "Active")));
        Assert.Empty(PatternRefs(graph, Variant("Edge.Alias", "Mine", "Active")));
    }

    [Theory]
    [InlineData("a variant of another union over a union subject", "s: Shape", "s", "Ghost", "Other", "Ghost")]
    [InlineData("a positional variant of another union", "s: Shape", "s", "Haunt(h)", "Other", "Haunt")]
    [InlineData("a variant name over an Integer subject", "n: Integer", "n", "Point", "Shape", "Point")]
    public void Walker_PatternTheSubjectsTypeDoesNotDeclare_BindsNothing(
        string form, string parameter, string subject, string arm, string union, string variant)
    {
        Assert.NotEmpty(form);
        var workspace = Workspace(("file:///a.trulic", $$"""
            module Edge.Foreign
            union Shape {
              Circle(Radius: Integer)
              Point
            }
            union Other {
              Ghost
              Haunt(Level: Integer)
            }
            pure F({{parameter}}): Integer {
              return match {{subject}} {
                {{arm}} => 1
                _ => 0
              }
            }
            """));
        var graph = workspace.GetSymbolGraph();

        Assert.Empty(PatternRefs(graph, Variant("Edge.Foreign", union, variant)));
    }

    [Fact]
    public void Walker_TransitionTargetTheFieldsUnionDoesNotDeclare_BindsNothing()
    {
        // The target answers to the transition field's union, which TRULIC2065
        // requires to be declared directly, exactly as the source variants do.
        var workspace = Workspace(("file:///a.trulic", """
            module Edge.Arrow
            union Status {
              Draft
              Active
            }
            union Other {
              Ghost
            }
            entity Doc {
              Id: Integer
              State: Status
              transitions on State {
                Haunt {
                  Draft => Ghost
                }
              }
            }
            """));
        var graph = workspace.GetSymbolGraph();

        Assert.Empty(PatternRefs(graph, Variant("Edge.Arrow", "Other", "Ghost")));
        Assert.Equal(["file:///a.trulic:14:7"], PatternRefs(graph, Variant("Edge.Arrow", "Status", "Draft")));
    }

    [Fact]
    public void Walker_InjectedVariantArm_BindsNothing_ADeclaredOneBindsItsUnion()
    {
        // An extern in another module returns `Rej`, so its domain carries the
        // injected `Unexpected`. No source declares it, so rename has no span
        // to rewrite and the arm references nothing. (A transition no longer
        // injects a member, #744.)
        var workspace = Workspace(
            ("file:///a.trulic", """
            module Edge.Injected
            error Rej {
              Nope
            }
            pure Describe(e: Rej): Integer {
              return match e {
                Nope => 1
                Unexpected { Extern: x, ExceptionType: t, Detail: d } => 2
              }
            }
            """),
            ("file:///b.trulic", """
            extern module Edge.Native impl "Native.impl.cs"

            import Edge.Injected

            public extern Decode(text: String): Result<Bytes, Rej>
            """));
        var graph = workspace.GetSymbolGraph();

        Assert.Equal(["file:///a.trulic:7:5"], PatternRefs(graph, Variant("Edge.Injected", "Rej", "Nope")));
        Assert.Empty(PatternRefs(graph, Variant("Edge.Injected", "Rej", "Unexpected")));
    }

    [Fact]
    public void Walker_TableCell_BindsTheColumnsUnion()
    {
        // A table column is its own subject. `Red` is declared by two unions,
        // so only the column's type can say which one the cell names.
        var workspace = Workspace(("file:///a.trulic", """
            module Edge.Table
            union Light {
              Red
              Green
            }
            union Wine {
              Red
              White
            }
            pure F(l: Light, urgent: Boolean): Integer {
              return table (l, urgent) {
                (Red, true) => 2
                (Green, _) => 1
                (_, _) => 0
              }
            }
            """));
        var graph = workspace.GetSymbolGraph();

        Assert.Equal(["file:///a.trulic:12:6"], PatternRefs(graph, Variant("Edge.Table", "Light", "Red")));
        Assert.Equal(["file:///a.trulic:13:6"], PatternRefs(graph, Variant("Edge.Table", "Light", "Green")));
        Assert.Empty(PatternRefs(graph, Variant("Edge.Table", "Wine", "Red")));
    }

    [Fact]
    public void Walker_ClaimRowOverAListedParameter_BindsTheDeclaredUnion()
    {
        // The untyped binding inherits the parameter's declared union, so a
        // rename of `Signal.Ready` must reach the row.
        var workspace = Workspace(("file:///a.trulic", """
            module Edge.Claim
            union Signal {
              Idle
              Ready(Amount: Integer)
            }
            union Mine {
              Ready
            }
            pure Rate(s: Signal, n: Integer): Integer
            {
              return 0

              verify "idle" {
                (Signal.Idle, 1) == 0
              }
              verify "rate is at or above zero" forall (s, n) where n >= 0 && n <= 8 {
                (Signal.Idle, n) >= match s {
                  Ready(a) => a
                  _ => 0
                }
              }
            }
            """));
        var graph = workspace.GetSymbolGraph();

        Assert.Equal(["file:///a.trulic:18:7"], PatternRefs(graph, Variant("Edge.Claim", "Signal", "Ready")));
        Assert.Empty(PatternRefs(graph, Variant("Edge.Claim", "Mine", "Ready")));
    }

    [Fact]
    public void Walker_LambdaParameterSubject_BindsItsElementUnion_WhenTheNameIsShared()
    {
        var workspace = Workspace(("file:///a.trulic", """
            module Edge.Lambda
            union Status {
              Active
              Idle
            }
            union Mine {
              Active
            }
            pure F(xs: List<Status>): Boolean {
              return xs.any(s => match s {
                Active => true
                _ => false
              })
            }
            """));
        var graph = workspace.GetSymbolGraph();

        Assert.Equal(["file:///a.trulic:11:5"], PatternRefs(graph, Variant("Edge.Lambda", "Status", "Active")));
        Assert.Empty(PatternRefs(graph, Variant("Edge.Lambda", "Mine", "Active")));
    }

    [Fact]
    public void Walker_MemberAccessOnUntypedLocal_ProducesNoFieldReference()
    {
        var source = """
            module Edge.Member

            pure Read(thing: Mystery): String
            {
              return thing.SomeField.Nested
            }
            """;
        var workspace = Workspace(("file:///mem.trulic", source));
        var graph = workspace.GetSymbolGraph();

        // thing's type is unresolvable -> the field chain can't bind, but the
        // local itself is still referenced
        var thingRefs = graph.GetReferences(new SymbolKey(SymbolKind.Local, "Edge.Member", "Read", "thing"));
        Assert.NotEmpty(thingRefs);
        Assert.DoesNotContain(graph.AllReferences, r => r.Key.Name == "SomeField");
    }

    [Fact]
    public void Walker_WithExpressionOnUnknownBase_SkipsFieldPaths()
    {
        var source = """
            module Edge.With

            pure Touch(thing: Mystery): Mystery
            {
              return thing with { Whatever: 1, Deep.Path: 2 }
            }
            """;
        var workspace = Workspace(("file:///w.trulic", source));
        var graph = workspace.GetSymbolGraph();

        Assert.DoesNotContain(graph.AllReferences, r => r.Key.Name == "Whatever");
        Assert.DoesNotContain(graph.AllReferences, r => r.Key.Name == "Deep");
    }

    [Fact]
    public void Walker_EmptyModule_HasOnlyTheModuleDefinition()
    {
        var workspace = Workspace(("file:///empty.trulic", "module Edge.Empty\n"));
        var graph = workspace.GetSymbolGraph();

        Assert.NotNull(graph.GetDefinition(new SymbolKey(SymbolKind.Module, "", "", "Edge.Empty")));
        Assert.Single(graph.AllDefinitions);
        Assert.Empty(graph.AllReferences);
    }

    [Fact]
    public void Walker_TypeAliasWithRejectsAndGenericBase_WalksAllTypeRefs()
    {
        var source = """
            module Edge.Alias

            error SizeError {
              TooBig(Max: Integer)
            }

            shape Wrapper {
              Inner: Integer
            }

            type Bounded: List<Wrapper>
              check value.Length < 10 rejects SizeError.TooBig(10)
            """;
        var workspace = Workspace(("file:///alias.trulic", source));
        var graph = workspace.GetSymbolGraph();

        // The generic argument Wrapper and the rejects variant are both referenced
        var wrapperRefs = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Edge.Alias", "", "Wrapper"));
        Assert.NotEmpty(wrapperRefs);

        var tooBigRefs = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Edge.Alias", "SizeError", "TooBig"));
        Assert.NotEmpty(tooBigRefs);
    }

    [Fact]
    public void Walker_FieldDefaultsAndVariantPayloads_AreWalked()
    {
        var source = """
            module Edge.Defaults

            type Label: String

            union Wrapped {
              Tagged(Name: Label, Count: Integer)
              Plain
            }
            """;
        var workspace = Workspace(("file:///d.trulic", source));
        var graph = workspace.GetSymbolGraph();

        // The variant payload field's type is a reference to Label
        var labelRefs = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Edge.Defaults", "", "Label"));
        Assert.Single(labelRefs);

        // Payload fields are defined under the variant container
        Assert.NotNull(graph.GetDefinition(new SymbolKey(SymbolKind.Field, "Edge.Defaults", "Tagged", "Name")));
    }

    [Fact]
    public void Walker_FindSymbolAt_UnknownUriAndOutOfRangePositions_ReturnNull()
    {
        var workspace = Workspace(("file:///k.trulic", "module Edge.K\n\ntype T: String\n"));
        var graph = workspace.GetSymbolGraph();

        Assert.Null(graph.FindSymbolAt("file:///other.trulic", 1, 1));
        Assert.Null(graph.FindSymbolAt("file:///k.trulic", 99, 1));
        Assert.Null(graph.FindSymbolAt("file:///k.trulic", 3, 99));
    }

    // -------------------------------------------------------------------------
    // Rename: remaining refusal and validation branches
    // -------------------------------------------------------------------------

    private const string RenameSource = """
        module Edge.Rn

        shape Account {
          Owner: String

          example Default {
            Owner: "a"
          }

          example Premium {
            Owner: "b"
          }
        }

        pure Open(name: String, code: String): Account
        {
          return Account { Owner: name }
        }
        """;

    [Fact]
    public void Rename_ToEmptyName_Refused()
    {
        var workspace = Workspace(("file:///rn.trulic", RenameSource));

        var outcome = RenameEngine.Rename(workspace, "file:///rn.trulic", 3, 8, "");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameInvalidName, outcome.Refusal.Code);
    }

    [Fact]
    public void Rename_ExampleToSiblingExampleName_Refused()
    {
        var workspace = Workspace(("file:///rn.trulic", RenameSource));

        // example Default (line 6, col 11) -> Premium, which already exists
        var outcome = RenameEngine.Rename(workspace, "file:///rn.trulic", 6, 12, "Premium");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal.Code);
        Assert.Contains("Premium", outcome.Refusal.Message);
    }

    [Fact]
    public void Rename_LocalToSiblingLocalName_Refused()
    {
        var workspace = Workspace(("file:///rn.trulic", RenameSource));

        // parameter name (line 15, col 11) -> code, which is the other parameter
        var outcome = RenameEngine.Rename(workspace, "file:///rn.trulic", 15, 12, "code");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal.Code);
    }

    [Fact]
    public void Rename_ExampleHappyPath_RewritesNameOnly()
    {
        var workspace = Workspace(("file:///rn.trulic", RenameSource));

        var outcome = RenameEngine.Rename(workspace, "file:///rn.trulic", 6, 12, "Standard");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.Single(outcome.Edits); // just the definition; nothing references it
    }

    [Fact]
    public void Rename_Field_ReachesAnUntypedForallBindingMember()
    {
        var workspace = Workspace(("file:///forall.trulic", """
            module Edge.ForallRename

            shape Order {
              Amount: Integer
            }

            pure Total(o: Order): Integer
            {
              return 0

              verify "amount" forall (o) {
                (o) == o.Amount
              }
            }
            """));

        var outcome = RenameEngine.Rename(workspace, "file:///forall.trulic", 4, 4, "Total");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        Assert.Equal(2, outcome.Edits.Count);
        Assert.Contains(outcome.Edits, edit => edit.Line == 4);
        Assert.Contains(outcome.Edits, edit => edit.Line == 12);
    }

    [Fact]
    public void PrepareRename_ModuleWithDots_PlaceholderIsFullDottedName()
    {
        var workspace = Workspace(("file:///rn.trulic", RenameSource));

        var outcome = RenameEngine.PrepareRename(workspace, "file:///rn.trulic", 1, 9);

        Assert.NotNull(outcome.Range);
        Assert.Equal("Edge.Rn", outcome.Range.Placeholder);
        Assert.Equal("Edge.Rn".Length, outcome.Range.Length);
    }

    // -------------------------------------------------------------------------
    // Move: remaining declaration kinds and edge cases
    // -------------------------------------------------------------------------

    private const string MoveKindsSource = """
        module Edge.MvKinds

        /// Power state of a device.
        union Status {
          On
          Off
        }

        /// Things that can go wrong.
        error Failure {
          Broken(Why: String)
        }

        /// Anything with a display name.
        trait Named {
          Name: String
        }

        /// A documented alias.
        type Alias: String

        /// A documented function.
        pure Snap(input: Alias): Alias
        {
          return input
        }
        """;

    private const string MoveTarget = """
        module Edge.MvTarget

        type Placeholder: Integer
        """;

    [Theory]
    [InlineData(4, 7, "Status", "union Status {")]
    [InlineData(10, 7, "Failure", "error Failure {")]
    [InlineData(15, 7, "Named", "trait Named {")]
    [InlineData(20, 6, "Alias", "type Alias: String")]
    [InlineData(23, 6, "Snap", "pure Snap(input: Alias): Alias")]
    public void Move_UnionErrorTraitAlias_AllMovable(int line, int column, string name, string expectedText)
    {
        var workspace = Workspace(
            ("file:///kinds.trulic", MoveKindsSource),
            ("file:///target.trulic", MoveTarget));

        var outcome = MoveEngine.Move(workspace, "file:///kinds.trulic", line, column, "Edge.MvTarget");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var insertion = outcome.Edits.Single(e =>
            e.Uri == "file:///target.trulic" && e.NewText.Contains(expectedText));
        Assert.Contains(name, insertion.NewText);
        // The /// doc comment travels with the declaration
        Assert.Contains("///", insertion.NewText);
    }

    [Fact]
    public void Move_LastDeclarationInFile_SpanReachesEndOfFile()
    {
        var workspace = Workspace(
            ("file:///kinds.trulic", MoveKindsSource),
            ("file:///target.trulic", MoveTarget));

        // `pure Snap` is the last declaration (doc comment starts line 22)
        var outcome = MoveEngine.Move(workspace, "file:///kinds.trulic", 23, 6, "Edge.MvTarget");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var deletion = outcome.Edits.Single(e => e.Uri == "file:///kinds.trulic" && e.NewText.Length == 0);
        Assert.Equal(22, deletion.StartLine);
    }

    [Fact]
    public void Move_TargetAlreadyImportsTheDependency_NoDuplicateImport()
    {
        var source = """
            module Edge.MvDep

            import Edge.MvShared { Common }

            shape Carrier {
              Value: Common
            }
            """;
        var shared = """
            module Edge.MvShared

            type Common: String
            """;
        var target = """
            module Edge.MvTargetWithImport

            import Edge.MvShared { Common }

            shape Existing {
              Also: Common
            }
            """;

        var workspace = Workspace(
            ("file:///dep.trulic", source),
            ("file:///shared.trulic", shared),
            ("file:///target.trulic", target));

        var outcome = MoveEngine.Move(workspace, "file:///dep.trulic", 5, 7, "Edge.MvTargetWithImport");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // The target already imports Common from Edge.MvShared: no second import added
        var targetEdits = outcome.Edits.Where(e => e.Uri == "file:///target.trulic").ToList();
        Assert.DoesNotContain(targetEdits, e => e.NewText.Contains("import Edge.MvShared"));
    }

    [Fact]
    public void Move_PositionOnModuleDeclaration_NoOp()
    {
        var workspace = Workspace(
            ("file:///kinds.trulic", MoveKindsSource),
            ("file:///target.trulic", MoveTarget));

        // Line 1 is the module declaration, not a movable declaration
        var outcome = MoveEngine.Move(workspace, "file:///kinds.trulic", 1, 1, "Edge.MvTarget");

        Assert.Null(outcome.Edits);
        Assert.Null(outcome.Refusal);
    }

    // -------------------------------------------------------------------------
    // Extract: remaining expression forms and inference branches
    // -------------------------------------------------------------------------

    private const string ExtractSource = """
        module Edge.Ext

        shape Pair {
          First: Integer
          Second: Integer
        }

        pure Combine(pair: Pair, items: List<Integer>, idx: Integer): Integer
        {
          let annotated: Integer = pair.First
          let built = Pair { First: 1, Second: 2 }
          return -items[idx] + annotated
        }
        """;

    [Fact]
    public void ExtractFunction_SelectionWithUnaryAndIndexExpressions()
    {
        var workspace = Workspace(("file:///ext.trulic", ExtractSource));

        // Select "-items[idx] + annotated" on line 12 (cols 10-33)
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///ext.trulic", 12, 10, 12, 33, "Compute");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var combined = string.Join("\n", outcome.Edits.Select(e => e.NewText));
        // Free variables from inside unary/index expressions, in source order
        Assert.Contains("Compute(items, idx, annotated)", combined);
    }

    [Fact]
    public void ExtractFunction_AnnotatedLetAndConstructTypes_AreUsedForParameters()
    {
        var workspace = Workspace(("file:///ext.trulic", ExtractSource));

        // Select "pair.First" inside the annotated let (line 10, cols 28-37)
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///ext.trulic", 10, 28, 10, 38, "FirstOf");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var combined = string.Join("\n", outcome.Edits.Select(e => e.NewText));
        Assert.Contains("pair: Pair", combined);
    }

    [Fact]
    public void ExtractFunction_ConstructExpressionSelection_InfersConstructedType()
    {
        var workspace = Workspace(("file:///ext.trulic", ExtractSource));

        // Select "Pair { First: 1, Second: 2 }" on line 11 (cols 15-43)
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///ext.trulic", 11, 15, 11, 43, "MakePair");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var combined = string.Join("\n", outcome.Edits.Select(e => e.NewText));
        // Return type inferred from the construct expression
        Assert.Contains("MakePair(): Pair", combined);
    }

    [Fact]
    public void ExtractFunction_SelectionSpanningLines_RefusedAsInvalid()
    {
        // Trulic expressions cannot span lines (newlines separate statements),
        // so a selection crossing a line boundary can never parse as one
        // expression — it must be refused, not crash
        var workspace = Workspace(("file:///ext.trulic", ExtractSource));

        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///ext.trulic", 10, 3, 11, 20, "Crossing");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.ExtractInvalidSelection, outcome.Refusal.Code);
    }

    [Fact]
    public void ExtractFunction_WhitespaceSelection_Refused()
    {
        var workspace = Workspace(("file:///ext.trulic", ExtractSource));

        // Selecting only whitespace (line 9 is "{")
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///ext.trulic", 12, 1, 12, 3, "Nothing");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.ExtractInvalidSelection, outcome.Refusal.Code);
    }

    [Fact]
    public void ExtractType_PositionOnUnknownDocument_NoOp()
    {
        var workspace = Workspace(("file:///ext.trulic", ExtractSource));

        var outcome = ExtractEngine.ExtractType(workspace, "file:///nope.trulic", 1, 1, "Anything");

        Assert.Null(outcome.Edits);
        Assert.Null(outcome.Refusal);
    }

    // -------------------------------------------------------------------------
    // Workspace: URI conversion and lifecycle branches
    // -------------------------------------------------------------------------

    [Fact]
    public void UriToPath_RelativeAndMalformedUris_ReturnNull()
    {
        Assert.Null(TrulicWorkspace.UriToPath("not-a-uri"));
        Assert.Null(TrulicWorkspace.UriToPath("relative/path.trulic"));
        Assert.Null(TrulicWorkspace.UriToPath("https://example.com/x.trulic"));
    }

    [Fact]
    public void CloseDocument_LastDocument_LeavesEmptyWorkspace()
    {
        var workspace = Workspace(("file:///only.trulic", "module Edge.Only\n\ntype T: String\n"));

        workspace.CloseDocument("file:///only.trulic");

        Assert.Empty(workspace.GetAllModules());
        Assert.Empty(workspace.GetAllDocumentUris());
        Assert.Null(workspace.GetDocumentContent("file:///only.trulic"));
    }

    [Fact]
    public void IsInWorkspaceRoot_NonFileUri_ReturnsFalse()
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-edge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new TrulicWorkspace();
            workspace.InitializeRoot(root);

            Assert.False(workspace.IsInWorkspaceRoot("untitled:Untitled-1"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void References_OnUnknownDocument_ReturnsEmpty()
    {
        var workspace = Workspace(("file:///k.trulic", "module Edge.K\n\ntype T: String\n"));

        var results = Trulic.Lsp.Handlers.ReferencesResolver.Resolve(
            workspace, "file:///unknown.trulic", 1, 1, includeDeclaration: true);

        Assert.Empty(results);
    }

    // -------------------------------------------------------------------------
    // Walker: indexed deep paths, lambdas, and alias-qualified types
    // -------------------------------------------------------------------------

    private const string IndexedPathsModule = """
        module Edge.Indexed

        shape Line {
          Qty: Integer
          Price: Decimal
        }

        shape Cart {
          Items: List<Line>
          Owner: String
        }

        pure Adjust(cart: Cart, idx: Integer): Cart
        {
          return cart with {
            Items[0].Qty: 5,
            Items[idx].Price: 9.99,
            Owner: "changed",
          }
        }

        pure Names(carts: List<Cart>): List<String>
        {
          return carts.map(c => c.Owner)
        }
        """;

    [Fact]
    public void Walker_IndexedDeepPathAssignments_ReferenceNestedFields()
    {
        var workspace = Workspace(("file:///idx.trulic", IndexedPathsModule));
        var graph = workspace.GetSymbolGraph();

        // Items[0].Qty and Items[idx].Price reference Cart.Items, Line.Qty, Line.Price
        var itemsRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Edge.Indexed", "Cart", "Items"));
        Assert.Equal(2, itemsRefs.Count(r => r.Usage == UsageKind.InWith));

        var qtyRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Edge.Indexed", "Line", "Qty"));
        Assert.Contains(qtyRefs, r => r.Usage == UsageKind.InWith);

        // The index expression `idx` is a normal value reference, not InWith
        var idxRefs = graph.GetReferences(new SymbolKey(SymbolKind.Local, "Edge.Indexed", "Adjust", "idx"));
        Assert.Single(idxRefs);
        Assert.Equal(UsageKind.ValuePosition, idxRefs[0].Usage);

        // The plain field assignment alongside the indexed ones still binds
        var ownerRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Edge.Indexed", "Cart", "Owner"));
        Assert.Contains(ownerRefs, r => r.Usage == UsageKind.InWith);
    }

    [Fact]
    public void Walker_LambdaParameters_AreLocalsScopedToTheLambda()
    {
        var workspace = Workspace(("file:///idx.trulic", IndexedPathsModule));
        var graph = workspace.GetSymbolGraph();

        // carts.map(c => c.Owner): `carts` is the UFCS receiver, `c` the lambda param
        var cartsRefs = graph.GetReferences(new SymbolKey(SymbolKind.Local, "Edge.Indexed", "Names", "carts"));
        Assert.NotEmpty(cartsRefs);

        // The lambda body's `c.Owner` member access binds when c's type is unknown?
        // c has no declared type, so the field access is skipped — but `c` itself
        // is referenced as a local
        var cRefs = graph.GetReferences(new SymbolKey(SymbolKind.Local, "Edge.Indexed", "Names", "c"));
        Assert.NotEmpty(cRefs);
    }

    private const string AliasImportProvider = """
        module Edge.Provider

        type Currency: String

        pure Format(c: Currency): String
        {
          return c
        }
        """;

    private const string AliasImportConsumer = """
        module Edge.Consumer

        import Edge.Provider as P { Currency, Format }

        shape Wallet {
          Denomination: Currency
        }

        pure Show(w: Wallet): String
        {
          return P.Format(w.Denomination)
        }
        """;

    [Fact]
    public void Walker_AliasQualifiedCalls_BindToTheImportedFunction()
    {
        var workspace = Workspace(
            ("file:///prov.trulic", AliasImportProvider),
            ("file:///cons.trulic", AliasImportConsumer));
        var graph = workspace.GetSymbolGraph();

        // P.Format(...) binds to Edge.Provider's Format
        var formatRefs = graph.GetReferences(new SymbolKey(SymbolKind.Function, "Edge.Provider", "", "Format"));
        Assert.Contains(formatRefs, r => r.Span.Uri == "file:///cons.trulic" && r.Usage == UsageKind.ValuePosition);
        // Plus the selective-import entry
        Assert.Contains(formatRefs, r => r.Usage == UsageKind.Import);

        // Currency binds cross-module through the alias import
        var currencyRefs = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Edge.Provider", "", "Currency"));
        Assert.Contains(currencyRefs, r => r.Span.Uri == "file:///cons.trulic" && r.Usage == UsageKind.TypePosition);
    }

    // -------------------------------------------------------------------------
    // Rename: kind labels in invalid-name refusals
    // -------------------------------------------------------------------------

    private const string KindLabelsModule = """
        module Edge.Kinds

        tag Marker

        union Mode {
          Fast
        }

        shape Thing {
          Title: String

          example Sample {
            Title: "x"
          }
        }
        """;

    [Theory]
    [InlineData(3, 5, "lowercase", "tag")]             // tag Marker (line 3)
    [InlineData(5, 7, "lowercase", "type")]            // union Mode (line 5)
    [InlineData(6, 3, "lowercase", "variant")]         // variant Fast (line 6)
    [InlineData(10, 3, "lowercase", "field")]          // field Title (line 10)
    [InlineData(12, 11, "lowercase", "example")]       // example Sample (line 12)
    public void Rename_InvalidLowercaseName_RefusalNamesTheSymbolKind(
        int line, int column, string _, string expectedKindWord)
    {
        var workspace = Workspace(("file:///kinds.trulic", KindLabelsModule));

        var outcome = RenameEngine.Rename(workspace, "file:///kinds.trulic", line, column, "bad");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameInvalidName, outcome.Refusal.Code);
        Assert.Contains(expectedKindWord, outcome.Refusal.Message);
    }

    // -------------------------------------------------------------------------
    // Extract: control-flow selections
    // -------------------------------------------------------------------------

    private const string ControlFlowModule = """
        module Edge.Flow

        union Grade {
          Pass
          Fail
        }

        pure Evaluate(score: Integer, bonus: Integer, items: List<Integer>): Integer
        {
          let graded = match score {
            >= 50 => Grade.Pass
            _ => Grade.Fail
          }
          let chosen = score > 0 ? score : bonus
          let listed = [score, bonus, 0]
          let opt = Some(score)
          return chosen + bonus
        }
        """;

    [Fact]
    public void ExtractFunction_ConditionalSelection_CollectsBothBranchVariables()
    {
        var workspace = Workspace(("file:///flow.trulic", ControlFlowModule));

        // Select "score > 0 ? score : bonus" on line 14 (cols 16-40)
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///flow.trulic", 14, 16, 14, 41, "Choose");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var combined = string.Join("\n", outcome.Edits.Select(e => e.NewText));
        Assert.Contains("score: Integer", combined);
        Assert.Contains("bonus: Integer", combined);
    }

    [Fact]
    public void ExtractFunction_ListAndSomeSelections_CollectElementVariables()
    {
        var workspace = Workspace(("file:///flow.trulic", ControlFlowModule));

        // Select "[score, bonus, 0]" on line 15 (cols 16-33)
        var listOutcome = ExtractEngine.ExtractFunction(
            workspace, "file:///flow.trulic", 15, 16, 15, 33, "AsList");
        Assert.Null(listOutcome.Refusal);
        Assert.NotNull(listOutcome.Edits);
        Assert.Contains("AsList(score, bonus)",
            string.Join("\n", listOutcome.Edits.Select(e => e.NewText)));

        // Select "Some(score)" on line 16 (cols 13-24)
        var someOutcome = ExtractEngine.ExtractFunction(
            workspace, "file:///flow.trulic", 16, 13, 16, 24, "Wrap");
        Assert.Null(someOutcome.Refusal);
        Assert.NotNull(someOutcome.Edits);
        Assert.Contains("Wrap(score)",
            string.Join("\n", someOutcome.Edits.Select(e => e.NewText)));
    }

    [Fact]
    public void ExtractFunction_ComparisonSelection_InfersBooleanReturnType()
    {
        var workspace = Workspace(("file:///flow.trulic", ControlFlowModule));

        // Select "score > 0", the condition on line 14 (cols 16-24)
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///flow.trulic", 14, 16, 14, 25, "IsPositive");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var combined = string.Join("\n", outcome.Edits.Select(e => e.NewText));
        // Comparisons produce Boolean, not the operand's numeric type
        Assert.Contains("IsPositive(score: Integer): Boolean", combined);
    }

    // -------------------------------------------------------------------------
    // Workspace: disk-document precedence
    // -------------------------------------------------------------------------

    // -------------------------------------------------------------------------
    // Walker: type inference over complex expressions (match/with subjects)
    // -------------------------------------------------------------------------

    private const string InferenceFormsModule = """
        module Edge.Infer

        union Stage {
          Open
          Sealed
        }

        shape Box {
          Lid: Stage
          Label: String
        }

        shape Crate {
          Inner: Box

          example Standard {
            Inner: Box.Empty
          }
        }

        pure Make(label: String): Box
        {
          return Box { Lid: Stage.Open, Label: label }
        }

        pure Inspect(crate: Crate): String
        {
          let viaCall = Make("x") with { Label: "made" }
          let viaMember = crate.Inner with { Label: "nested" }
          let viaConstruct = Box { Lid: Stage.Sealed, Label: "c" } with { Label: "built" }
          let chained = viaCall with { Label: "again" }
          match Make("y").Lid {
            Open => return "open"
            Sealed => return "sealed"
          }
        }
        """;

    [Fact]
    public void Walker_TypeInference_FlowsThroughCallMemberConstructAndWithExpressions()
    {
        var workspace = Workspace(("file:///infer.trulic", InferenceFormsModule));
        var graph = workspace.GetSymbolGraph();

        // with on a call result: Make(...) -> Box -> Label binds
        // with on a member access: crate.Inner -> Box -> Label binds
        // with on a construct: Box { ... } -> Label binds
        // with on another with: chained -> Box -> Label binds
        var labelRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Edge.Infer", "Box", "Label"));
        var inWithCount = labelRefs.Count(r => r.Usage == UsageKind.InWith);
        Assert.True(inWithCount >= 4,
            $"Label should be referenced through call/member/construct/with inference, got {inWithCount} InWith refs");

        // Box.Lid referenced through the construct expressions
        var lidRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Edge.Infer", "Box", "Lid"));
        Assert.NotEmpty(lidRefs);

        // Crate.Inner referenced through the member access
        var innerRefs = graph.GetReferences(new SymbolKey(SymbolKind.Field, "Edge.Infer", "Crate", "Inner"));
        Assert.NotEmpty(innerRefs);
    }

    // -------------------------------------------------------------------------
    // Walker: qualified patterns in match arms
    // -------------------------------------------------------------------------

    private const string QualifiedPatternsModule = """
        module Edge.QualPat

        union Signal {
          Go
          Stop(Reason: String)
        }

        pure Decode(anything: Unknown): String
        {
          match anything {
            Signal.Go => return "go"
            Signal.Stop(why) => return why
            _ => return "?"
          }
        }
        """;

    [Fact]
    public void Walker_QualifiedMatchPatterns_BindVariantsAndTheirQualifier()
    {
        var workspace = Workspace(("file:///qualpat.trulic", QualifiedPatternsModule));
        var graph = workspace.GetSymbolGraph();

        // Signal.Go and Signal.Stop(why) patterns: both variants referenced
        var goRefs = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Edge.QualPat", "Signal", "Go"));
        var stopRefs = graph.GetReferences(new SymbolKey(SymbolKind.Variant, "Edge.QualPat", "Signal", "Stop"));
        Assert.NotEmpty(goRefs);
        Assert.NotEmpty(stopRefs);

        // The qualifier (Signal) is referenced in both patterns too
        var signalRefs = graph.GetReferences(new SymbolKey(SymbolKind.Type, "Edge.QualPat", "", "Signal"));
        Assert.True(signalRefs.Count >= 2,
            $"Signal should be referenced as the qualifier of both patterns, got {signalRefs.Count}");
    }

    // -------------------------------------------------------------------------
    // Let bindings, lambda parameters, and pattern bindings are renameable
    // -------------------------------------------------------------------------

    private const string LetBindingModule = """
        module Edge.Lets

        pure Total(price: Decimal, quantity: Decimal): Decimal
        {
          let subtotal = price * quantity
          let withTax = subtotal * 1.25
          return subtotal + withTax
        }
        """;

    [Fact]
    public void Rename_LetBinding_FromDefinition_RewritesDefinitionAndUses()
    {
        var workspace = Workspace(("file:///lets.trulic", LetBindingModule));

        // "subtotal" definition on line 5 ("  let subtotal = ..."), col 7
        var outcome = RenameEngine.Rename(workspace, "file:///lets.trulic", 5, 8, "net");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // Definition (line 5) + use in withTax (line 6) + use in return (line 7) = 3
        Assert.Equal(3, outcome.Edits.Count);
        Assert.Contains(outcome.Edits, e => e.Line == 5);
        Assert.Contains(outcome.Edits, e => e.Line == 6);
        Assert.Contains(outcome.Edits, e => e.Line == 7);
    }

    [Fact]
    public void Rename_LetBinding_FromUseSite_AlsoRewritesTheDefinition()
    {
        var workspace = Workspace(("file:///lets.trulic", LetBindingModule));

        // "subtotal" use in the return statement (line 7, col 10)
        var outcome = RenameEngine.Rename(workspace, "file:///lets.trulic", 7, 11, "net");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        // The let definition itself must be rewritten too — otherwise the
        // rename produces code referring to a name that is never defined
        Assert.Contains(outcome.Edits, e => e.Line == 5);
        Assert.Equal(3, outcome.Edits.Count);
    }

    /// <summary>Each parameter of a lambda head is its own binder: renaming one leaves its sibling alone (#1670).</summary>
    [Fact]
    public void Rename_OneParameterOfATwoParameterLambda_RewritesOnlyThatParameter()
    {
        const string source = """
            module Edge.Lambdas

            pure Total(xs: List<Integer>): Integer
            {
              let doubled = xs.map(n => n * 2)
              return doubled.fold(0, (acc, x) => acc + x)
            }
            """;
        var workspace = Workspace(("file:///lambdas.trulic", source));

        var outcome = RenameEngine.Rename(workspace, "file:///lambdas.trulic", 6, 44, "item");

        Assert.Null(outcome.Refusal);
        Assert.Equal(
            [(6, 32, 1, "item"), (6, 44, 1, "item")],
            outcome.Edits!.Select(e => (e.Line, e.Column, e.Length, e.NewText)).OrderBy(e => e.Column));
    }

    [Fact]
    public void PrepareRename_OnLetBindingDefinition_ReturnsRange()
    {
        var workspace = Workspace(("file:///lets.trulic", LetBindingModule));

        var outcome = RenameEngine.PrepareRename(workspace, "file:///lets.trulic", 5, 8);

        Assert.NotNull(outcome.Range);
        Assert.Equal("subtotal", outcome.Range.Placeholder);
    }

    // -------------------------------------------------------------------------
    // Extract: refuse when a free variable's type cannot be determined
    // -------------------------------------------------------------------------

    public static IEnumerable<object[]> UnknownLocalExtractionCells =>
        from expression in new[]
        {
            ("mystery + 1", "Integer"),
            ("mystery > 1", "Boolean"),
            ("mystery == 1", "Boolean"),
            ("mystery > 1 ? 2 : 3", "Integer"),
            ("Some(mystery)", "Option<Integer>"),
        }
        from known in new[] { false, true }
        select new object[] { expression.Item1, expression.Item2, known };

    [Theory]
    [MemberData(nameof(UnknownLocalExtractionCells))]
    public void ExtractFunction_FreeVariableWithUndeterminableType_Refused(string expression, string result, bool known)
    {
        Assert.Equal(10, UnknownLocalExtractionCells.Count());
        var initializer = known ? "data.fold(0, (acc, x) => acc + x)" : "data.fold(0)";
        var source = $$"""
            module Edge.Untypable

            pure Process(data: List<Integer>): {{result}}
            {
              let mystery = {{initializer}}
              return {{expression}}
            }
            """;
        var workspace = Workspace(("file:///untypable.trulic", source));

        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///untypable.trulic", 6, 10, 6, 10 + expression.Length, "Bump");

        if (known)
        {
            Assert.Null(outcome.Refusal);
            Assert.NotNull(outcome.Edits);
            Assert.Contains(outcome.Edits, edit => edit.NewText.Contains("pure Bump(mystery: Integer): " + result, StringComparison.Ordinal));
        }
        else
        {
            Assert.Null(outcome.Edits);
            Assert.NotNull(outcome.Refusal);
            Assert.Equal(DiagnosticCodes.ExtractInvalidSelection, outcome.Refusal.Code);
            Assert.Equal("Cannot extract: the type of 'mystery' cannot be determined, so the new function's parameter list would be a guess.", outcome.Refusal.Message);
        }
    }

    [Fact]
    public void LoadDiskDocument_OverOpenDocument_DoesNotClobberEditorState()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///doc.trulic", "module Edge.Open\n\ntype A: String\n");

        // A late disk load for the same URI must not replace the editor's content
        workspace.LoadDiskDocument("file:///doc.trulic", "module Edge.Disk\n\ntype B: String\n");

        Assert.True(workspace.IsOpenDocument("file:///doc.trulic"));
        Assert.Equal("Edge.Open", workspace.GetDocumentModule("file:///doc.trulic")!.Name);
    }
    [Fact]
    public void SubjectKeyword_It_IsRecorded_AsReferenceToTheEnclosingFunction()
    {
        // ADR-0012: both `it` occurrences in a forall law reference the subject
        // function `Sum`, so find-references and rename reach them.
        var source = """
            module Edge.It

            pure Sum(a: Integer, b: Integer): Integer
            {
              return a + b

              verify "addition commutes" forall (a, b) {
                assert it(a, b) == it(b, a)
              }
            }
            """;
        var workspace = Workspace(("file:///it.trulic", source));
        var graph = workspace.GetSymbolGraph();

        var refs = graph.GetReferences(new SymbolKey(SymbolKind.Function, "Edge.It", "", "Sum"));
        Assert.Equal(2, refs.Count);
        Assert.All(refs, r => Assert.Equal(UsageKind.SubjectKeyword, r.Usage));
    }

    [Fact]
    public void RenamingSubjectFunction_DoesNotRewriteTheItKeyword()
    {
        // ADR-0012: `it` references the subject function for find-references, but
        // rename must not rewrite the fixed keyword — doing so leaves an
        // unparsable verify row. Only the declaration and the body call move.
        var source = """
            module Edge.ItRename

            pure Sum(a: Integer, b: Integer): Integer
            {
              return a + b

              verify "addition commutes" forall (a, b) {
                assert it(a, b) == it(b, a)
              }
            }
            pure Caller(): Integer {
              return Sum(1, 2)
            }
            """;
        var workspace = Workspace(("file:///itrename.trulic", source));
        // Cursor on the `Sum` in the declaration `pure Sum(...)` (line 3, col 6).
        var outcome = RenameEngine.Rename(workspace, "file:///itrename.trulic", 3, 6, "Total");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        // Definition + the `Sum(1, 2)` body call — never the two `it` tokens.
        Assert.Equal(2, outcome.Edits!.Count);
        Assert.DoesNotContain(outcome.Edits!, e => e.Length == "it".Length);
    }
}
