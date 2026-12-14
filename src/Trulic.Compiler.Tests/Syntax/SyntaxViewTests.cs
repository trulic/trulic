using System.Collections;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>The typed views of the lossless tree read what the Ast records hold: for every Ast node of a
/// valid module that the parser did not make up, each accessor of its view gives the same child nodes,
/// names, values and location as the record's field.</summary>
public class SyntaxViewTests
{
    [Fact]
    public void Every_written_ast_node_reads_the_same_through_its_view()
    {
        var diff = new Differ();
        var modules = 0;
        foreach (var (name, source) in SyntaxTreeTests.Corpus())
        {
            var (module, _, tree) = TrulicParser.TryParseWithTree(source);
            if (module is null)
                continue;
            modules++;
            diff.Module(name, tree.AstMap!);
            foreach (var node in Reachable(module))
                diff.Compare(node);
        }
        Assert.True(modules > 200, $"only {modules} valid modules");
        Assert.True(diff.Written > 25000, $"only {diff.Written} written nodes");
        foreach (var (name, source) in Constructs())
        {
            var (module, diagnostics, tree) = TrulicParser.TryParseWithTree(source);
            Assert.True(module is not null, name + ": " + string.Join("\n", diagnostics.Select(d => d.Message)));
            diff.Module(name, tree.AstMap!);
            foreach (var node in Reachable(module))
                diff.Compare(node);
        }

        // Every record of `Ast/`, compared through its view.
        Assert.Equal(
            typeof(AstNode).Assembly.GetTypes()
                .Where(t => t.IsSubclassOf(typeof(AstNode)) && !t.IsAbstract && t.Namespace == typeof(AstNode).Namespace).Select(t => t.Name)
                .OrderBy(n => n, StringComparer.Ordinal),
            diff.Types.Keys);
        Assert.True(diff.Accessors > 100000, $"only {diff.Accessors} accessors compared");
        Assert.True(diff.Mismatches.Count == 0, string.Join("\n", diff.Mismatches));
        Assert.Equal(
            [
                "BinaryExpr in BinaryExpr.Left: the view gives the written FieldComparisonExpectation",
                "BinaryExpr in BinaryExpr.Right: the view gives the written FieldComparisonExpectation",
                "BindingPattern in MatchArm.Pattern: the view gives the written NamePattern",
                "LiteralExpr: the view gives the sign and the parenthesized number apart",
                "NeverTransitionEntry.End: the Ast ends the last claim of a `forbidden { … }` block at its `}`",
                "TypeRef in BindingPattern.Case: the view gives the written CasePattern",
                "VerifyPatternItem.Field: the view gives the written path and value",
                "VerifyPatternItem.Predicate: the view gives the written field comparison",
                "VerifyPatternItem.Predicate: the view gives the written nested items, which the Ast joins with `&&`",
            ],
            diff.Documented.Keys);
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
        var union = Assert.IsType<UnionDeclarationSyntax>(SyntaxView.Of(tree.AstMap!.NodeOf(module!.Declarations[1])));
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
        var shape = Assert.IsType<ShapeDeclarationSyntax>(SyntaxView.Of(tree.AstMap!.NodeOf(module!.Declarations[1])));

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
        var fnAst = Assert.IsType<FunctionDecl>(module!.Declarations[2]);
        var ext = Assert.IsType<FunctionDeclarationSyntax>(syntax.Declarations[3]);
        var extAst = Assert.IsType<FunctionDecl>(module.Declarations[3]);

        Assert.Equal(["E1", "E2"], fn.RejectsChannels.Select(t => t.Name));
        Assert.Equal("E1", fn.Rejects?.Name);
        Assert.Equal(["E2"], fn.MoreRejects.Select(t => t.Name));
        Assert.Equal(fnAst.RejectsClauseLocation, fn.RejectsClauseLocation);
        Assert.Equal(fnAst.CapabilitiesClauseLocation, fn.CapabilitiesClauseLocation);
        Assert.Equal(fnAst.FulfillsClauseLocation, fn.FulfillsClauseLocation);
        Assert.Null(fn.BecauseClauseLocation);
        Assert.Equal(fnAst.Params[0].NameEnd, fn.Params[0].NameEnd);
        Assert.NotNull(fn.Checks[0].BecauseClauseLocation);
        Assert.Equal(extAst.BecauseClauseLocation, ext.BecauseClauseLocation);
    }

    [Fact]
    public void Enum_effective_discriminants_and_wire_strings_match_ast()
    {
        var (module, _, tree) = TrulicParser.TryParseWithTree("""
            module M

            enum Status {
              Pending = 10 as "pending",
              Active,
              Closed = 99
            }
            """.Replace("\r\n", "\n"));
        var en = Assert.IsType<EnumDeclarationSyntax>(ModuleSyntax.Of(tree)!.Declarations[0]);
        var enAst = Assert.IsType<EnumDecl>(module!.Declarations[0]);

        Assert.Equal(EnumDecl.MaxDiscriminant, EnumDeclarationSyntax.MaxDiscriminant);
        Assert.Equal(
            enAst.EffectiveDiscriminants().Select(p => ((string?)p.Member.Name, p.Value, (string?)p.Member.WireString)),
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
        var orderAst = Assert.IsType<ShapeDecl>(module!.Declarations[2]);
        var impl = Assert.Single(order.ImplementBlocks);
        var mapping = Assert.Single(impl.Mappings);
        Assert.Equal("HasCity", impl.TraitNameToken?.Value);
        Assert.Equal("City", mapping.TraitFieldToken?.Value);
        Assert.Equal(orderAst.ImplementBlocks[0].Mappings[0].Location, mapping.Location);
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
        var unionAst = Assert.IsType<UnionDecl>(module!.Declarations[2]);
        var transitions = union.Transitions!;
        var transitionsAst = unionAst.Transitions!;
        Assert.Equal(transitionsAst.InitLocation, transitions.InitLocation);
        Assert.NotNull(transitions.CapabilitiesClauseLocation);
        Assert.Equal("Draft", transitions.StartState);
        Assert.Equal("Draft", transitions.StartStateOf(null));
        Assert.Equal(transitions.Entries[0], transitions.EntryNamed("Publish"));
        Assert.Null(transitions.EntryNamed("Missing"));
        Assert.Equal(transitionsAst.Entries[0].OpeningBraceLocation, transitions.Entries[0].OpeningBraceLocation);
        Assert.Equal(["Draft"], transitions.Entries[0].Arrows[0].SourceVariants);

        var fact = Assert.Single(Assert.Single(transitions.Handles).Facts);
        var factAst = Assert.Single(Assert.Single(transitionsAst.Handles).Facts);
        Assert.Equal("Ping", fact.Name);
        Assert.Equal(factAst.OpeningBraceLocation, fact.OpeningBraceLocation);

        var never = Assert.Single(transitions.Never);
        Assert.Equal(transitionsAst.Never[0].HeaderLocation, never.HeaderLocation);

        var transRow = Assert.Single(Assert.Single(transitions.VerifyBlocks).Assertions);
        var head = transRow.TransitionHead();
        Assert.NotNull(head);
        Assert.Equal(transitions.Entries[0], transitions.EntryCalledBy(head!));
        Assert.NotEqual(head.Arguments[0].Location, head.Arguments[0].WrittenLocation);

        var fn = Assert.IsType<FunctionDeclarationSyntax>(syntax.Declarations[3]);
        var fnAst = Assert.IsType<FunctionDecl>(module.Declarations[3]);
        var row = Assert.Single(fn.VerifyBlocks[0].Assertions);
        Assert.Equal(fnAst.VerifyBlocks[0].Assertions[0].Inputs[0].WrittenLocation, row.Inputs[0].WrittenLocation);
        Assert.True(Assert.IsType<FieldAssignmentSyntax>(row.Inputs[1]).IsLabeledInput);

        var forall = Assert.Single(fn.ForallBlocks);
        var forallAst = Assert.Single(fnAst.ForallBlocks);
        Assert.Equal(forallAst.OpeningBraceLocation, forall.OpeningBraceLocation);
        Assert.Equal(forallAst.Bindings[0].NameEnd, forall.Bindings[0].NameEnd);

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
        var (module, _, tree) = TrulicParser.TryParseWithTree(source);
        Assert.NotNull(module);
        return Assert.IsType<FunctionDeclarationSyntax>(SyntaxView.Of(tree.AstMap!.NodeOf(module.Declarations[0])));
    }

    /// <summary>Compares each Ast node with its view, and counts what it compares and what differs.</summary>
    private sealed class Differ
    {
        private string _module = "";
        private AstSyntaxMap _map = null!;
        private string _type = "";
        private AstNode _node = null!;

        public int Written { get; private set; }

        public int Accessors { get; private set; }

        public SortedDictionary<string, int> Types { get; } = new(StringComparer.Ordinal);

        public SortedDictionary<string, int> Documented { get; } = new(StringComparer.Ordinal);

        public List<string> Mismatches { get; } = [];

        public void Module(string name, AstSyntaxMap map) => (_module, _map) = (name, map);

        public void Compare(AstNode node)
        {
            if (_map.NodeOf(node) is not { } syntax || _map.IsDesugared(node))
                return;
            (_type, _node) = (node.GetType().Name, node);
            Written++;
            Types[_type] = Types.TryGetValue(_type, out var count) ? count + 1 : 1;
            if (SyntaxView.Of(syntax) is not { } view)
            {
                Fail("view", $"no view of {syntax.Kind}");
                return;
            }
            Value("Location", node.Location, view.Location);
            Value("WrittenLocation", node.WrittenLocation, view.WrittenLocation);
            if (node is NeverTransitionEntry && syntax.Parent?.Kind == SyntaxKind.NeverBlock && !Equals(node.End, view.End))
                Document("NeverTransitionEntry.End: the Ast ends the last claim of a `forbidden { … }` block at its `}`");
            else if (node.End is { } end)
                Value("End", end, view.End);
            Fields(node, view);
        }

        private void Fields(AstNode node, SyntaxView view)
        {
            switch (node, view)
            {
                case (LiteralExpr l, LiteralExpressionSyntax v):
                    Value("Kind", l.Kind, v.LiteralKind);
                    Value("RawValue", l.RawValue, v.RawValue);
                    break;
                case (LiteralExpr l, LiteralPatternSyntax v):
                    Value("Kind", l.Kind, v.LiteralKind);
                    Value("RawValue", l.RawValue, v.RawValue);
                    break;
                case (LiteralExpr l, UnaryPatternSyntax v):
                    Document("LiteralExpr: the view gives the sign and the parenthesized number apart");
                    Value("RawValue", l.RawValue, v.Operator + ((LiteralPatternSyntax)v.Operand!).RawValue);
                    Value("FoldedSignedLiteral", (l.Kind, l.RawValue), v.FoldedSignedLiteral);
                    break;
                case (IdentifierExpr i, NameExpressionSyntax v):
                    Value("Name", i.Name, v.Name);
                    break;
                case (IdentifierExpr i, NamePatternSyntax v):
                    Value("Name", i.Name, v.Name);
                    break;
                case (IdentifierExpr i, WildcardPatternSyntax v):
                    Value("Name", i.Name, v.Name);
                    break;
                case (IdentifierExpr i, CasePatternSyntax v):
                    Value("Name", i.Name, v.Name);
                    break;
                case (QualifiedIdentifierExpr q, QualifiedNameExpressionSyntax v):
                    Strings("Parts", q.Parts, v.Parts);
                    Nodes("HeadTypeArguments", q.HeadTypeArguments, v.HeadTypeArguments);
                    Value("Spelling", q.Spelling(), v.Spelling());
                    if (q.PartSpans is { } qSpans)
                        Value("PartSpans", qSpans.SequenceEqual(v.PartSpans), true);
                    break;
                case (QualifiedIdentifierExpr q, CasePatternSyntax v):
                    Strings("Parts", q.Parts, v.Parts);
                    Nodes("HeadTypeArguments", q.HeadTypeArguments, v.HeadTypeArguments);
                    Value("Spelling", q.Spelling(), v.Spelling());
                    if (q.PartSpans is { } cSpans)
                        Value("PartSpans", cSpans.SequenceEqual(v.PartSpans), true);
                    break;
                case (ItExpr, ItExpressionSyntax):
                    break;
                case (BinaryExpr b, BinaryExpressionSyntax v):
                    Child("Left", b.Left, v.Left);
                    Value("Operator", b.Operator, v.Operator);
                    Child("Right", b.Right, v.Right);
                    break;
                case (BinaryExpr b, BinaryPatternSyntax v):
                    Child("Left", b.Left, v.Left);
                    Value("Operator", b.Operator, v.Operator);
                    Child("Right", b.Right, v.Right);
                    break;
                case (BinaryExpr b, ComparisonPatternSyntax v):
                    Value("Operator", b.Operator, v.Operator);
                    Child("Right", b.Right, v.Right);
                    break;
                case (UnaryExpr u, UnaryExpressionSyntax v):
                    Value("Operator", u.Operator, v.Operator);
                    Child("Operand", u.Operand, v.Operand);
                    break;
                case (UnaryExpr u, UnaryPatternSyntax v):
                    Value("Operator", u.Operator, v.Operator);
                    Child("Operand", u.Operand, v.Operand);
                    break;
                case (CallExpr c, CallExpressionSyntax v):
                    Child("Target", c.Target, v.Target);
                    Nodes("Arguments", c.Arguments, v.Arguments);
                    break;
                case (CallExpr c, CasePayloadPatternSyntax v):
                    Child("Target", c.Target, v.Target);
                    Nodes("Arguments", c.Arguments, v.Arguments);
                    break;
                case (MemberAccessExpr m, MemberAccessExpressionSyntax v):
                    Child("Object", m.Object, v.Object);
                    Value("MemberName", m.MemberName, v.MemberName);
                    Value("MemberSpan", m.MemberSpan, v.MemberSpan);
                    Value("MemberLocation", m.MemberSpan?.Start, v.MemberLocation);
                    break;
                case (MemberAccessExpr m, MemberAccessPatternSyntax v):
                    Child("Object", m.Object, v.Object);
                    Value("MemberName", m.MemberName, v.MemberName);
                    Value("MemberSpan", m.MemberSpan, v.MemberSpan);
                    Value("MemberLocation", m.MemberSpan?.Start, v.MemberLocation);
                    break;
                case (IndexExpr i, IndexExpressionSyntax v):
                    Child("Collection", i.Collection, v.Collection);
                    Child("Index", i.Index, v.Index);
                    break;
                case (FieldAssignment f, FieldAssignmentSyntax v):
                    Strings("Path", f.Path, v.Path);
                    if (f.PartSpans is { } fSpans)
                        Value("PartSpans", fSpans.SequenceEqual(v.PartSpans), true);
                    Child("Key", f.Key, v.Key);
                    Child("Value", f.Value, v.Value);
                    Value("IsMapEntry", f.IsMapEntry, v.IsMapEntry);
                    break;
                case (PathSegment p, PathSegmentSyntax v):
                    Value("FieldName", p.FieldName, v.FieldName);
                    Child("Index", p.Index, v.Index);
                    break;
                case (IndexedFieldAssignment f, IndexedFieldAssignmentSyntax v):
                    Nodes("Segments", f.Segments, v.Segments);
                    Child("Value", f.Value, v.Value);
                    break;
                case (WithExpr w, WithExpressionSyntax v):
                    Child("Base", w.Base, v.Base);
                    Nodes("Assignments", w.Assignments, v.Assignments);
                    Value("TrailingComma", w.TrailingComma, v.TrailingComma);
                    break;
                case (MatchExpr m, MatchExpressionSyntax v):
                    Child("Subject", m.Subject, v.Subject);
                    Nodes("Arms", m.Arms, v.Arms);
                    break;
                case (MatchArm a, MatchArmSyntax v):
                    Child("Pattern", a.Pattern, v.Pattern);
                    Child("Guard", a.Guard, v.Guard);
                    Child("Body", a.Body, v.Body);
                    break;
                case (TableExpr t, TableExpressionSyntax v):
                    Nodes("InputVars", t.InputVars, v.InputVars);
                    Nodes("Rows", t.Rows, v.Rows);
                    break;
                case (TableRow r, TableRowSyntax v):
                    Nodes("Patterns", r.Patterns, v.Patterns);
                    Child("Result", r.Result, v.Result);
                    break;
                case (ConstructExpr c, ConstructExpressionSyntax v):
                    Child("Type", c.Bare ? null : c.Type, v.Type);
                    Nodes("Assignments", c.WrittenAssignments ?? c.Assignments, v.Assignments);
                    Value("TrailingComma", c.TrailingComma, v.TrailingComma);
                    Value("Bare", c.Bare, v.Bare);
                    break;
                case (ConstructExpr c, RecordPatternSyntax v):
                    Child("Type", c.Bare ? null : c.Type, v.Type);
                    Nodes("Fields", c.WrittenAssignments ?? c.Assignments, v.Fields);
                    Value("TrailingComma", c.TrailingComma, v.TrailingComma);
                    Value("Bare", c.Bare, v.Bare);
                    break;
                case (SomeExpr s, SomeExpressionSyntax v):
                    Child("Value", s.Value, v.Value);
                    break;
                case (SomeExpr s, SomePatternSyntax v):
                    Child("Value", s.NoPayload ? null : s.Value, v.Value);
                    Value("NoPayload", s.NoPayload, v.NoPayload);
                    break;
                case (NoneExpr, NoneExpressionSyntax or NonePatternSyntax):
                    break;
                case (BindingPattern b, BoundCasePatternSyntax v):
                    Value("Name", b.Name.Name, v.Name);
                    switch (b.Case)
                    {
                        case CallExpr call when _map.IsDesugared(call):
                            Child("Case", call.Target, v.Case);
                            Nodes("Arguments", call.Arguments, v.Arguments);
                            break;
                        case ConstructExpr construct when _map.IsDesugared(construct):
                            // `Box<Integer> whole { … }`: the Ast takes the type out of the written type case.
                            Child("Case", construct.Type, v.Case is TypeCasePatternSyntax typeCase ? typeCase.Type : v.Case);
                            Nodes("Fields", construct.WrittenAssignments ?? construct.Assignments, v.Fields);
                            Value("TrailingComma", construct.TrailingComma, v.TrailingComma);
                            break;
                        default:
                            Child("Case", b.Case, v.Case);
                            break;
                    }
                    break;
                case (TypeCasePattern t, TypeCasePatternSyntax v):
                    Child("Type", t.Type, v.Type);
                    break;
                case (IfExpr i, IfExpressionSyntax v):
                    Child("Condition", i.Condition, v.Condition);
                    Child("ThenBranch", i.ThenBranch, v.ThenBranch);
                    Child("ElseBranch", i.ElseBranch, v.ElseBranch);
                    Value("IsElseIf", i.IsElseIf, v.IsElseIf);
                    break;
                case (ListExpr l, ListExpressionSyntax v):
                    Nodes("Elements", l.Elements, v.Elements);
                    Value("TrailingComma", l.TrailingComma, v.TrailingComma);
                    break;
                case (ListExpr l, ListPatternSyntax v):
                    Nodes("Elements", l.Elements, v.Elements);
                    Value("TrailingComma", l.TrailingComma, v.TrailingComma);
                    break;
                case (ListExpr l, VerifyFactSequenceSyntax v):
                    Nodes("Elements", l.Elements, v.Elements);
                    Value("TrailingComma", l.TrailingComma, v.TrailingComma);
                    break;
                case (LambdaExpr l, LambdaExpressionSyntax v):
                    Value("Parameter", l.Parameter, v.Parameter);
                    Child("Body", l.Body, v.Body);
                    break;
                case (RoundedExpr r, RoundedExpressionSyntax v):
                    Child("Operand", r.Operand, v.Operand);
                    Value("RoundingMode", r.RoundingMode, v.RoundingMode);
                    Value("DecimalPlaces", r.DecimalPlaces, v.DecimalPlaces);
                    Child("Increment", r.Increment, v.Increment);
                    break;

                case (LetStatement l, LetStatementSyntax v):
                    Value("Name", l.Name, v.Name);
                    Child("TypeAnnotation", l.TypeAnnotation, v.TypeAnnotation);
                    Child("Value", l.Value, v.Value);
                    break;
                case (ReturnStatement r, ReturnStatementSyntax v):
                    Child("Value", r.Value, v.Value);
                    break;
                case (RejectStatement r, RejectStatementSyntax v):
                    Child("Error", r.Error, v.Error);
                    break;
                case (EmitStatement e, EmitStatementSyntax v):
                    Child("Event", e.Event, v.Event);
                    break;
                case (ExprStatement e, ExpressionStatementSyntax v):
                    Child("Expression", e.Expression, v.Expression);
                    break;
                case (IfStatement i, IfStatementSyntax v):
                    Child("Condition", i.Condition, v.Condition);
                    Child("ThenBlock", i.ThenBlock, v.ThenBlock);
                    if (i.ElseBlock is { IsElseIf: true } elseIf)
                        Child("ElseBlock", elseIf.Statements[0], v.ElseIf);
                    else
                        Child("ElseBlock", i.ElseBlock, v.ElseBlock);
                    break;
                case (Block b, BlockSyntax v):
                    Nodes("Statements", b.Statements, v.Statements);
                    Child("TrailingExpr", b.TrailingExpr, v.TrailingExpr);
                    break;
                case (TypeRef t, TypeReferenceSyntax v):
                    Value("Name", t.Name, v.Name);
                    Nodes("TypeArgs", t.TypeArgs, v.TypeArgs);
                    break;

                case (ModuleDecl m, ModuleSyntax v):
                    Value("Name", m.Name, v.Name);
                    Value("IsExtern", m.IsExtern, v.IsExtern);
                    Strings("ImplPaths", m.ImplPaths, v.ImplPaths);
                    Nodes("Imports", m.Imports, v.Imports);
                    Nodes("Declarations", m.Declarations, v.Declarations);
                    Child("Rationale", m.Rationale, v.Rationale);
                    break;
                case (ImportDecl i, ImportSyntax v):
                    Value("ModulePath", i.ModulePath, v.ModulePath);
                    Value("Alias", i.Alias, v.Alias);
                    Strings("TypeList", i.TypeList, v.TypeList);
                    break;
                case (RationaleBlock r, RationaleSyntax v):
                    Value("Text", r.Text, v.Text);
                    break;
                case (DocComment d, DocCommentSyntax v):
                    Value("Text", d.Text, v.Text);
                    break;
                case (TypeAliasDecl t, TypeAliasDeclarationSyntax v):
                    Declaration(t.Name, t.Doc, t.Visibility, v);
                    Child("BaseType", t.BaseType, v.BaseType);
                    Nodes("Checks", t.Checks, v.Checks);
                    Nodes("VerifyBlocks", t.VerifyBlocks, v.VerifyBlocks);
                    break;
                case (ShapeDecl s, ShapeDeclarationSyntax v):
                    Declaration(s.Name, s.Doc, s.Visibility, v);
                    Record(s.TypeParams, s.TraitImpls, s.Fields, s.Checks, s.Transitions, s.Examples, s.Tags, s.ImplementBlocks, v);
                    break;
                case (EntityDecl e, EntityDeclarationSyntax v):
                    Declaration(e.Name, e.Doc, e.Visibility, v);
                    Record(e.TypeParams, e.TraitImpls, e.Fields, e.Checks, e.Transitions, e.Examples, e.Tags, e.ImplementBlocks, v);
                    Strings("ExplicitIdentityFields", e.ExplicitIdentityFields, v.ExplicitIdentityFields);
                    break;
                case (UnionDecl u, UnionDeclarationSyntax v):
                    Declaration(u.Name, u.Doc, u.Visibility, v);
                    Strings("TypeParams", u.TypeParams, v.TypeParams);
                    Nodes("Variants", u.Variants, v.Variants);
                    Nodes("TypeCases", u.TypeCases, v.TypeCases);
                    Child("Transitions", u.Transitions, v.Transitions);
                    break;
                case (UnionVariant u, UnionVariantSyntax v):
                    Value("Name", u.Name, v.Name);
                    Nodes("Fields", u.Fields, v.Fields);
                    Child("Doc", u.Doc, v.Doc);
                    break;
                case (ErrorDecl e, ErrorDeclarationSyntax v):
                    Declaration(e.Name, e.Doc, e.Visibility, v);
                    Nodes("Variants", e.Variants, v.Variants);
                    break;
                case (EnumDecl e, EnumDeclarationSyntax v):
                    Declaration(e.Name, e.Doc, e.Visibility, v);
                    Nodes("Members", e.Members, v.Members);
                    Strings(
                        "EffectiveDiscriminants",
                        e.EffectiveDiscriminants().Select(p => $"{p.Member.Name}={p.Value}"),
                        v.EffectiveDiscriminants().Select(p => $"{p.Member.Name}={p.Value}"));
                    break;
                case (EnumMember m, EnumMemberSyntax v):
                    Value("Name", m.Name, v.Name);
                    Value("Discriminant", m.Discriminant, v.Discriminant);
                    Value("Alias", m.Alias, v.Alias);
                    Value("WireString", m.WireString, v.WireString);
                    Child("Doc", m.Doc, v.Doc);
                    break;
                case (TraitDecl t, TraitDeclarationSyntax v):
                    Declaration(t.Name, t.Doc, t.Visibility, v);
                    Nodes("Fields", t.Fields, v.Fields);
                    break;
                case (FieldDecl f, FieldDeclarationSyntax v):
                    Value("Name", f.Name, v.Name);
                    Child("Type", f.Type, v.Type);
                    Nodes("Tags", f.Tags, v.Tags);
                    Child("Doc", f.Doc, v.Doc);
                    Value("Default", f.Default, null);
                    break;
                case (ParamDecl p, ParameterSyntax v):
                    Value("Name", p.Name, v.Name);
                    Value("NameEnd", p.NameEnd, v.NameEnd);
                    Child("Type", p.Type, v.Type);
                    Nodes("Tags", p.Tags, v.Tags);
                    break;
                case (FunctionDecl f, FunctionDeclarationSyntax v):
                    Declaration(f.Name, f.Doc, f.Visibility, v);
                    Value("Kind", f.Kind, v.FunctionKind);
                    Nodes("Params", f.Params, v.Params);
                    Child("ReturnType", f.ReturnType, v.ReturnType);
                    Nodes("ReturnTags", f.ReturnTags, v.ReturnTags);
                    Child("Rejects", f.Rejects, v.Rejects);
                    Nodes("MoreRejects", f.MoreRejects, v.MoreRejects);
                    Nodes("RejectsChannels", f.RejectsChannels, v.RejectsChannels);
                    Value("RejectsClauseLocation", f.RejectsClauseLocation, v.RejectsClauseLocation);
                    Strings("Capabilities", f.Capabilities, v.Capabilities);
                    Value("CapabilitiesClauseLocation", f.CapabilitiesClauseLocation, v.CapabilitiesClauseLocation);
                    Nodes("Checks", f.Checks, v.Checks);
                    Nodes("VerifyBlocks", f.VerifyBlocks, v.VerifyBlocks);
                    Nodes("ForallBlocks", f.ForallBlocks, v.ForallBlocks);
                    Child("Body", f.Body, v.Body);
                    Strings("Fulfills", f.Fulfills, v.Fulfills);
                    Value("FulfillsClauseLocation", f.FulfillsClauseLocation, v.FulfillsClauseLocation);
                    Value("Because", f.Because, v.Because);
                    Value("BecauseClauseLocation", f.BecauseClauseLocation, v.BecauseClauseLocation);
                    break;
                case (TagDecl t, TagDeclarationSyntax v):
                    Value("Name", t.Name, v.Name);
                    Value("Propagates", t.Propagates, v.Propagates);
                    Strings("Blocks", t.Blocks, v.Blocks);
                    Nodes("Fields", t.Fields, v.Fields);
                    break;
                case (TagApplication t, TagApplicationSyntax v):
                    Value("Name", t.Name, v.Name);
                    Nodes("Args", t.Args, v.Args);
                    break;
                case (CheckClause c, CheckClauseSyntax v):
                    Value("Label", c.Label, v.Label);
                    Child("Condition", c.Condition, v.Condition);
                    Child("RejectsExpr", c.RejectsExpr, v.RejectsExpr);
                    Value("Because", c.Because, v.Because);
                    break;
                case (ImplementBlock i, ImplementBlockSyntax v):
                    Value("TraitName", i.TraitName, v.TraitName);
                    Nodes("Mappings", i.Mappings, v.Mappings);
                    break;
                case (FieldAliasMapping f, FieldAliasMappingSyntax v):
                    Value("TraitField", f.TraitField, v.TraitField);
                    Strings("SourcePath", f.SourcePath, v.SourcePath);
                    break;
                case (ExampleBlock e, ExampleBlockSyntax v):
                    Value("Name", e.Name, v.Name);
                    Nodes("Assignments", e.Assignments, v.Assignments);
                    Child("Doc", e.Doc, v.Doc);
                    Child("Type", e.Type, v.Type);
                    break;
                case (ProjectionDecl p, ProjectionDeclarationSyntax v):
                    Value("Name", p.Name, v.Name);
                    Child("EventUnion", p.EventUnion, v.EventUnion);
                    Child("Rejects", p.Rejects, v.Rejects);
                    Nodes("InitBlock", ((ConstructExpr)p.InitBlock.TrailingExpr!).Assignments, v.Init);
                    Nodes("Handlers", p.Handlers, v.Handlers);
                    Nodes("VerifyBlocks", p.VerifyBlocks, v.VerifyBlocks);
                    break;
                case (WhenHandler w, WhenHandlerSyntax v):
                    Value("EventVariantName", w.EventVariantName, v.EventVariantName);
                    Value("BindingName", w.BindingName, v.BindingName);
                    Child("Body", w.Body, v.Body);
                    break;

                case (VerifyBlock b, VerifyBlockSyntax v):
                    Value("Name", b.Name, v.Name);
                    Nodes("Assertions", b.Assertions, v.Assertions);
                    Strings("Fulfills", b.Fulfills, v.Fulfills);
                    Child("Doc", b.Doc, v.Doc);
                    break;
                case (ForallBlock f, ForallBlockSyntax v):
                    Value("Name", f.Name, v.Name);
                    Nodes("Bindings", f.Bindings, v.Bindings);
                    Child("Where", f.Where, v.Where);
                    Nodes("Assertions", f.Assertions, v.Assertions);
                    Strings("Fulfills", f.Fulfills, v.Fulfills);
                    Value("OpeningBraceLocation", f.OpeningBraceLocation, v.OpeningBraceLocation);
                    break;
                case (ForallBinding b, ForallBindingSyntax v):
                    Value("Name", b.Name, v.Name);
                    Value("NameEnd", b.NameEnd, v.NameEnd);
                    Child("Type", b.Type, v.Type);
                    break;
                case (VerifyAssertion a, VerifyRowSyntax v):
                    Nodes("Inputs", a.Inputs, v.Inputs);
                    Child("Expected", a.Expected, v.Expected);
                    Value("SubjectExplicit", a.SubjectExplicit, v.SubjectExplicit);
                    Value("StartsFromState", a.StartsFromState, v.StartsFromState);
                    Child("TransitionHead", a.TransitionHead(), v.TransitionHead());
                    break;
                case (VerifyExpectation e, VerifyExpectationSyntax v):
                    Child("EqualityValue", e.EqualityValue, v.EqualityValue);
                    Nodes("PatternItems", e.PatternItems, v.PatternItems);
                    Child("RejectsValue", e.RejectsValue, v.RejectsValue);
                    Nodes("EmitsValues", e.EmitsValues, v.EmitsValues);
                    Nodes("TaggedWith", e.TaggedWith, v.TaggedWith);
                    Value("ComparisonOp", e.ComparisonOp, v.ComparisonOp);
                    Value("TrailingComma", e.TrailingComma, v.TrailingComma);
                    Value("NotTagged", e.NotTagged, v.NotTagged);
                    Value("SpelledIs", e.SpelledIs, v.SpelledIs);
                    break;
                case (VerifyPatternItem p, FieldExpectationSyntax v):
                    Value("ColonBound", p.ColonBound, v.ColonBound);
                    Strings("BoundPath", p.BoundPath, v.BoundPath);
                    if (p.BoundPathSpans is { } bSpans)
                        Value("BoundPathSpans", v.BoundPathSpans is not null && bSpans.SequenceEqual(v.BoundPathSpans), true);
                    else
                        Value("BoundPathSpans is null", true, v.BoundPathSpans is null);
                    // Each written form gives exactly one of Value and Predicate.
                    Value("Field is present", p.Field is not null, v.Value is not null);
                    Value("Predicate is present", p.Predicate is not null, v.Predicate is not null);
                    if (p.Field is { } field)
                    {
                        Document("VerifyPatternItem.Field: the view gives the written path and value");
                        Strings("Field.Path", field.Path, v.Path);
                        Child("Field.Value", field.Value, v.Value);
                    }
                    else if (v.Predicate is NestedFieldExpectationSyntax nested)
                    {
                        Document("VerifyPatternItem.Predicate: the view gives the written nested items, which the Ast joins with `&&`");
                        Nested(p.Predicate!, v.Path!, nested);
                    }
                    else if (p.Predicate is { } predicate && _map.IsDesugared(predicate))
                    {
                        Document("VerifyPatternItem.Predicate: the view gives the written field comparison");
                        Value("Predicate", _map.NodeOf(predicate), v.Predicate?.Node);
                    }
                    else
                    {
                        Child("Predicate", p.Predicate, v.Predicate);
                    }
                    if (v.BoundPath is { } bound)
                        Chain(p.Predicate!, bound, v.Predicate);
                    break;

                case (TransitionsBlock t, TransitionsBlockSyntax v):
                    Value("TargetField", t.TargetField, v.TargetField);
                    Strings("Capabilities", t.Capabilities, v.Capabilities);
                    Nodes("Entries", t.Entries, v.Entries);
                    Nodes("Never", t.Never, v.Never);
                    Nodes("VerifyBlocks", t.VerifyBlocks, v.VerifyBlocks);
                    Nodes("ForallBlocks", t.ForallBlocks, v.ForallBlocks);
                    Value("InitState", t.InitState, v.InitState);
                    Value("InitLocation", t.InitLocation, v.InitLocation);
                    Nodes("InitRecord", t.InitRecord, v.InitRecord);
                    Value("StartState", t.StartState, v.StartState);
                    Nodes("Handles", t.Handles, v.Handles);
                    Value("WholeRecord", t.WholeRecord, v.WholeRecord);
                    break;
                case (HandlesGroup h, FactGroupSyntax v):
                    Child("Union", h.Union, v.Union);
                    Nodes("Facts", h.Facts, v.Facts);
                    break;
                case (TransitionEntry e, TransitionSyntax v):
                    Value("Name", e.Name, v.Name);
                    Nodes("Params", e.Params, v.Params);
                    Value("EmptyParens", e.EmptyParens, v.EmptyParens);
                    Nodes("Arrows", e.Arrows, v.Arrows);
                    Value("IsCreation", e.IsCreation, v.IsCreation);
                    Child("Clauses", e.Clauses, v.Clauses);
                    Value("StatedRationale", e.StatedRationale, v.StatedRationale);
                    Child("OtherwiseRejects", e.OtherwiseRejects, v.OtherwiseRejects);
                    Value("OtherwiseLocation", e.OtherwiseLocation, v.OtherwiseLocation);
                    Value("OpeningBraceLocation", e.OpeningBraceLocation, v.OpeningBraceLocation);
                    Child("Doc", e.Doc, v.Doc);
                    break;
                case (TransitionEntry e, FactSyntax v):
                    Value("Name", e.Name, v.Name);
                    Child("HeadPattern", e.HeadPattern, v.HeadPattern);
                    Value("Binding", e.Binding, v.Binding);
                    Nodes("Arrows", e.Arrows, v.Arrows);
                    Value("OpeningBraceLocation", e.OpeningBraceLocation, v.OpeningBraceLocation);
                    Child("Doc", e.Doc, v.Doc);
                    break;
                case (TransitionArrow a, TransitionArrowSyntax v):
                    Strings("SourceVariants", a.SourceVariants, v.SourceVariants);
                    if (a.SourcePatterns is { } patterns)
                        Nodes("SourcePatterns", patterns, v.Sources);
                    Value("FromInit", a.FromInit, v.FromInit);
                    Value("FromAny", a.FromAny, v.FromAny);
                    Child("TargetVariant", a.TargetVariant, v.TargetVariant);
                    Value("IsUnchanged", a.IsUnchanged, v.IsUnchanged);
                    Value("TargetOmitted", a.TargetOmitted, v.TargetOmitted);
                    Child("Guard", a.Guard, v.Guard);
                    Nodes("Checks", a.Checks, v.Checks);
                    Nodes("WithUpdates", a.WithUpdates, v.WithUpdates);
                    Value("WithTrailingComma", a.WithTrailingComma, v.WithTrailingComma);
                    Value("EmptyWith", a.EmptyWith, v.EmptyWith);
                    Strings("Fulfills", a.Fulfills, v.Fulfills);
                    Value("StatedRationale", a.StatedRationale, v.StatedRationale);
                    break;
                case (NeverTransitionEntry n, NeverClaimSyntax v):
                    Strings("SourceVariants", n.SourceVariants, v.SourceVariants);
                    Value("FromInit", n.FromInit, v.FromInit);
                    Value("TargetVariant", n.TargetVariant, v.TargetVariant);
                    Value("Because", n.Because, v.Because);
                    Value("HeaderLocation", n.HeaderLocation, v.HeaderLocation);
                    Value("Ever", n.Ever, v.Ever);
                    Value("RetiredKeyword", n.RetiredKeyword, v.RetiredKeyword);
                    break;
                default:
                    Fail("view", $"{view.GetType().Name} is not compared");
                    break;
            }
        }

        // The parser lowers `Path: { A: 1, B: > 2 }` to `Path.A == 1 && Path.B > 2`, joined from the left.
        // Compare each written item with the part of the conjunction that it became.
        private void Nested(AstNode conjunction, IReadOnlyList<string> path, NestedFieldExpectationSyntax view)
        {
            var items = view.Items;
            var parts = new AstNode[items.Count];
            for (var i = items.Count - 1; i > 0; i--)
            {
                if (conjunction is not BinaryExpr { Operator: "&&" } and)
                {
                    Fail("Nested", $"{Describe(conjunction)} is not a conjunction of {items.Count} items");
                    return;
                }
                (parts[i], conjunction) = (and.Right, and.Left);
            }
            parts[0] = conjunction;
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var full = path.Concat(item.Path ?? []).ToList();
                Value("Nested.Field is present", parts[i] is BinaryExpr { Operator: "==", Left: IdentifierExpr or QualifiedIdentifierExpr } && item.Value is not null, item.Value is not null);
                if (item.Value is not null)
                {
                    var equality = (BinaryExpr)parts[i];
                    Strings("Nested.Path", PathOf(equality.Left), full);
                    Child("Nested.Value", equality.Right, item.Value);
                    Value("Nested.Predicate", null, item.Predicate);
                }
                else if (item.Predicate is NestedFieldExpectationSyntax inner)
                {
                    Nested(parts[i], full, inner);
                }
                else
                {
                    Value("Nested.Predicate", _map.NodeOf(parts[i]), item.Predicate?.Node);
                    Chain(parts[i], full, item.Predicate);
                }
            }
        }

        // The parser lowers each comparison `> 0` of a chain to `Path > 0` over a made-up read of the field.
        private void Chain(AstNode ast, IReadOnlyList<string> path, SyntaxView? view)
        {
            switch (ast, view)
            {
                case (BinaryExpr b, BinaryPatternSyntax chain):
                    Value("Chain.Operator", b.Operator, chain.Operator);
                    Chain(b.Left, path, chain.Left);
                    Chain(b.Right, path, chain.Right);
                    break;
                case (BinaryExpr b, FieldComparisonExpectationSyntax comparison):
                    Strings("Comparison.Path", PathOf(b.Left), path);
                    Value("Comparison.Operator", b.Operator, comparison.Operator);
                    Child("Comparison.Right", b.Right, comparison.Right);
                    break;
                default:
                    // A later operand of a chain can be a plain value: `> 0 && x`.
                    Child("Chain operand", ast, view);
                    break;
            }
        }

        private static IReadOnlyList<string> PathOf(AstNode path) => path switch
        {
            IdentifierExpr id => [id.Name],
            QualifiedIdentifierExpr q => q.Parts,
            _ => [],
        };

        private void Declaration(string name, DocComment? doc, Visibility visibility, DeclarationSyntax view)
        {
            Value("Name", name, view.Name);
            Child("Doc", doc, view.Doc);
            Value("Visibility", visibility, view.Visibility);
        }

        private void Record(
            IReadOnlyList<string> typeParams, IReadOnlyList<TypeRef> traits, IReadOnlyList<FieldDecl> fields,
            IReadOnlyList<CheckClause> checks, TransitionsBlock? transitions, IReadOnlyList<ExampleBlock> examples,
            IReadOnlyList<TagApplication> tags, IReadOnlyList<ImplementBlock> implementBlocks, RecordDeclarationSyntax view)
        {
            Strings("TypeParams", typeParams, view.TypeParams);
            Nodes("TraitImpls", traits, view.TraitImpls);
            Nodes("Fields", fields, view.Fields);
            Nodes("Checks", checks, view.Checks);
            Child("Transitions", transitions, view.Transitions);
            Nodes("Examples", examples, view.Examples);
            Nodes("Tags", tags, view.Tags);
            Nodes("ImplementBlocks", implementBlocks, view.ImplementBlocks);
        }

        /// <summary>The view's child is the Ast child's syntax: its own node, or for a child the parser made
        /// up, the node it came from.</summary>
        private void Child(string field, AstNode? ast, SyntaxView? view)
        {
            Accessors++;
            if (ast is not null && _map.IsDesugared(ast))
                Document($"{ast.GetType().Name} in {_type}.{field}: the view gives the written {_map.NodeOf(ast)!.Kind}");
            if (!ReferenceEquals(ast is null ? null : _map.NodeOf(ast), view?.Node))
                Fail(field, $"{Describe(ast)} vs {view?.Kind.ToString() ?? "null"} {view}");
        }

        private void Nodes(string field, IEnumerable<AstNode>? ast, IEnumerable<SyntaxView>? view)
        {
            var left = ast?.ToList();
            var right = view?.ToList();
            // An absent clause (null) and a written empty list (`emits []`) are different.
            Value(field + " is present", left is not null, right is not null);
            if (left is null || right is null || left.Count != right.Count)
            {
                Accessors++;
                if (left?.Count is not (null or 0) || right?.Count is not (null or 0))
                    Fail(field, $"{left?.Count.ToString() ?? "null"} vs {right?.Count.ToString() ?? "null"} items");
                return;
            }
            for (var i = 0; i < left.Count; i++)
                Child($"{field}[]", left[i], right[i]);
        }

        private void Strings(string field, IEnumerable<string>? ast, IEnumerable<string?>? view)
        {
            Accessors++;
            var left = ast is null ? "null" : string.Join("|", ast);
            var right = view is null ? "null" : string.Join("|", view);
            if (left != right)
                Fail(field, $"[{left}] vs [{right}]");
        }

        private void Value(string field, object? ast, object? view)
        {
            Accessors++;
            if (!Equals(ast, view))
                Fail(field, $"{ast ?? "null"} vs {view ?? "null"}");
        }

        private void Document(string difference) =>
            Documented[difference] = Documented.TryGetValue(difference, out var count) ? count + 1 : 1;

        private void Fail(string field, string detail)
        {
            if (Mismatches.Count < 60)
                Mismatches.Add($"{_module}: {_type}.{field} at {_node.Location.Line}:{_node.Location.Column}: {detail}");
        }

        private string Describe(AstNode? node) =>
            node is null ? "null" : $"{node.GetType().Name} at {node.Location.Line}:{node.Location.Column} ({_map.NodeOf(node)?.Kind.ToString() ?? "unmapped"})";
    }

    internal static IEnumerable<AstNode> Reachable(AstNode root)
    {
        var seen = new HashSet<AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        var stack = new Stack<AstNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (!seen.Add(node))
                continue;
            yield return node;
            foreach (var property in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (!property.CanWrite || property.GetIndexParameters().Length > 0)
                    continue;
                switch (property.GetValue(node))
                {
                    case AstNode child:
                        stack.Push(child);
                        break;
                    case IEnumerable items and not string:
                        foreach (var item in items)
                            if (item is AstNode child)
                                stack.Push(child);
                        break;
                }
            }
        }
    }
}
