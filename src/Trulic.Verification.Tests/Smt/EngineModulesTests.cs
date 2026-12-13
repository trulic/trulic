using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The verification engine walks a module as written and reads every typing fact of it from the typed IR bound over
/// that module: no pass rewrites the module first, and no fact is read from a stamp on a syntax node.
/// </summary>
public class EngineModulesTests
{
    [Fact]
    public void ABareCasePattern_StaysAsWritten_AndTheTypedIrNamesItsUnion()
    {
        var hir = Bound("""
            module Test.A

            union Status {
              Active
              Closed
            }

            pure IsOpen(s: Status): Boolean {
              return match s {
                Active => true
                Closed => false
              };
            }
            """);

        var match = Matches(hir).Single();
        var pattern = Assert.IsType<IdentifierExpr>(match.Arms[0].Pattern);
        Assert.Equal("Active", pattern.Name);
        Assert.Equal(("Status", "Active"), WrittenCases.OfPattern(hir.BindPattern(pattern), hir, hir.Analysis.EffectiveVariantsOf));
        Assert.Equal([0, 1], hir.LiveArms(match).Select(live => live.Index));
        Assert.True(hir.ClosedByUnguardedArms(match, ["Active", "Closed"]));
    }

    [Fact]
    public void APayloadCasePattern_IsReadFromTheTypedIr()
    {
        var hir = Bound("""
            module Test.A

            union Amount {
              Empty
              Has(Value: Integer)
            }

            pure Size(a: Amount): Integer {
              return match a {
                Has(v) => v
                Empty => 0
              };
            }
            """);

        var match = Matches(hir).Single();
        Assert.IsType<CallExpr>(match.Arms[0].Pattern);
        Assert.Equal(("Amount", "Has"), WrittenCases.OfPattern(hir.BindPattern(match.Arms[0].Pattern), hir, hir.Analysis.EffectiveVariantsOf));
        Assert.Equal(("Amount", "Empty"), WrittenCases.OfPattern(hir.BindPattern(match.Arms[1].Pattern), hir, hir.Analysis.EffectiveVariantsOf));
    }

    [Fact]
    public void ABareCaseValue_IsNamedByTheTypedIr()
    {
        var hir = Bound("""
            module Test.A

            union Status {
              Active
              Closed
            }

            pure Start(): Status {
              return Active;
            }
            """);

        var value = Descendants(Function(hir).Body!).OfType<IdentifierExpr>().Single(id => id.Name == "Active");
        Assert.Equal(("Status", "Active"), WrittenCases.OfValue(hir.Bind(value), hir));
    }

    [Fact]
    public void ABooleanMatch_IsClosedByItsTrueAndFalseArms()
    {
        var hir = Bound("""
            module Test.A

            pure Bit(b: Boolean): Integer {
              return match b {
                true => 1
                false => 0
              };
            }
            """);

        var match = Matches(hir).Single();
        Assert.Null(hir.HandlingOf(match));
        Assert.True(hir.ClosedByUnguardedArms(match, subjectVariants: null));
    }

    [Fact]
    public void AReceiverCall_NamesTheFunction_WithTheReceiverAsItsFirstArgument()
    {
        var hir = Bound("""
            module Test.A

            pure Double(n: Integer): Integer {
              return n * 2;
            }

            pure Quadruple(n: Integer): Integer {
              return n.Double().Double();
            }
            """);

        var quadruple = hir.Syntax.Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Quadruple");
        var outer = Assert.IsType<CallExpr>(Assert.IsType<ReturnStatement>(Assert.Single(quadruple.Body!.Statements)).Value);
        var call = hir.ReceiverFunctionCall(outer);
        Assert.NotNull(call);
        Assert.Equal("Double", call.Value.Function.Name);
        var receiver = Assert.IsType<CallExpr>(Assert.Single(call.Value.Arguments));
        var inner = hir.ReceiverFunctionCall(receiver);
        Assert.NotNull(inner);
        Assert.Equal("n", Assert.IsType<IdentifierExpr>(Assert.Single(inner.Value.Arguments)).Name);
    }

    [Fact]
    public void AnImplicitWidening_IsReadFromTheTypedIr()
    {
        var hir = Bound("""
            module Test.A

            pure Widen(n: Integer): Decimal
              verify "widens" {
                (2) == 2.0
              }
            {
              return n;
            }
            """);

        var read = Descendants(Function(hir).Body!).OfType<IdentifierExpr>().Single(id => id.Name == "n");
        Assert.Equal(new BoundConversionKind.Widen("Integer", "Decimal"), hir.ConversionAt(read));
    }

    [Fact]
    public void ARowsNamedInputs_AreReadInTheOrderOfTheSlotsTheyFill()
    {
        var hir = Bound("""
            module Test.A

            pure Exceeds(cc: Integer, maximum: Integer): Boolean
              verify "named out of order" {
                (maximum: 6, cc: 7) == true
              }
            {
              return cc > maximum;
            }
            """);

        var assertion = Function(hir).VerifyBlocks.Single().Assertions.Single();
        var row = hir.Row(assertion);
        Assert.NotNull(row);
        var inputs = row.InputsBySlot().ToList();
        Assert.Equal(["cc", "maximum"], inputs.Select(input => input.Slot!.Name));
        Assert.Equal(["7", "6"], inputs.Select(input => Assert.IsType<LiteralExpr>(input.Written).RawValue));
    }

    [Fact]
    public void AnotherModuleOfTheSet_IsBoundOnce_AsItStands()
    {
        var modules = Parse(
            """
            module Test.A

            import Test.B

            pure Twice(n: Integer): Integer {
              return Double(n);
            }
            """,
            """
            module Test.B

            pure Double(n: Integer): Integer {
              return n * 2;
            }
            """);
        var hir = EngineModules.Bind(modules[0], modules);

        var declaring = hir.Declaring(modules[1]);

        Assert.Same(modules[0], hir.Syntax);
        Assert.Same(hir, hir.Declaring(modules[0]));
        Assert.Same(modules[1], declaring.Syntax);
        Assert.Same(declaring, hir.Declaring(modules[1]));
        var product = Descendants(modules[1].Declarations.OfType<FunctionDecl>().Single().Body!).OfType<BinaryExpr>().Single();
        Assert.Equal("Integer", declaring.TypeOf(product)?.Name.Head);
    }

    [Fact]
    public void ANodeWithoutASelfField_IsKeptByTheSelfFieldNormalizer_SoTheTypedIrStillFindsIt()
    {
        var hir = Bound("""
            module Test.A

            pure Clamp(n: Integer): Integer {
              return if (n < 0) { 0 } else { n + 1 };
            }
            """);

        var body = Function(hir).Body!;
        foreach (var node in Descendants(body))
            Assert.Same(node, SelfFieldNormalizer.Normalize(node));
    }

    [Fact]
    public void ACopyTheSelfFieldNormalizerBuilds_ReadsAsTheWrittenNode()
    {
        var hir = Bound("""
            module Test.A

            error G {
              Negative
            }

            pure Gap(n: Integer): Integer
              rejects G
              check n >= 0 rejects G.Negative
              verify "g" {
                (1) == 1
                (-1) rejects Negative
              }
            {
              return n;
            }

            pure Twice(n: Integer): Integer
              verify "t" {
                (2) == 4
              }
            {
              return n * 2;
            }

            union St {
              Open
              Closed(Fee: Integer)
            }

            shape Acct {
              Cap: Integer
              Status: St

              transitions on Status {
                Adjust(amount: Integer) {
                  Open => Closed(amount)
                    check match Gap(amount - self.Cap) {
                      G.Negative => false
                      v => v >= self.Cap.Twice()
                    } rejects G.Negative
                }
              }
            }
            """);

        var written = hir.AllNodes().Select(node => node.Syntax).OfType<MatchExpr>().Distinct().Single();
        var copy = Assert.IsType<MatchExpr>(SelfFieldNormalizer.Normalize(written));

        Assert.NotSame(written, copy);
        Assert.NotNull(hir.HandlingOf(written));
        Assert.Equal(hir.HandlingOf(written), hir.HandlingOf(copy));
        Assert.Equal(hir.LiveArms(written).Select(live => live.Index), hir.LiveArms(copy).Select(live => live.Index));
        var rebuilt = Descendants(copy).Where(node => !ReferenceEquals(SelfFieldNormalizer.Written(node), node)).ToList();
        Assert.NotEmpty(rebuilt);
        foreach (var node in Descendants(copy).Where(node => node is MatchExpr or CallExpr or BinaryExpr or MemberAccessExpr or IdentifierExpr { Name: "Cap" }))
            Assert.NotNull(hir.Node(node));

        var twice = Descendants(copy).OfType<CallExpr>().Single(call => hir.ReceiverFunctionCall(call) is not null);
        var receiverCall = hir.ReceiverFunctionCall(twice);
        Assert.NotNull(receiverCall);
        Assert.Equal("Twice", receiverCall.Value.Function.Name);
        Assert.Equal("Cap", Assert.IsType<IdentifierExpr>(Assert.Single(receiverCall.Value.Arguments)).Name);
    }

    private static FunctionDecl Function(BoundModule hir) => hir.Syntax.Declarations.OfType<FunctionDecl>().Single();

    private static IEnumerable<MatchExpr> Matches(BoundModule hir) => Descendants(Function(hir).Body!).OfType<MatchExpr>();

    private static BoundModule Bound(string source)
    {
        var modules = Parse(source);
        return EngineModules.Bind(modules[0], modules);
    }

    private static ModuleDecl[] Parse(params string[] sources)
    {
        var modules = sources.Select(source => TrulicParser.Parse(source.ReplaceLineEndings("\n"))).ToArray();
        Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error
                && d.Code != Trulic.Compiler.Diagnostics.DiagnosticCodes.MissingHappyPathVerification);
        return modules;
    }

    private static IEnumerable<AstNode> Descendants(AstNode root)
    {
        var stack = new Stack<AstNode>([root]);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            foreach (var child in AstWalk.Children(node))
                stack.Push(child);
        }
    }
}
