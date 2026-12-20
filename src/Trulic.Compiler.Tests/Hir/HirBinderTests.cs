using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Hir;

/// <summary>The typed IR of an analysis-clean module: what each node resolves to, the type it has, and the domain
/// constructs it keeps as written.</summary>
public sealed class HirBinderTests
{
    private const string Source = """
        module Hir.Core

        rationale {
          Shows what the typed IR keeps.
        }

        tag DataOwner {
          Team: String
        }

        error RadiusError {
          NotPositive
        }

        /// A radius in kilometres.
        type RadiusKm: Integer
          check "positive-radius" value > 0 rejects RadiusError.NotPositive
            because "a radius must be positive"
          verify "boundary" {
            (0) rejects RadiusError.NotPositive
            (1) == 1
          }

        union Shape {
          Circle(Radius: Integer)
          Square(Side: Integer)
        }

        union Gate {
          Shut
          Ajar
        }

        @DataOwner(Team: "Doors")
        shape Door {
          Status: Gate
          Seen: Integer

          example Closed {
            Status: Gate.Shut
            Seen: 0
          }

          transitions on Status {
            init { Status: Gate.Shut, Seen: 0 }
            Open(n: Integer): Shut => Ajar
            Bump(n: Integer): Ajar => with { Seen: self.Seen + n }
            Close: Ajar => Shut

            verify "door" {
              Open(Door { Status: Gate.Shut, Seen: 0 }, 2) is { Status: Gate.Ajar, Seen: 0 }
            }
          }
        }

        /// Doubles a number.
        pure Twice(k: Integer): Integer
        {
          return k * 2

          verify "doubles" {
            (2) == 4
          }
        }

        pure Grow(n: Integer): Integer
        {
          return Twice(n)

          verify "grows" fulfills("REQ-1") {
            (3) == 6
          }
        }

        pure Widen(n: Integer): Decimal
        {
          return n

          verify "widens" {
            (2) == 2.0
          }
        }

        pure Radius(n: Integer): RadiusKm
          rejects RadiusError
        {
          return n

          verify "lands" {
            (5) == 5
            (0) rejects RadiusError.NotPositive
          }
        }

        pure Area(s: Shape): Integer
        {
          let side = 1
          return match s {
            Circle(r) => r * r * side
            Square(edge) => edge * edge
          }

          verify "area" {
            (Shape.Circle(2)) == 4
            (Shape.Square(3)) == 9
          }
        }

        pure Band(n: Integer): String
        {
          return match (n, n) {
            (< 10, _) => "low"
            (_, _) => "high"
          }

          verify "band" {
            (1) == "low"
            (20) == "high"
          }
          verify "never empty" forall (m: Integer) where m >= 0 {
            (m) != ""
          }
        }
        """;

    private static (AnalysisResult Result, BoundModule Module) Bind(string source = Source)
    {
        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        return (result, result.Hir.Single());
    }

    private static T Declaration<T>(BoundModule module, string name) where T : BoundDecl =>
        module.DeclarationsOf<T>().Single(declaration => declaration.Name == name);

    private static BoundExpr Returned(BoundFunctionDecl function) =>
        Assert.IsType<BoundReturn>(function.Body!.Statements[^1]).Value;

    [Fact]
    public void Module_KeepsItsDeclarationsInWrittenOrder_EachAsItsKind()
    {
        var (_, module) = Bind();
        Assert.Equal("Hir.Core", module.Name);
        Assert.Equal("Shows what the typed IR keeps.", module.Rationale?.Trim());
        Assert.Equal(
            [
                (typeof(BoundTagDecl), "DataOwner"), (typeof(BoundErrorDecl), "RadiusError"), (typeof(BoundTypeAliasDecl), "RadiusKm"),
                (typeof(BoundUnionDecl), "Shape"), (typeof(BoundUnionDecl), "Gate"), (typeof(BoundShapeDecl), "Door"),
                (typeof(BoundFunctionDecl), "Twice"), (typeof(BoundFunctionDecl), "Grow"), (typeof(BoundFunctionDecl), "Widen"),
                (typeof(BoundFunctionDecl), "Radius"), (typeof(BoundFunctionDecl), "Area"), (typeof(BoundFunctionDecl), "Band"),
            ],
            module.Declarations.Select(declaration => (declaration.GetType(), declaration.Name)));
    }

    [Fact]
    public void Names_ResolveToWhatTheyBind_WithTheirTypes()
    {
        var (_, module) = Bind();
        var twice = Declaration<BoundFunctionDecl>(module, "Twice");
        Assert.Equal("Integer", twice.Parameters.Single().Type.Type?.Name.Format());
        var product = Assert.IsType<BoundBinary>(HirBinder.Unwrap(Returned(twice)));
        var k = Assert.IsType<BoundParameterReference>(product.Left);
        Assert.Equal(("k", "Integer"), (k.Name, k.Type?.Name.Format()));
        Assert.Equal(new BoundParameterSymbol("k"), k.Symbol);

        var area = Declaration<BoundFunctionDecl>(module, "Area");
        var let = Assert.IsType<BoundLet>(area.Body!.Statements[0]);
        Assert.Equal(("side", null, "Integer"), (let.Name, let.Annotation, let.Type?.Name.Format()));
        var match = Assert.IsType<BoundMatch>(HirBinder.Unwrap(Returned(area)));
        var body = HirWalk.DescendantsAndSelf(match.Arms[0].Body).OfType<BoundReference>().ToList();
        Assert.Equal(
            [("r", typeof(BoundBinderReference)), ("r", typeof(BoundBinderReference)), ("side", typeof(BoundLocalReference))],
            body.Select(reference => (reference.Name, reference.GetType())));
        Assert.Same(let.Syntax, Assert.IsType<BoundLocalSymbol>(body[2].Symbol).Declaration.Node);
    }

    [Fact]
    public void DirectCall_ResolvesToTheFunction()
    {
        var (_, module) = Bind();
        var call = Assert.IsType<BoundCall>(HirBinder.Unwrap(Returned(Declaration<BoundFunctionDecl>(module, "Grow"))));
        Assert.False(call.IsReceiverCall);
        Assert.Equal(new BoundDeclarationSymbol("Hir.Core", "Twice"), call.Target);
        var receiver = Assert.IsType<BoundParameterReference>(Assert.Single(call.Arguments));
        Assert.Equal("n", receiver.Name);
        Assert.Equal("Integer", call.Type?.Name.Format());
    }

    [Fact]
    public void SelfFieldRead_IsTheSameReadAsTheBareField()
    {
        var (_, module) = Bind();
        var bump = Declaration<BoundShapeDecl>(module, "Door").Transitions!.Entries.Single(entry => entry.Name == "Bump");
        var update = Assert.Single(HirWalk.DescendantsAndSelf(bump).OfType<BoundFieldInit>());
        Assert.Equal(["Seen"], update.Path.ToArray());
        var sum = Assert.IsType<BoundBinary>(HirBinder.Unwrap(update.Value));
        var read = Assert.IsType<BoundFieldReference>(sum.Left);
        Assert.Equal(("Seen", true, "Integer"), (read.Name, read.WrittenWithSelf, read.Type?.Name.Format()));
        Assert.IsType<BoundParameterReference>(sum.Right);
    }

    [Fact]
    public void ImplicitConversion_IsAnExplicitNode_AroundAValueThatKeepsItsOwnType()
    {
        var (_, module) = Bind();
        var returned = Returned(Declaration<BoundFunctionDecl>(module, "Widen"));
        var conversion = Assert.IsType<BoundConversion>(returned);
        Assert.Equal(new BoundConversionKind.Widen("Integer", "Decimal"), conversion.Conversion);
        Assert.Equal("Decimal", conversion.Type?.Name.Format());
        var operand = Assert.IsType<BoundParameterReference>(conversion.Operand);
        Assert.Equal("Integer", operand.Type?.Name.Format());
        Assert.Same(operand, module.Expression(operand.Syntax));
    }

    [Fact]
    public void Landing_NamesTheAliasWhoseChecksRunThere()
    {
        var (_, module) = Bind();
        var landing = Assert.IsType<BoundLanding>(Returned(Declaration<BoundFunctionDecl>(module, "Radius")));
        Assert.Equal([new BoundLandingAlias("Hir.Core", "RadiusKm")], landing.Aliases.ToArray());
        Assert.Equal("Integer", HirBinder.Unwrap(landing).Type?.Name.Format());

        // A value that already has its slot's type converts nothing and lands nowhere.
        Assert.IsType<BoundBinary>(Returned(Declaration<BoundFunctionDecl>(module, "Twice")));
    }

    [Fact]
    public void Match_KeepsItsArms_WithTypedPatternsAndTheirBinders()
    {
        var (_, module) = Bind();
        var match = Assert.IsType<BoundMatch>(HirBinder.Unwrap(Returned(Declaration<BoundFunctionDecl>(module, "Area"))));
        Assert.Equal("Shape", HirBinder.Unwrap(match.Subject).Type?.Name.Format());
        Assert.Equal(2, match.Arms.Length);
        var circle = Assert.IsType<BoundVariantPattern>(match.Arms[0].Pattern);
        Assert.Equal(("Circle", "Shape"), (circle.Variant, circle.Slot?.Name.Format()));
        Assert.Equal(["r"], circle.Binders.Select(binder => binder.Name));
        Assert.Equal([new BoundBindingPosition("r", 0, null)], circle.BindingPositions.ToArray());
        var payload = Assert.IsType<BoundBinderPattern>(Assert.Single(circle.Payload));
        Assert.Equal(("r", "Integer"), (payload.Name, payload.Type?.Name.Format()));
        Assert.Equal("Radius", Assert.Single(circle.Positions).Field?.Name);
        Assert.Equal(["edge"], match.Arms[1].Pattern.Binders.Select(binder => binder.Name));
        Assert.Null(match.Handled);
    }

    [Fact]
    public void Table_KeepsItsColumnsAndRows_WithComparisonAndWildcardCells()
    {
        var (_, module) = Bind();
        var table = Assert.IsType<BoundTable>(HirBinder.Unwrap(Returned(Declaration<BoundFunctionDecl>(module, "Band"))));
        Assert.Equal(["Integer", "Integer"], table.Inputs.Select(input => HirBinder.Unwrap(input).Type?.Name.Format()));
        Assert.Equal(2, table.Rows.Length);
        var below = Assert.IsType<BoundComparisonPattern>(table.Rows[0].Patterns[0]);
        Assert.Equal(("<", "10", "Integer"), (below.Operator, ((BoundLiteral)HirBinder.Unwrap(below.Operand)).Value, below.Slot?.Name.Format()));
        Assert.All(table.Rows[1].Patterns, cell => Assert.True(cell.IsWildcard));
        Assert.Equal(["low", "high"], table.Rows.Select(row => ((BoundLiteral)HirBinder.Unwrap(row.Result)).Value));
    }

    [Fact]
    public void Transitions_KeepTheirArrowsAndRows()
    {
        var (_, module) = Bind();
        var door = Declaration<BoundShapeDecl>(module, "Door");
        var transitions = door.Transitions!;
        Assert.Equal("Status", transitions.TargetField);
        Assert.Equal(["Status", "Seen"], transitions.InitRecord!.Value.Select(init => init.Path.Single()));
        Assert.Equal(
            [("Open", "Shut", "Ajar"), ("Bump", "Ajar", null), ("Close", "Ajar", "Shut")],
            transitions.Entries.Select(entry => entry.Arrows.Single()).Select((arrow, i) =>
                (transitions.Entries[i].Name, arrow.Sources.Single(), arrow.Target is null ? null : ((NameExpressionSyntax)SyntaxView.Of(arrow.Target.Syntax)!).Name)));
        Assert.Equal("Integer", transitions.Entries[0].Parameters.Single().Type.Type?.Name.Format());
        var row = transitions.Verify.Single().Rows.Single();
        Assert.Equal(
            [("Door", BoundRowSlotKind.Receiver), ("n", BoundRowSlotKind.Parameter)],
            row.Slots.Select(slot => (slot.Name, slot.Kind)));
        Assert.Equal(["Status", "Seen"], row.Expectation.PatternItems!.Value.Select(item => item.Field!.Path.Single()));
    }

    [Fact]
    public void Checks_Examples_Tags_AndDocumentation_KeepWhatTheAuthorWrote()
    {
        var (_, module) = Bind();
        var alias = Declaration<BoundTypeAliasDecl>(module, "RadiusKm");
        Assert.Equal("A radius in kilometres.", alias.Doc);
        Assert.Equal("Integer", alias.Base.Type?.Name.Format());
        var check = alias.Checks.Single();
        Assert.Equal(("positive-radius", "a radius must be positive"), (check.Label, check.Because));
        Assert.Equal("Boolean", HirBinder.Unwrap(check.Condition).Type?.Name.Format());
        Assert.Equal(["(0) rejects", "(1) =="], alias.Verify.Single().Rows.Select(row =>
            $"({((BoundLiteral)HirBinder.Unwrap(row.Inputs.Single().Value)).Value}) {(row.Expectation.Rejects is null ? row.Expectation.Comparison : "rejects")}"));

        var door = Declaration<BoundShapeDecl>(module, "Door");
        var tag = door.Tags.Single();
        Assert.Equal(("DataOwner", "Team", "Doors"),
            (tag.Name, tag.Arguments.Single().Path.Single(), ((BoundLiteral)HirBinder.Unwrap(tag.Arguments.Single().Value)).Value));
        var example = door.Examples.Single();
        Assert.Equal(("Closed", 2), (example.Name, example.Fields.Length));
        Assert.Equal(["Gate", "Integer"], door.Fields.Select(field => field.Type.Type?.Name.Format()));

        var grow = Declaration<BoundFunctionDecl>(module, "Grow");
        Assert.Equal(["REQ-1"], grow.Verify.Single().Fulfills.ToArray());
        Assert.Equal("Doubles a number.", Declaration<BoundFunctionDecl>(module, "Twice").Doc);
        var radius = Declaration<BoundFunctionDecl>(module, "Radius");
        Assert.Equal(["RadiusError"], radius.Rejects.Select(rejects => rejects.Spelling));
        Assert.Equal("RadiusKm", radius.ReturnType.Type?.Name.Format());
    }

    [Fact]
    public void Forall_KeepsItsTypedBinderAndFilter()
    {
        var (_, module) = Bind();
        var forall = Declaration<BoundFunctionDecl>(module, "Band").Forall.Single();
        var binding = forall.Bindings.Single();
        Assert.Equal(("m", "Integer"), (binding.Name, binding.Declared?.Format()));
        Assert.Equal(">=", Assert.IsType<BoundBinary>(HirBinder.Unwrap(forall.Where!)).Operator);
        var input = forall.Rows.Single().Inputs.Single();
        Assert.Equal(("m", "Integer"), (Assert.IsAssignableFrom<BoundReference>(HirBinder.Unwrap(input.Value)).Name, input.Slot?.Type?.Name.Format()));
    }

    [Fact]
    public void VerifyRowInputs_BindIntoTheirSlots()
    {
        var (_, module) = Bind();
        var row = Declaration<BoundFunctionDecl>(module, "Area").Verify.Single().Rows[0];
        var input = row.Inputs.Single();
        Assert.Equal(new BoundRowSlot("s", BoundRowSlotKind.Parameter, input.Slot!.Declared, input.Slot.Type), input.Slot);
        Assert.Equal("Shape", input.Slot.Type?.Name.Format());
        Assert.Same(input.Slot, row.SlotOf(input.Syntax));
    }

    [Fact]
    public void EveryNodeOfEveryExpressionRoot_HasAnIrNode()
    {
        var (_, module) = Bind();
        var missing = ExpressionRootEnumerator.Enumerate(module.Syntax)
            .SelectMany(root => Descendants(root.Node))
            .Where(node => module.Node(node) is null)
            .Select(node => $"{node.GetType().Name} at {node.Location}")
            .ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Binding_IsBuiltOncePerAnalysis_AndIsTheSameForTheSameSource()
    {
        var (result, first) = Bind();
        Assert.Same(first, result.Hir.Single());
        var (_, again) = Bind();
        Assert.Equal(Dump(first), Dump(again));
    }

    [Fact]
    public void FolderMode_PreservesResolvedModuleNameForHirAndDocInferredTypes()
    {
        const string source = """
            module Orders

            pure Id(x: Integer): Integer
            {
              return x

              verify "ok" {
                (42) == 42
              }
            }
            """;
        var parsed = TrulicParser.Parse(source);
        var config = TrulicProjectConfig.Empty with
        {
            ModuleNames = new ModuleNamesConfig(ModuleNamesMode.Folders, Prefix: "Acme"),
        };
        var root = Path.Combine(Path.GetTempPath(), "trulic-folder-hir");
        var filePath = Path.Combine(root, "billing", "Orders.trulic");
        var analysis = SemanticAnalyzer.Analyze([parsed], config, [filePath], root);

        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var bound = Assert.Single(analysis.Hir);
        Assert.Equal("Acme.billing.Orders", bound.Name);

        var inferred = DocInferredTypes.From(analysis);
        var fn = Assert.IsType<BoundFunctionDecl>(bound.Declarations.Single());
        var rowInput = fn.Verify.Single().Rows.Single().Inputs.Single().Value;
        Assert.Equal("Integer", inferred.TypeOf("Acme.billing.Orders", rowInput));
    }

    [Fact]
    public void DecoratingCheck_PreservesValueRejectionErrorSpellingInDocs()
    {
        const string source = """
            module Hir.DecoratingCheck

            error Fault {
              Blocked
            }

            union Gate {
              Open
              Closed

              transitions {
                init Open
                Go: Open => Closed
              }
            }

            shape Desk {
              Gate: Gate
              Problem: Fault
              Active: Boolean

              transitions on Gate {
                init { Gate: Gate.Open, Problem: Fault.Blocked, Active: true }
                Go
                  check Active rejects Problem
              }
            }
            """;
        var parsed = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([parsed]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var docs = DocSystemBuilder.Build(analysis.Modules, analysis);
        var desk = docs.System.Modules.Single().Shapes.Single(s => s.Name == "Desk");
        var go = desk.TransitionGraph!.Transitions.Single(t => t.Name == "Go");
        var check = Assert.Single(go.Checks);
        Assert.Contains("Problem: Fault", check.Rejects, StringComparison.Ordinal);
    }

    [Fact]
    public void UnbracedStatementArms_BindStatementsInsideBlocks()
    {
        const string source = """
            module Hir.StmtArms

            error Err {
              Bad
            }

            union Kind {
              A
              B
              C
            }

            pure Pick(k: Kind): Integer rejects Err {
              return match k {
                A => let value = 1
                B => return 2
                C => reject Err.Bad
              }
            }
            """;
        var parsed = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([parsed]);
        var bound = Assert.Single(analysis.Hir);
        var fn = Declaration<BoundFunctionDecl>(bound, "Pick");
        var match = Assert.IsType<BoundMatch>(HirBinder.Unwrap(Returned(fn)));

        var letArm = Assert.IsType<BoundBlock>(HirBinder.Unwrap(match.Arms[0].Body));
        var boundLet = Assert.IsType<BoundLet>(Assert.Single(letArm.Statements));
        Assert.Equal("value", boundLet.Name);
        Assert.Same(boundLet, bound.Node(boundLet.Syntax));

        var retArm = Assert.IsType<BoundBlock>(HirBinder.Unwrap(match.Arms[1].Body));
        Assert.IsType<BoundReturn>(Assert.Single(retArm.Statements));

        var rejArm = Assert.IsType<BoundBlock>(HirBinder.Unwrap(match.Arms[2].Body));
        Assert.IsType<BoundReject>(Assert.Single(rejArm.Statements));
    }

    private const string Decorated = """
        module Hir.Decorated

        error Fault {
          Blocked
        }

        error ParseError {
          Empty
        }

        shape Preferences {
          Step: Integer
        }

        union Gate {
          Open
          Closed

          transitions {
            init Open
            Go: Open => Closed
          }
        }

        shape Desk {
          Gate: Gate
          Seen: Integer
          Options: Preferences
          Active: Boolean

          transitions on Gate {
            init { Gate: Gate.Open, Seen: 0, Options: Preferences { Step: 1 }, Active: true }
            Go
              check Active rejects Fault.Blocked
              with { Seen: Seen + 1, Options: Preferences { Step: Seen } }
          }
        }

        pure Parse(text: String): Integer
          rejects ParseError
        {
          if (text == "") { reject ParseError.Empty }
          return text.Length

          verify "parse" {
            ("") rejects ParseError.Empty
            ("a") == 1
          }
        }

        pure Size(text: String): Integer
        {
          return match Parse(text) {
            Empty => 0
            n => n
          }

          verify "size" {
            ("") == 0
            ("ab") == 2
          }
          verify "never negative" forall (t) {
            (t) >= 0
          }
        }
        """;

    /// <summary>Binds the parsed module alone, with no analysis run before it: every fact below comes from the binder's
    /// own typing.</summary>
    private static BoundModule BindParsed(string source) => HirBinder.Bind([TrulicParser.Parse(source)]).Single();

    /// <summary>A call written on its receiver types as the function it applies: a parameter whose type the caller spells another way, an option a presence test proves inside a
    /// declaration check, and an enum member named by a dotted name.</summary>
    [Theory]
    [InlineData("""
        module Scope.Caller
        import Scope.Library { Check, Make }
        type Count: Decimal
        pure Rule(x: Integer): Integer { return Make(x).Check() }
        """, "Make(x).Check()", "Integer")]
    [InlineData("""
        module Scope.Caller
        error E { Bad }
        shape Named {
          N: Option<String>
          check N == None || N.Length > 0 rejects E.Bad
        }
        """, "N.Length", "Integer")]
    [InlineData("""
        module Scope.Caller
        enum Color {
          Red
          Blue
        }
        pure Describe(c: Color): String { return "x" }
        pure Rule(): String { return Color.Red.Describe() }
        """, "Color.Red.Describe()", "String")]
    public void AReadTheRewriteUsedToType_IsTypedAsWritten(string source, string read, string type)
    {
        var library = TrulicParser.Parse("""
            module Scope.Library
            type Count: Integer
            pure Make(n: Integer): Count { return n }
            pure Check(pin: Count): Integer { return 1 }
            """);
        var caller = TrulicParser.Parse(source);
        var bound = HirBinder.Bind([library, caller])[1];
        var analysis = bound.Analysis;
        var node = ExpressionRootEnumerator.Enumerate(caller)
            .SelectMany(root => Nodes(root.Node))
            .Single(candidate => SyntaxSpelling.Spell(candidate) == read);

        Assert.Equal(type, bound.TypeOf(node)?.Name.Format());
        Assert.Empty(analysis.Facts.DiagnosticsBeside([], analysis));

        static IEnumerable<SyntaxView> Nodes(SyntaxView node) => SyntaxWalk.Children(node).SelectMany(Nodes).Prepend(node);
    }

    private const string RejectingMatch = """
        module Scope.Risk

        error E {
          Bad
        }

        pure Risk(n: Integer): Integer
          rejects E
        {
          if (n < 0) {
            reject E.Bad
          }
          return n
        }

        pure Score(n: Integer): Integer
        {
          return match Risk(n) {
            E.Bad => 0
            value => value + 1
          }
        }
        """;

    /// <summary>The scope of a rejecting match's success arm holds its binder at the success type, in a body with no
    /// <c>let</c>: the typing settles the handling after its first walk of the scope.</summary>
    [Fact]
    public void ARejectingMatchsSuccessBinder_IsInTheScopeOfItsArm()
    {
        var bound = BindParsed(RejectingMatch);
        var score = bound.Syntax.Declarations.OfType<FunctionDeclarationSyntax>().Single(function => function.Name == "Score");
        var sum = Nodes(score.Body!).OfType<BinaryExpressionSyntax>().Single();

        var scope = bound.ScopeAt(sum);

        Assert.NotNull(scope);
        Assert.Equal("Integer", scope.Types["value"].Format());
        Assert.Equal("Integer", scope.BoundTypes["value"].Name.Format());

        static IEnumerable<SyntaxView> Nodes(SyntaxView node) => SyntaxWalk.Children(node).SelectMany(Nodes).Prepend(node);
    }

    private const string Tender = """
        module Test.Tender

        shape Card {
          Number: Integer
        }

        union Tender(Card, List<Integer>) {
          Cash(Amount: Integer)
        }

        pure Amount(t: Tender): Integer {
          return match t {
            Card c => c.Number
            List<Integer> l => 0
            Cash(a) => a
          }
        }
        """;

    /// <summary>Each arm's scope holds the value its pattern binds, at the type of its case, and no binder of a
    /// sibling arm (#1980).</summary>
    [Fact]
    public void ATypeCasesBinder_IsInTheScopeOfItsArmOnly()
    {
        var bound = BindParsed(Tender);
        var amount = bound.Syntax.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        var arms = Nodes(amount.Body!).OfType<MatchExpressionSyntax>().Single().Arms;

        Assert.Equal(
            [
                "a: -, c: Card, l: -, t: Tender",
                "a: -, c: -, l: List<Integer>, t: Tender",
                "a: Integer, c: -, l: -, t: Tender",
            ],
            arms.Select(arm => Names(bound.ScopeAt(arm.Body!)!)));

        static string Names(BoundScope scope) => string.Join(", ", new[] { "a", "c", "l", "t" }
            .Select(name => $"{name}: {(scope.BoundTypes.TryGetValue(name, out var type) ? type.Name.Format() : "-")}"));
        static IEnumerable<SyntaxView> Nodes(SyntaxView node) => SyntaxWalk.Children(node).SelectMany(Nodes).Prepend(node);
    }

    [Fact]
    public void DecoratingClauses_AreTypedAsWritten_WithoutAnAnalysisRun()
    {
        var desk = Declaration<BoundShapeDecl>(BindParsed(Decorated), "Desk");
        var clauses = desk.Transitions!.Entries.Single(entry => entry.Name == "Go").Clauses!;

        var check = clauses.Checks.Single();
        var active = Assert.IsType<BoundFieldReference>(HirBinder.Unwrap(check.Condition));
        Assert.Equal(("Active", "Boolean"), (active.Name, active.Type?.Name.Format()));
        Assert.Equal("Fault", HirBinder.Unwrap(check.Rejects).Type?.Name.Format());

        var seen = Assert.IsType<BoundBinary>(HirBinder.Unwrap(clauses.Updates[0].Value));
        Assert.Equal("Integer", seen.Type?.Name.Format());
        var options = Assert.IsType<BoundRecord>(HirBinder.Unwrap(clauses.Updates[1].Value));
        Assert.Equal(("Preferences", "Preferences"), (options.Type?.Name.Format(), options.Written.Type?.Name.Format()));
        Assert.Equal("Integer", HirBinder.Unwrap(options.Fields.Single().Value).Type?.Name.Format());
    }

    [Fact]
    public void ForallBinder_IsTypedByItsUse_WithoutAnAnalysisRun()
    {
        var forall = Declaration<BoundFunctionDecl>(BindParsed(Decorated), "Size").Forall.Single();
        var binding = forall.Bindings.Single();
        Assert.Null(((ForallBindingSyntax)SyntaxView.Of(binding.Syntax)!).Type);
        Assert.Equal(("t", "String", "String", false),
            (binding.Name, binding.Declared?.Format(), binding.Type?.Name.Format(), binding.UsedAtTwoTypes));
    }

    [Fact]
    public void MatchOverARejectingCall_TakesTheCalleesRejectionHandling_WithoutAnAnalysisRun()
    {
        var size = Declaration<BoundFunctionDecl>(BindParsed(Decorated), "Size");
        var match = Assert.IsType<BoundMatch>(HirBinder.Unwrap(Returned(size)));
        Assert.Equal("ParseError", match.Handled?.Errors.Head);
        Assert.Equal(["Empty"], match.Handled!.Kinds);
        Assert.Equal("Result<Integer, ParseError>", HirBinder.Unwrap(match.Subject).Type?.Name.Format());
        Assert.Equal("ParseError", match.Arms[0].Pattern.Type?.Name.Format());
    }

    [Fact]
    public void MatchOverRejectingReceiverAliasAndTemporal_CarriesHandling_WithoutAnAnalysisRun()
    {
        const string source = """
            module Hir.MatchHandlingSubjects

            error ParseError {
              Empty
            }

            error NumError {
              NotPositive
            }

            type PositiveInt: Integer
              check it > 0 rejects NumError.NotPositive

            pure Parse(s: String): Integer
              rejects ParseError
              check s.Length > 0 rejects ParseError.Empty
            {
              return s.Length

              verify "ok" {
                ("ab") == 2
              }
            }

            pure FromReceiver(text: String): Integer
            {
              return match text.Parse() {
                Empty => 0,
                n => n
              }

              verify "ok" {
                ("ab") == 2
              }
            }

            pure FromAlias(n: Integer): Integer
            {
              return match PositiveInt(n) {
                NotPositive => 0,
                v => v
              }

              verify "ok" {
                (1) == 1
              }
            }

            pure FromTemporal(dt: LocalDateTime, zone: Zone): Boolean
            {
              return match dt.at(zone) {
                AmbiguousByDaylightSaving => false,
                SkippedByDaylightSaving => false,
                _ => true
              }

              verify "ok" {
                (LocalDateTime.Of(2026, 6, 1, 12, 0, 0), Zone.Utc) == true
              }
            }
            """;
        var module = BindParsed(source);

        var receiverMatch = Assert.IsType<BoundMatch>(HirBinder.Unwrap(Returned(Declaration<BoundFunctionDecl>(module, "FromReceiver"))));
        Assert.Equal("ParseError", receiverMatch.Handled?.Errors.Head);
        Assert.Equal(["Empty"], receiverMatch.Handled!.Kinds);
        Assert.Equal("Result<Integer, ParseError>", HirBinder.Unwrap(receiverMatch.Subject).Type?.Name.Format());
        Assert.Equal("ParseError", receiverMatch.Arms[0].Pattern.Type?.Name.Format());

        var aliasMatch = Assert.IsType<BoundMatch>(HirBinder.Unwrap(Returned(Declaration<BoundFunctionDecl>(module, "FromAlias"))));
        Assert.Equal("NumError", aliasMatch.Handled?.Errors.Head);
        Assert.Equal(["NotPositive"], aliasMatch.Handled!.Kinds);
        Assert.Equal("Result<PositiveInt, NumError>", HirBinder.Unwrap(aliasMatch.Subject).Type?.Name.Format());
        Assert.Equal("NumError", aliasMatch.Arms[0].Pattern.Type?.Name.Format());

        var temporalMatch = Assert.IsType<BoundMatch>(HirBinder.Unwrap(Returned(Declaration<BoundFunctionDecl>(module, "FromTemporal"))));
        Assert.Equal("DaylightSavingFault", temporalMatch.Handled?.Errors.Head);
        Assert.Contains("AmbiguousByDaylightSaving", temporalMatch.Handled!.Kinds);
        Assert.Contains("SkippedByDaylightSaving", temporalMatch.Handled!.Kinds);
        Assert.Equal("DaylightSavingFault", temporalMatch.Arms[0].Pattern.Type?.Name.Format());
    }

    [Fact]
    public void CallInACheck_BindsItsFieldArgument()
    {
        const string source = """
            module Hir.DottedReceiver

            error NameFault {
              Short
            }

            pure Len(s: String): Integer
            {
              return s.Length

              verify "len" {
                ("ab") == 2
              }
            }

            shape Name {
              Text: String

              check Len(Text) > 0 rejects NameFault.Short
            }
            """;
        var (_, module) = Bind(source);
        var check = Declaration<BoundShapeDecl>(module, "Name").Checks.Single();
        var call = Assert.IsType<BoundCall>(HirBinder.Unwrap(Assert.IsType<BoundBinary>(HirBinder.Unwrap(check.Condition)).Left));

        Assert.Equal(new BoundDeclarationSymbol("Hir.DottedReceiver", "Len"), call.Target);
        var receiver = Assert.IsAssignableFrom<BoundReference>(HirBinder.Unwrap(Assert.Single(call.Arguments)));
        Assert.Equal(("Text", "String"), (receiver.Name, receiver.Type?.Name.Format()));
        Assert.Equal((19, 13, 19, 17), (receiver.Location.Line, receiver.Location.Column, receiver.End!.Line, receiver.End.Column));
        Assert.Contains(receiver, module.AllNodes());
    }

    [Fact]
    public void Analysis_RefusesAForallBinderOnlyWhenItsUsesGiveItNoType()
    {
        const string source = """
            module Hir.ForallUses

            pure Twice(k: Integer): Integer
            {
              return k * 2

              verify "twice" {
                (2) == 4
              }
            }

            pure Same(k: Integer): Integer
            {
              return k

              verify "same" {
                (2) == 2
              }
              verify "through a receiver call" forall (m) {
                (m.Twice()) != 1
              }
              verify "unused" forall (k, z) {
                (k) == k
              }
            }
            """;
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var refused = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.ForallBindingUnresolved);
        Assert.Equal((22, 30), (refused.Location.Line, refused.Location.Column));
        var binders = Declaration<BoundFunctionDecl>(result.Hir.Single(), "Same").Forall.SelectMany(block => block.Bindings);
        Assert.Equal(["m: Integer", "k: Integer", "z: "], binders.Select(binding => $"{binding.Name}: {binding.Type?.Name.Format()}"));
    }

    [Fact]
    public void Analysis_ChecksADecoratingRowLabel_AgainstTheCapabilitiesItsBlockLends()
    {
        const string source = """
            module Hir.LentCapability

            union Status {
              Draft
              Active

              transitions {
                using [Moment]
                init Draft
                Activate: Draft => Active
              }
            }

            shape Job {
              Id: Integer
              Status: Status

              transitions on Status {
                init { Id: 1, Status: Status.Draft }
                verify "row" {
                  Activate(Job { Id: 1, Status: Status.Draft }, moment: "2026-01-01T00:00:00Z") is { Status: Status.Active }
                }
              }
            }
            """;
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var mismatch = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.CapabilityLabelCaseMismatch);
        Assert.Equal((21, 53, "Moment"), (mismatch.Location.Line, mismatch.Location.Column, mismatch.Expected!.Single()));
        var job = Declaration<BoundShapeDecl>(result.Hir.Single(), "Job");
        Assert.Empty(job.Transitions!.Capabilities);
        Assert.Equal(new[] { "Moment" }, job.Transitions.CapabilitiesInForce.ToArray());
    }

    private const string ReadsAndRejections = """
        module Hir.Reads

        error RadiusError {
          NotPositive
        }

        shape Circle {
          Radius: Integer
          check Radius > 0 rejects RadiusError.NotPositive
        }

        entity Account {
          Id: Integer
          Balance: Integer
          check Balance >= 0 rejects RadiusError.NotPositive
        }

        pure Starts(code: String): Boolean
        {
          return code.startsWith("a")

          verify "starts" {
            ("ab") == true
          }
        }

        pure Keep(xs: List<Integer>): List<Integer>
        {
          return xs.filter(x => x > 0)

          verify "keeps" {
            ([1]) == [1]
          }
        }

        contextual Late(at: Instant): Boolean
          using [Moment]
        {
          return Moment > at

          verify "late" {
            ("2026-01-01T00:00:00Z", Moment: "2026-03-02T00:00:00Z") == true
          }
        }

        union Gate {
          Open
          Closed

          transitions {
            init Open
            Go: Open => Closed
          }
        }

        shape Desk {
          Gate: Gate
          Active: Boolean

          transitions on Gate {
            init { Gate: Gate.Open, Active: true }
            Go
              check Active rejects RadiusError.NotPositive
          }
        }
        """;

    [Theory]
    [InlineData("Starts", "startsWith", "String")]
    [InlineData("Keep", "filter", "List<Integer>")]
    public void BuiltInReceiverMethod_BindsToTheIntrinsicItCalls(string function, string method, string receiver)
    {
        var (_, module) = Bind(ReadsAndRejections);
        var call = Assert.IsType<BoundCall>(HirBinder.Unwrap(Returned(Declaration<BoundFunctionDecl>(module, function))));
        Assert.Equal(new BoundIntrinsicSymbol(method), call.Target);
        Assert.Equal(new BoundIntrinsicSymbol(method), Assert.IsType<BoundMemberAccess>(call.Callee).Symbol);
        Assert.Equal(receiver, call.ReceiverType?.Name.Format());
        Assert.IsType<BoundParameterReference>(call.Receiver);
    }

    [Fact]
    public void CapabilityRead_BindsAsTheCapability_NotAParameter()
    {
        var (_, module) = Bind(ReadsAndRejections);
        var comparison = Assert.IsType<BoundBinary>(HirBinder.Unwrap(Returned(Declaration<BoundFunctionDecl>(module, "Late"))));
        var moment = Assert.IsType<BoundCapabilityReference>(comparison.Left);
        Assert.Equal((new BoundCapabilitySymbol("Moment"), "Instant"), (moment.Symbol, moment.Type?.Name.Format()));
        Assert.IsType<BoundParameterReference>(comparison.Right);
    }

    [Theory]
    [InlineData("Circle", "Radius")]
    [InlineData("Account", "Balance")]
    public void RecordCheck_ReadsTheRecordsField_AndRejectsWithTheErrorItNames(string record, string field)
    {
        var (_, module) = Bind(ReadsAndRejections);
        var check = module.DeclarationsOf<BoundRecordDecl>().Single(declaration => declaration.Name == record).Checks.Single();
        var read = Assert.IsType<BoundFieldReference>(Assert.IsType<BoundBinary>(HirBinder.Unwrap(check.Condition)).Left);
        Assert.Equal((field, false, new BoundFieldSymbol(field), "Integer"),
            (read.Name, read.WrittenWithSelf, read.Symbol, read.Type?.Name.Format()));

        var rejects = Assert.IsType<BoundPath>(HirBinder.Unwrap(check.Rejects));
        Assert.Equal("RadiusError", rejects.Type?.Name.Format());
        var symbol = Assert.IsType<BoundVariantSymbol>(rejects.Symbol);
        Assert.Equal(("NotPositive", new BoundTypeIdentity.Declared("Hir.Reads", "RadiusError")),
            (symbol.Name, symbol.Owner.Identity));
    }

    [Fact]
    public void Transitions_SayWhetherTheyDecorateOrAreDecorated()
    {
        var (_, module) = Bind(ReadsAndRejections);
        var gate = Declaration<BoundUnionDecl>(module, "Gate").Transitions!;
        var desk = Declaration<BoundShapeDecl>(module, "Desk").Transitions!;
        Assert.Equal((true, false), (gate.Decorated, gate.Decorating));
        Assert.Equal((false, true), (desk.Decorated, desk.Decorating));

        var plain = Declaration<BoundShapeDecl>(Bind().Module, "Door").Transitions!;
        Assert.Equal((false, false), (plain.Decorated, plain.Decorating));
    }

    private const string Lending = """
        module Hir.Lending

        error Fault {
          Blocked
        }

        union Gate {
          Open
          Closed

          transitions {
            init Open
            Make: init => Open
            Go(force: Boolean): Open => Closed
            Go: Closed => Open
            Shut: Open => Closed
          }
        }

        shape Desk {
          Gate: Gate
          Active: Boolean

          transitions on Gate {
            Shut(note: String)
              check Active rejects Fault.Blocked
          }
        }
        """;

    [Fact]
    public void ADecoratingBlock_HoldsEachTransitionItTakesOver()
    {
        static string Show(BoundTransitions block) => string.Join(" | ", block.Lent.Select(lent =>
            $"{lent.Name}({string.Join(", ", lent.Parameters.Select(p => $"{p.Name}: {p.Type?.Name.Format()}{(p.Own is null ? "" : " own")}"))})"
            + $" lends {lent.LentParameters} checks {lent.Clauses?.Checks.Length ?? 0} moves {lent.Moves}"))
            + $" ; starts {block.StartState}";

        var parsed = TrulicParser.Parse(Lending);
        var written = Declaration<BoundShapeDecl>(HirBinder.Bind([parsed]).Single(), "Desk").Transitions!;

        const string expected = "Go(force: Boolean) lends 1 checks 0 moves True | Go() lends 0 checks 0 moves True"
            + " | Shut(note: String own) lends 0 checks 1 moves True ; starts Open";
        Assert.Equal(expected, Show(written));
        Assert.Empty(Declaration<BoundUnionDecl>(HirBinder.Bind([parsed]).Single(), "Gate").Transitions!.Lent);
    }

    private const string RefusedBench = """
        module Hir.Refused
        import Hir.Lending { Gate, Fault }

        shape Bench {
          Gate: Gate
          Active: Boolean

          transitions on Gate {
            Shut
              check Active rejects Fault.Blocked
          }
        }
        """;

    [Fact]
    public void TransitionOwners_ReadFromTheFold_NameEachOverloadTheBlockTakesOver()
    {
        IReadOnlyList<ParsedModule> modules = [TrulicParser.Parse(Lending), TrulicParser.Parse(RefusedBench)];
        (string Target, string Host)[] expected =
        [
            ("Hir.Lending.Gate.Make", "Hir.Lending.Gate"),
            ("Hir.Lending.Gate.Go_1", "Hir.Lending.Gate"),
            ("Hir.Lending.Gate.Go_2", "Hir.Lending.Gate"),
            ("Hir.Lending.Gate.Shut", "Hir.Lending.Gate"),
            ("Hir.Lending.Desk.Go_0", "Hir.Lending.Desk"),
            ("Hir.Lending.Desk.Go_1", "Hir.Lending.Desk"),
            ("Hir.Lending.Desk.Shut", "Hir.Lending.Desk"),
        ];
        var bound = HirBinder.Bind(modules);

        Assert.Equal(expected, TransitionOwners.Targets(modules));
        Assert.Equal(expected, TransitionOwners.Targets(bound));
        Assert.Equal(expected, bound.SelectMany(BoundTransitionOwner.Of).Select(owner => (owner.Target, owner.Host)));
    }

    [Fact]
    public void TheFold_CannotBeChangedAfterItIsRead()
    {
        var fold = TransitionDecoration.Fold([TrulicParser.Parse(Lending)]);
        var desk = Assert.Single(Assert.Single(fold.Unions).Decorations);
        var go = desk.Transitions[0];

        Assert.Throws<NotSupportedException>(() => ((IList<TransitionFold.LentTransition>)desk.Transitions).RemoveAt(1));
        Assert.Throws<NotSupportedException>(() => ((IList<TransitionFold.Decoration>)fold.Unions[0].Decorations).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<TransitionFold.Union>)fold.Unions).Clear());
        Assert.Equal(3, desk.Transitions.Count());
        Assert.Equal("Go_0", desk.NameOf(go));
    }

    private static IEnumerable<SyntaxView> Descendants(SyntaxView node) =>
        SyntaxWalk.Children(node).SelectMany(Descendants).Prepend(node);

    private static string Dump(BoundModule module) =>
        string.Join("\n", module.AllNodes().Select(node =>
            $"{node.GetType().Name} {node.Location.Line}:{node.Location.Column} {BoundModule.TypeOf(node)?.Name.Format()} {BoundModule.SymbolOf(node)}"));
}
