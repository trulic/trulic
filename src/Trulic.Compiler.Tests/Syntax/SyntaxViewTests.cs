using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>The typed views of the lossless syntax tree expose each construct's parts, names, values,
/// and locations directly from CST nodes, and never throw on recovered trees.</summary>
public class SyntaxViewTests
{
    [Fact]
    public void Every_construct_and_corpus_module_exposes_views_without_throwing()
    {
        var modules = 0;
        var views = 0;
        foreach (var (_, source) in SyntaxTreeTests.Corpus().Concat(Constructs()))
        {
            var (module, _, tree) = TrulicParser.TryParseWithTree(source);
            if (module is null)
                continue;
            modules++;
            foreach (var node in tree.Root.DescendantNodes())
            {
                if (SyntaxView.Of(node) is not { } view)
                    continue;
                views++;
                _ = view.Location;
                _ = view.End;
                _ = view.WrittenLocation;
            }
        }
        Assert.True(modules > 200, $"only {modules} valid modules");
        Assert.True(views > 25000, $"only {views} views visited");
    }

    [Fact]
    public void A_parenthesized_left_operand_reads_through_its_parentheses()
    {
        var view = Expression<BinaryExpressionSyntax>("((a + b)) * c");

        Assert.Equal("*", view.Operator);
        var left = Assert.IsType<BinaryExpressionSyntax>(view.Left);
        Assert.Equal(("a", "+", "b"), (left.Left?.ToString(), left.Operator, left.Right?.ToString()));
        Assert.Equal(SyntaxKind.ParenthesizedExpression, view.Node.ChildNodes().First().Kind);
        // The Ast puts the product inside the parentheses, at `a`.
        Assert.Equal(new SourceLocation(4, 12), view.Location);
        Assert.Equal(new SourceLocation(4, 12), left.Location);
    }

    [Fact]
    public void A_chain_of_member_access_and_calls_nests_left_to_right()
    {
        var view = Expression<CallExpressionSyntax>("order.Lines.Select(l => l.Qty).Sum()");

        Assert.Empty(view.Arguments);
        var sum = Assert.IsType<MemberAccessExpressionSyntax>(view.Target);
        Assert.Equal("Sum", sum.MemberName);
        var select = Assert.IsType<CallExpressionSyntax>(sum.Object);
        var lambda = Assert.IsType<LambdaExpressionSyntax>(Assert.Single(select.Arguments));
        Assert.Equal(("l", "l.Qty"), (lambda.Parameter, lambda.Body?.ToString()));
        var lines = Assert.IsType<MemberAccessExpressionSyntax>(Assert.IsType<MemberAccessExpressionSyntax>(select.Target).Object);
        Assert.Equal("Lines", lines.MemberName);
        Assert.Equal("order", Assert.IsType<NameExpressionSyntax>(lines.Object).Name);
        Assert.All(new SyntaxView[] { view, sum, select, lines }, v => Assert.Equal(new SourceLocation(4, 10), v.Location));
    }

    [Fact]
    public void Else_if_reads_as_the_inner_if_with_no_else_block()
    {
        var (_, view) = Body("""
            if (x > 1) {
                return 1;
              } else if (x > 0) {
                return 2;
              } else {
                return 3;
              }
              return 0;
            """);
        var outer = Assert.IsType<IfStatementSyntax>(view.Statements[0]);

        Assert.Null(outer.ElseBlock);
        var inner = Assert.IsType<IfStatementSyntax>(outer.ElseIf);
        Assert.Equal("x > 0", inner.Condition?.ToString());
        Assert.Null(inner.ElseIf);
        Assert.Equal("return 3;", Assert.Single(inner.ElseBlock!.Statements).ToString());
    }

    [Fact]
    public void A_match_arm_reads_its_written_pattern_its_guard_and_its_body()
    {
        var (_, view) = Body("""
            return match x {
                n when n > 9 => 1,
                Some(m) => m,
                _ => 0,
              };
            """, "x: Option<Integer>");
        var match = Assert.IsType<MatchExpressionSyntax>(Assert.IsType<ReturnStatementSyntax>(view.Statements[0]).Value);

        var (bare, payload, wildcard) = (match.Arms[0], match.Arms[1], match.Arms[2]);
        Assert.Equal("n", Assert.IsType<NamePatternSyntax>(bare.Pattern).Name);
        Assert.Equal("n > 9", Assert.IsType<BinaryExpressionSyntax>(bare.Guard).ToString());
        Assert.Equal("1", Assert.IsType<ExpressionStatementSyntax>(bare.Body).Expression?.ToString());
        Assert.Equal("m", Assert.IsType<NamePatternSyntax>(Assert.IsType<SomePatternSyntax>(payload.Pattern).Value).Name);
        Assert.Null(payload.Guard);
        Assert.IsType<WildcardPatternSyntax>(wildcard.Pattern);
    }

    [Fact]
    public void A_verify_row_reads_its_inputs_and_each_expectation()
    {
        var function = Function("""
            pure F(a: Integer, b: Integer): Integer
              verify "rows" {
                (1, b: 2) == 3
                it(a: 1, b: 2) is not 4
                (0, 0) >= 0
              }
            {
              return a + b;
            }
            """);
        var rows = Assert.Single(function.VerifyBlocks).Assertions;

        Assert.Equal(["1", "b: 2"], rows[0].Inputs.Select(i => i.ToString()));
        Assert.Equal(["b"], Assert.IsType<FieldAssignmentSyntax>(rows[0].Inputs[1]).Path);
        Assert.Equal(("==", "3", false), (rows[0].Expected!.ComparisonOp, rows[0].Expected!.EqualityValue!.ToString(), rows[0].SubjectExplicit));
        Assert.Equal(("!=", true, true), (rows[1].Expected!.ComparisonOp, rows[1].Expected!.SpelledIs, rows[1].SubjectExplicit));
        Assert.Equal((">=", "0"), (rows[2].Expected!.ComparisonOp, rows[2].Expected!.EqualityValue!.ToString()));
    }

    [Fact]
    public void A_transition_reads_its_sources_target_guard_and_checks()
    {
        var (module, _, tree) = TrulicParser.TryParseWithTree("""
            module M

            error E {
              Late
            }

            union S {
              Open,
              Held(Days: Integer),
              Closed,
              transitions {
                Hold(days: Integer): Open => Held(days) when days > 0
                  check days < 30 rejects E.Late
                Close {
                  [Open, Held] => Closed
                }
                never Closed => Open because "final"
              }
            }
            """.Replace("\r\n", "\n"));
        var union = Assert.IsType<UnionDeclarationSyntax>(module!.Declarations[1]);
        var block = union.Transitions!;

        var hold = Assert.Single(block.Entries[0].Arrows);
        Assert.Equal(("Hold", "days"), (block.Entries[0].Name, Assert.Single(block.Entries[0].Params).Name));
        Assert.Equal("Open", Assert.IsType<CasePatternSyntax>(Assert.Single(hold.Sources)).Name);
        Assert.Equal(("Held(days)", "days > 0"), (hold.TargetVariant!.ToString(), hold.Guard!.ToString()));
        Assert.Equal("days < 30", Assert.Single(hold.Checks).Condition?.ToString());
        Assert.Equal(["Open", "Held"], Assert.Single(block.Entries[1].Arrows).Sources.Select(s => s.ToString()));
        var never = Assert.Single(block.Never);
        Assert.Equal(["Closed"], never.SourceVariants);
        Assert.Equal(("Open", "final"), (never.TargetVariant, never.Because));
    }

    [Fact]
    public void A_declaration_reads_its_doc_comment_and_tags_and_starts_after_them()
    {
        var (module, _, tree) = TrulicParser.TryParseWithTree("""
            module M

            tag Pii

            /// A customer.
            /// Two lines.
            @Pii
            shape Customer {
              /// The name.
              @Pii
              Name: String
            }
            """.Replace("\r\n", "\n"));
        var shape = Assert.IsType<ShapeDeclarationSyntax>(module!.Declarations[1]);

        Assert.Equal("A customer.\nTwo lines.", shape.Doc!.Text);
        Assert.Equal("Pii", Assert.Single(shape.Tags).Name);
        Assert.Equal(new SourceLocation(8, 1), shape.Location);
        var field = Assert.Single(shape.Fields);
        Assert.Equal(("Name", "String", "The name.", "Pii"), (field.Name, field.Type?.Name, field.Doc!.Text, Assert.Single(field.Tags).Name));
        Assert.Equal(new SourceLocation(11, 3), field.Location);
    }

    [Fact]
    public void Each_field_expectation_form_gives_either_a_value_or_a_predicate()
    {
        var function = Function("""
            pure F(o: Order): Order
              verify "forms" {
                (o) is { Lines: [], Total: > 0 && < 9, Home: { City: "Oslo" }, (Lines == []) }
              }
            {
              return o;
            }
            """);
        var items = Assert.Single(Assert.Single(function.VerifyBlocks).Assertions).Expected!.PatternItems!;

        var (equality, chain, nested, bare) = (items[0], items[1], items[2], items[3]);
        Assert.Equal(("[]", null), (equality.Value?.ToString(), equality.Predicate));
        Assert.Null(chain.Value);
        Assert.Equal("> 0 && < 9", Assert.IsType<BinaryPatternSyntax>(chain.Predicate).ToString());
        Assert.Equal(["Total"], chain.BoundPath);
        Assert.Null(nested.Value);
        var city = Assert.Single(Assert.IsType<NestedFieldExpectationSyntax>(nested.Predicate).Items);
        Assert.Equal(["City"], city.Path);
        Assert.Equal(("\"Oslo\"", null), (city.Value?.ToString(), city.Predicate));
        Assert.Equal((null, null, "Lines == []"), (bare.Path, bare.Value, bare.Predicate?.ToString()));
        Assert.Equal(new SourceLocation(5, 68), bare.Location);
    }

    [Fact]
    public void A_recovered_tree_reads_a_missing_part_as_null_and_reads_the_parts_after_it()
    {
        var body = SyntaxTree.Parse("module M\n\npure F(x: Integer): Integer {\n  let a = 1 + ;\n  let b = x.;\n  return a;\n}\n").Root;
        var statements = body.DescendantNodes().Where(n => n.Kind is SyntaxKind.LetStatement or SyntaxKind.ReturnStatement)
            .Select(n => (StatementSyntax)SyntaxView.Of(n)!).ToList();

        var sum = Assert.IsType<BinaryExpressionSyntax>(Assert.IsType<LetStatementSyntax>(statements[0]).Value);
        Assert.Equal(("1", "+", null), (sum.Left?.ToString(), sum.Operator, sum.Right));
        var member = Assert.IsType<MemberAccessExpressionSyntax>(Assert.IsType<LetStatementSyntax>(statements[1]).Value);
        Assert.Equal(("x", null, null), (member.Object?.ToString(), member.MemberToken, member.MemberName));
        Assert.Equal("a", Assert.IsType<NameExpressionSyntax>(Assert.IsType<ReturnStatementSyntax>(statements[2]).Value).Name);

        var shape = SyntaxTree.Parse("module M\n\nshape S {\n  A:\n  B: Integer\n}\n").Root;
        var fields = shape.DescendantNodes().Where(n => n.Kind == SyntaxKind.FieldDeclaration)
            .Select(n => (FieldDeclarationSyntax)SyntaxView.Of(n)!).ToList();
        Assert.Equal(("A", null), (fields[0].Name, fields[0].Type?.Name));
        Assert.Equal(("B", "Integer"), (fields[1].Name, fields[1].Type?.Name));
    }

    [Fact]
    public void Empty_parentheses_read_as_a_missing_value_and_stay_in_the_tree()
    {
        var root = SyntaxTree.Parse("module M\n\npure F(x: Integer): Integer {\n  return ();\n}\n").Root;
        var statement = Assert.IsType<ReturnStatementSyntax>(SyntaxView.Of(root.DescendantNodes().First(n => n.Kind == SyntaxKind.ReturnStatement)));

        Assert.Null(statement.Value);
        Assert.IsType<ParenthesizedExpressionSyntax>(SyntaxView.Of(statement.Node.ChildNode(SyntaxKind.ParenthesizedExpression)));
        Assert.Null(Assert.IsType<ParenthesizedExpressionSyntax>(SyntaxView.Of(statement.Node.ChildNode(SyntaxKind.ParenthesizedExpression))).Expression);

        var match = SyntaxTree.Parse("module M\n\npure F(x: Integer): Integer {\n  return match x {\n    () => 1,\n    _ => 0,\n  };\n}\n").Root;
        var arm = Assert.IsType<MatchArmSyntax>(SyntaxView.Of(match.DescendantNodes().First(n => n.Kind == SyntaxKind.MatchArm)));
        Assert.Null(arm.Pattern);
        Assert.IsType<ParenthesizedPatternSyntax>(SyntaxView.Of(arm.Node.ChildNode(SyntaxKind.ParenthesizedPattern)));
    }

    [Fact]
    public void A_missing_module_or_import_path_reads_as_null()
    {
        var module = (ModuleSyntax)SyntaxView.Of(SyntaxTree.Parse("module\n").Root.ChildNode(SyntaxKind.Module))!;
        Assert.Null(module.Name);

        var withImport = (ModuleSyntax)SyntaxView.Of(SyntaxTree.Parse("module M\n\nimport\n").Root.ChildNode(SyntaxKind.Module))!;
        Assert.Equal("M", withImport.Name);
        Assert.Null(Assert.Single(withImport.Imports).ModulePath);
    }

    [Fact]
    public void Two_views_of_one_node_are_equal_and_share_the_node_that_a_lookup_keys_on()
    {
        var view = Expression<BinaryExpressionSyntax>("a + 1");
        var again = (BinaryExpressionSyntax)SyntaxView.Of(view.Node)!;

        Assert.Equal(view, again);
        Assert.Same(view.Node, again.Node);
        Assert.Same(view.Left!.Node, again.Left!.Node);
    }

    [Fact]
    public void Function_clause_locations_and_rejects_channels_match_written_syntax()
    {
        var (module, _, tree) = TrulicParser.TryParseWithTree("""
            module M

            error E1 { A }
            error E2 { B }

            contextual F(amount: Integer): Integer
              rejects E1 | E2
              using [Clock]
              fulfills ("REQ-1")
              check amount > 0 rejects E1.A because "positive"
            {
              return amount;
            }

            extern Host(x: Integer): Integer
              because "host provides it"
            """.Replace("\r\n", "\n"));
        var syntax = ModuleSyntax.Of(tree)!;
        var fn = Assert.IsType<FunctionDeclarationSyntax>(syntax.Declarations[2]);
        var ext = Assert.IsType<FunctionDeclarationSyntax>(syntax.Declarations[3]);

        Assert.Equal(["E1", "E2"], fn.RejectsChannels.Select(t => t.Name));
        Assert.Equal("E1", fn.Rejects?.Name);
        Assert.Equal(["E2"], fn.MoreRejects.Select(t => t.Name));
        Assert.Equal(new SourceLocation(7, 3), fn.RejectsClauseLocation);
        Assert.Equal(new SourceLocation(8, 3), fn.CapabilitiesClauseLocation);
        Assert.Equal(new SourceLocation(9, 3), fn.FulfillsClauseLocation);
        Assert.Null(fn.BecauseClauseLocation);
        Assert.Equal(fn.Params[0].NameToken!.EndLocation, fn.Params[0].NameEnd);
        Assert.NotNull(fn.Checks[0].BecauseClauseLocation);
        Assert.Equal(new SourceLocation(16, 3), ext.BecauseClauseLocation);
    }

    [Fact]
    public void Enum_effective_discriminants_and_wire_strings_match_written_enum()
    {
        var (_, _, tree) = TrulicParser.TryParseWithTree("""
            module M

            enum Status {
              Pending = 10 as "pending",
              Active,
              Closed = 99
            }
            """.Replace("\r\n", "\n"));
        var en = Assert.IsType<EnumDeclarationSyntax>(ModuleSyntax.Of(tree)!.Declarations[0]);

        Assert.Equal(int.MaxValue, EnumDeclarationSyntax.MaxDiscriminant);
        Assert.Equal(
            [("Pending", 10L, "pending"), ("Active", 11L, "Active"), ("Closed", 99L, "Closed")],
            en.EffectiveDiscriminants().Select(p => (p.Member.Name, p.Value, p.Member.WireString)));
    }

    [Fact]
    public void Qualified_names_member_access_and_field_mappings_expose_spans_and_spelling()
    {
        var (module, diags, tree) = TrulicParser.TryParseWithTree("""
            module M

            trait HasCity {
              City: String
            }

            shape Address {
              City: String
            }

            shape Order : HasCity {
              Home: Address
              implement HasCity {
                City = Home.City
              }
            }

            union Opt<T> {
              Box(Value: T)
              Empty
            }

            pure F(o: Order): String {
              let v = Opt<Integer>.Empty;
              return (o.Home).City;
            }
            """.Replace("\r\n", "\n"));
        Assert.Empty(diags);
        var syntax = ModuleSyntax.Of(tree)!;
        var order = Assert.IsType<ShapeDeclarationSyntax>(syntax.Declarations[2]);
        var impl = Assert.Single(order.ImplementBlocks);
        var mapping = Assert.Single(impl.Mappings);
        Assert.Equal("HasCity", impl.TraitNameToken?.Value);
        Assert.Equal("City", mapping.TraitFieldToken?.Value);
        Assert.Equal(new SourceLocation(14, 5), mapping.Location);
        Assert.Equal(["Home", "City"], mapping.SourcePathTokens.Select(t => t.Value));

        var fn = Assert.IsType<FunctionDeclarationSyntax>(syntax.Declarations[4]);
        var letStmt = Assert.IsType<LetStatementSyntax>(fn.Body!.Statements[0]);
        Assert.Equal(letStmt.NameToken!.EndLocation, letStmt.NameEnd);
        var qid = Assert.IsType<QualifiedNameExpressionSyntax>(letStmt.Value);
        Assert.Equal("Opt<Integer>.Empty", qid.Spelling());
        Assert.Equal(2, qid.PartSpans.Count);
        Assert.Equal(qid.PartSpans[1], qid.PartSpan(1));
        Assert.Null(qid.PartSpan(2));

        var retVal = Assert.IsType<MemberAccessExpressionSyntax>(Assert.IsType<ReturnStatementSyntax>(fn.Body.Statements[1]).Value);
        Assert.Equal("City", retVal.MemberName);
        Assert.Equal(retVal.MemberToken!.Location, retVal.MemberLocation);
        Assert.Equal(new NameSpan(retVal.MemberToken.Location, retVal.MemberToken.EndLocation), retVal.MemberSpan);
    }

    [Fact]
    public void Pattern_and_statement_desugaring_views_expose_lowerable_properties()
    {
        var (_, _, tree) = TrulicParser.TryParseWithTree("""
            module M

            shape Address {
              City: String
            }

            shape Order {
              Home: Address
            }

            union Shape {
              Square(Side: Integer)
            }

            pure F(o: Order, s: Shape, n: Integer): Integer {
              let a = match s {
                Square q { Side: w, } => w,
              };
              let b = match o {
                Order { Home.City: c } => 1,
              };
              let d = match n {
                -(42) => 1,
                -n => 2,
                _ => 0,
              };
              if (n > 0) {
                return a;
              } else if (n < 0) {
                return b;
              } else {
                return d;
              }
            }
            """.Replace("\r\n", "\n"));
        var fn = Assert.IsType<FunctionDeclarationSyntax>(ModuleSyntax.Of(tree)!.Declarations[3]);

        var boundMatch = Assert.IsType<MatchExpressionSyntax>(Assert.IsType<LetStatementSyntax>(fn.Body!.Statements[0]).Value);
        var boundCase = Assert.IsType<BoundCasePatternSyntax>(boundMatch.Arms[0].Pattern);
        Assert.True(boundCase.HasPayload);
        Assert.True(boundCase.TrailingComma);
        Assert.Equal(boundCase.NameToken!.Location, boundCase.NameLocation);
        Assert.Equal(new NameSpan(boundCase.NameToken.Location, boundCase.NameToken.EndLocation), boundCase.NameSpan);
        Assert.True(boundCase.Fields![0].IsFieldPattern);

        var recMatch = Assert.IsType<MatchExpressionSyntax>(Assert.IsType<LetStatementSyntax>(fn.Body.Statements[1]).Value);
        var recPat = Assert.IsType<RecordPatternSyntax>(recMatch.Arms[0].Pattern);
        Assert.True(recPat.HasDottedFields);
        Assert.Equal(2, recPat.Fields[0].PartSpans.Count);
        Assert.Equal(recPat.Fields[0].PartSpans[0], recPat.Fields[0].PartSpan(0));

        var signMatch = Assert.IsType<MatchExpressionSyntax>(Assert.IsType<LetStatementSyntax>(fn.Body.Statements[2]).Value);
        var folded = Assert.IsType<UnaryPatternSyntax>(signMatch.Arms[0].Pattern);
        Assert.Equal((LiteralKind.Integer, "-42"), folded.FoldedSignedLiteral);
        var notFolded = Assert.IsType<UnaryPatternSyntax>(signMatch.Arms[1].Pattern);
        Assert.Null(notFolded.FoldedSignedLiteral);

        var outerIf = Assert.IsType<IfStatementSyntax>(fn.Body.Statements[3]);
        Assert.True(outerIf.IsElseIf);
        Assert.False(outerIf.ElseIf!.IsElseIf);
    }

    [Fact]
    public void Verify_transition_and_projection_views_expose_locations_and_lookup_helpers()
    {
        var (module, _, tree) = TrulicParser.TryParseWithTree("""
            module M

            error E { Bad }

            union Ev {
              Ping
            }

            union State {
              Draft,
              Live,
              Done,
              transitions {
                using [Clock]
                init Draft
                Publish {
                  Draft => Live
                }
                Ev {
                  Ping {
                    Live => Done
                  }
                }
                never Done => Draft because "final"
                verify "go" {
                  Publish((Draft)) is Live
                }
              }
            }

            pure Add(a: Integer, b: Integer): Integer
              verify "inputs" {
                ((1), b: 2) == 3
              }
              verify "all" forall (x: Integer) {
                (x, 0) == x
              }
            {
              return a + b;
            }

            projection Counter handles Ev rejects E {
              init {
                Count: 0
              }
              when Ping(e) {
                return self;
              }
            }
            """.Replace("\r\n", "\n"));
        var syntax = ModuleSyntax.Of(tree)!;

        var union = Assert.IsType<UnionDeclarationSyntax>(syntax.Declarations[2]);
        var transitions = union.Transitions!;
        Assert.Equal(new SourceLocation(15, 5), transitions.InitLocation);
        Assert.NotNull(transitions.CapabilitiesClauseLocation);
        Assert.Equal("Draft", transitions.StartState);
        Assert.Equal("Draft", transitions.StartStateOf(null));
        Assert.Equal(transitions.Entries[0], transitions.EntryNamed("Publish"));
        Assert.Null(transitions.EntryNamed("Missing"));
        Assert.Equal(new SourceLocation(16, 13), transitions.Entries[0].OpeningBraceLocation);
        Assert.Equal(["Draft"], transitions.Entries[0].Arrows[0].SourceVariants);

        var fact = Assert.Single(Assert.Single(transitions.Handles).Facts);
        Assert.Equal("Ping", fact.Name);
        Assert.Equal(new SourceLocation(20, 12), fact.OpeningBraceLocation);

        var never = Assert.Single(transitions.Never);
        Assert.Equal(new SourceLocation(24, 5), never.HeaderLocation);

        var transRow = Assert.Single(Assert.Single(transitions.VerifyBlocks).Assertions);
        var head = transRow.TransitionHead();
        Assert.NotNull(head);
        Assert.Equal(transitions.Entries[0], transitions.EntryCalledBy(head!));
        Assert.NotEqual(head.Arguments[0].Location, head.Arguments[0].WrittenLocation);

        var fn = Assert.IsType<FunctionDeclarationSyntax>(syntax.Declarations[3]);
        var row = Assert.Single(fn.VerifyBlocks[0].Assertions);
        Assert.NotNull(row.Inputs[0].WrittenLocation);
        Assert.NotEqual(row.Inputs[0].Location, row.Inputs[0].WrittenLocation);
        Assert.True(Assert.IsType<FieldAssignmentSyntax>(row.Inputs[1]).IsLabeledInput);

        var forall = Assert.Single(fn.ForallBlocks);
        Assert.Equal(new SourceLocation(35, 36), forall.OpeningBraceLocation);
        Assert.Equal(forall.Bindings[0].NameToken!.EndLocation, forall.Bindings[0].NameEnd);

        var proj = Assert.IsType<ProjectionDeclarationSyntax>(syntax.Declarations[4]);
        Assert.NotNull(proj.InitLocation);
        Assert.NotNull(proj.InitEnd);
        Assert.NotNull(proj.RejectsClauseLocation);
        Assert.Equal("Ping", proj.Handlers[0].EventVariantNameToken?.Value);
        Assert.Equal("e", proj.Handlers[0].BindingNameToken?.Value);
    }

    [Fact]
    public void Field_expectation_exposes_path_spans_and_nested_block()
    {
        var function = Function("""
            pure F(o: Order): Order
              verify "forms" {
                (o) is { Lines: > 0 && < 9, Home: { City: "Oslo", } }
              }
            {
              return o;
            }
            """);
        var items = Assert.Single(Assert.Single(function.VerifyBlocks).Assertions).Expected!.PatternItems!;

        Assert.Equal(["Lines"], items[0].PathTokens.Select(t => t.Value));
        Assert.NotNull(items[0].PathSpan(0));
        Assert.Null(items[0].PathSpan(1));
        Assert.Equal(items[0].PathSpan(0), Assert.Single(items[0].BoundPathSpans!));
        Assert.Null(items[0].Nested);

        Assert.Null(items[1].BoundPathSpans);
        Assert.NotNull(items[1].Nested);
        Assert.True(items[1].Nested!.TrailingComma);
    }

    [Fact]
    public void Type_reference_view_formats_and_converts_to_type_name()
    {
        var function = Function("""
            pure F(xs: List<Option<Integer>>): Map<String, Integer> {
              return Map<String, Integer> {};
            }
            """);
        var paramType = function.Params[0].Type!;
        var returnType = function.ReturnType!;

        Assert.Equal("List<Option<Integer>>", paramType.Format());
        Assert.Equal(new TypeName("List", [new TypeName("Option", [TypeName.Simple("Integer")])]), paramType.ToTypeName());
        Assert.Equal("Map<String, Integer>", returnType.Format());
        Assert.Equal(returnType.Format(), returnType.ToTypeName().Format());
        Assert.True(TypeReferenceSyntax.StructurallyEquals(paramType, paramType));
        Assert.False(TypeReferenceSyntax.StructurallyEquals(paramType, returnType));
    }

    [Fact]
    public void Source_module_exposes_syntax_and_resolved_identity_without_cloning_ast()
    {
        var parsed = SourceModule.Parse("extern module Auth impl \"auth.cs\"\n\nextern Check(x: Integer): Boolean\n  because \"host\"\n", "/tmp/auth.trulic");

        Assert.NotNull(parsed.Syntax);
        Assert.Equal("Auth", parsed.Syntax!.Name);
        Assert.True(parsed.Syntax.IsExtern);
        Assert.Same(parsed, parsed.WithResolvedIdentity("Auth", ["auth.cs"]));

        var resolved = parsed.WithResolvedIdentity("App.Security.Auth", ["/abs/auth.cs"]);
        Assert.NotSame(parsed, resolved);
        Assert.Equal("App.Security.Auth", resolved.Name);
        Assert.Equal(["/abs/auth.cs"], resolved.ImplPaths);
        Assert.Same(parsed.Module, resolved.Module);
        Assert.Same(parsed.Tree, resolved.Tree);
        Assert.Same(parsed.Syntax, resolved.Syntax);
        Assert.Equal("Auth", parsed.Name);
        Assert.Equal(["auth.cs"], parsed.ImplPaths);
    }

    [Fact]
    public void Newly_added_accessors_do_not_throw_on_recovered_trees()
    {
        var tree = SyntaxTree.Parse("module M\n\nenum E {\n  A =\n}\n\npure F(x: ): Integer\n  rejects\n  using\n{\n  let y =\n  if (x) {\n    return x.;\n  }\n}\n");
        var module = ModuleSyntax.Of(tree)!;

        var en = Assert.IsType<EnumDeclarationSyntax>(module.Declarations[0]);
        Assert.Single(en.EffectiveDiscriminants());
        Assert.Equal("A", en.Members[0].WireString);

        var fn = Assert.IsType<FunctionDeclarationSyntax>(module.Declarations[1]);
        _ = fn.RejectsChannels;
        _ = fn.MoreRejects;
        _ = fn.Rejects;
        _ = fn.RejectsClauseLocation;
        _ = fn.CapabilitiesClauseLocation;
        _ = fn.FulfillsClauseLocation;
        _ = fn.BecauseClauseLocation;
        foreach (var p in fn.Params)
            _ = p.NameEnd;

        foreach (var view in tree.Root.DescendantNodes().Select(SyntaxView.Of).Where(v => v is not null))
        {
            _ = view!.WrittenLocation;
            if (view is MemberAccessExpressionSyntax member)
            {
                _ = member.MemberLocation;
                _ = member.MemberSpan;
            }
        }
    }

    // Sources for the constructs that the corpus does not hold.
    internal static IEnumerable<(string Name, string Source)> Constructs()
    {
        const string declarations = """
            module M

            shape Line {
              Qty: Integer
              Note: String
            }

            shape Order {
              Items: List<Line>
              Home: Address
            }

            shape Address {
              City: String
              Zip: String
            }

            shape Box<T> {
              Value: T
            }

            union Shape {
              Circle(Radius: Integer),
              Square(Side: Integer),
            }

            union Ev {
              Ping
            }

            """;
        string[] bodies =
        [
            "pure Fix(o: Order): Order {\n  return o with { Items[0].Qty: 1, Items[1].Note: \"x\", };\n}\n",
            "pure Pick(s: Shape): Integer {\n  return match s {\n    Circle c(r) => r,\n    Circle whole() => 0,\n    Square q { Side: w } => w,\n  };\n}\n",
            "pure Sign(n: Integer): Integer {\n  return match n {\n    -(1) => 1,\n    (2) => 2,\n    -n => 3,\n    1 + 2 => 4,\n    m.Abs => 5,\n    _ => 0,\n  };\n}\n",
            "pure Many(xs: List<Integer>): Integer {\n  return match xs {\n    [a, b] => a,\n    _ => 0,\n  };\n}\n",
            "pure Unbox(b: Box<Integer>): Integer {\n  return match b {\n    Box<Integer> x => 1,\n    Box<Integer> whole { Value: v } => v,\n    _ => 0,\n  };\n}\n",
            "pure City(o: Order): String {\n  return match o {\n    Order { Home.City: c, Home.Zip: z } => c,\n  };\n}\n",
            "pure Same(o: Order): Order\n  verify \"nested\" {\n    (Order { Items: [], Home: Address { City: \"Oslo\", Zip: \"1\" } }) is { Home: { City: \"Oslo\", Zip: > \"0\" && < \"9\" } }\n    (Order { Items: [], Home: Address { City: \"Oslo\", Zip: \"1\" } }) is not Order { Items: [], Home: Address { City: \"Rome\", Zip: \"1\" } }\n  }\n{\n  return o;\n}\n",
            "union S {\n  A\n  B\n\n  transitions {\n    init A\n    Ev {\n      Ping: A => B when true\n      Ping: _ => unchanged\n    }\n\n    verify \"rows\" {\n      [Ev.Ping] from B is B\n    }\n  }\n}\n",
            "union T {\n  A\n  B\n\n  transitions {\n    Go: A => B\n    forbidden {\n      B => A because \"one way\"\n    }\n  }\n}\n",

            // Parentheses on the left edge: the Ast starts some constructs at their `(` and some inside it.
            "pure Round(x: Decimal): Decimal {\n  return (x) rounded HalfUp to 0;\n}\n",
            "pure Band(n: Integer, s: Shape): Integer {\n  let a = match n {\n    (> 0) && (< 5) => 1,\n    ((> 5)) || (< 0) => 2,\n    (m).Abs => 3,\n    _ => 0,\n  };\n  return match s {\n    (Circle)(r) => r,\n    _ => a,\n  };\n}\n",
            "pure Paren(x: Integer, o: Order, f: Integer): Integer {\n  let a = if (x > 0) { (x) + 1 } else { (x) };\n  let b = (x).Abs + (o.Items)[0].Qty + (f)(1);\n  let c = (o) with { Home: o.Home };\n  (o).Home;\n  return (a) * b;\n}\n",
            "pure Keys(): Map<String, Integer> {\n  return Map<String, Integer> { (\"a\"): 1, (\"b\") + \"c\": 2 };\n}\n",
            "pure Same(o: Order): Order\n  verify \"items\" {\n    (o) is { (Items == []), Home: { City: \"Oslo\" }, Home.Zip: > \"0\" && < \"9\", Home.City: \"Oslo\" }\n    (o) is { ((Items == [])) }\n  }\n{\n  return o;\n}\n",
            "pure Quiet(x: Integer): Integer\n  verify \"no events\" {\n    (1) == 1 emits []\n  }\n{\n  return x;\n}\n",
        ];

        for (var i = 0; i < bodies.Length; i++)
            yield return ($"construct {i}", declarations + bodies[i]);
    }

    private static T Expression<T>(string expression) where T : SyntaxView
    {
        var (_, block) = Body($"return {expression};", "a: Integer, b: Integer, c: Integer, order: Order");
        return Assert.IsType<T>(Assert.IsType<ReturnStatementSyntax>(block.Statements[0]).Value);
    }

    private static (FunctionDeclarationSyntax Function, BlockSyntax Body) Body(string body, string parameters = "x: Integer")
    {
        var function = Function($$"""
            pure F({{parameters}}): Integer {
              {{body}}
            }
            """);
        return (function, function.Body!);
    }

    private static FunctionDeclarationSyntax Function(string declaration)
    {
        // The function starts on line 3, so a test can name its locations.
        var source = ("module M\n\n" + declaration + "\n\nshape Order {\n  Lines: List<Line>\n}\n\nshape Line {\n  Qty: Integer\n}\n")
            .Replace("\r\n", "\n");
        var (module, _, _) = TrulicParser.TryParseWithTree(source);
        Assert.NotNull(module);
        return Assert.IsType<FunctionDeclarationSyntax>(module.Declarations[0]);
    }

}
