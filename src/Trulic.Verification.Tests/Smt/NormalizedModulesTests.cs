using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The verification engine walks a normalized module and reads every typing fact of it from the typed IR bound over
/// that module, never from analysis side tables.
/// </summary>
public class NormalizedModulesTests
{
    [Fact]
    public void ACasePattern_IsOwnerQualified_AndTheTypedIrResolvesTheQualifiedForm()
    {
        var hir = Normalized("""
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

        var match = Descendants(hir.Syntax.Declarations.OfType<FunctionDecl>().Single().Body!).OfType<MatchExpr>().Single();
        var pattern = Assert.IsType<QualifiedIdentifierExpr>(match.Arms[0].Pattern);
        Assert.Equal(["Status", "Variants", "Active"], pattern.Parts);
        Assert.Equal("Active", Assert.IsType<BoundVariantSymbol>(hir.SymbolOf(pattern)).Name);
    }

    [Fact]
    public void AnImplicitWidening_IsReadFromTheTypedIrOfTheNormalizedModule()
    {
        var hir = Normalized("""
            module Test.A

            pure Widen(n: Integer): Decimal
              verify "widens" {
                (2) == 2.0
              }
            {
              return n;
            }
            """);

        var function = hir.Syntax.Declarations.OfType<FunctionDecl>().Single();
        var read = Descendants(function.Body!).OfType<IdentifierExpr>().Single(id => id.Name == "n");
        Assert.Equal(new BoundConversionKind.Widen("Integer", "Decimal"), hir.ConversionAt(read));
    }

    [Fact]
    public void ARowsNamedInputs_AreReadInTheOrderOfTheSlotsTheyFill()
    {
        var hir = Normalized("""
            module Test.A

            pure Exceeds(cc: Integer, maximum: Integer): Boolean
              verify "named out of order" {
                (maximum: 6, cc: 7) == true
              }
            {
              return cc > maximum;
            }
            """);

        var assertion = hir.Syntax.Declarations.OfType<FunctionDecl>().Single().VerifyBlocks.Single().Assertions.Single();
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
        var hir = NormalizedModules.Bind(Rewrite(modules), modules);

        var declaring = hir.Declaring(modules[1]);

        Assert.Same(hir, hir.Declaring(hir.Syntax));
        Assert.Same(modules[1], declaring.Syntax);
        Assert.Same(declaring, hir.Declaring(modules[1]));
        var product = Descendants(modules[1].Declarations.OfType<FunctionDecl>().Single().Body!).OfType<BinaryExpr>().Single();
        Assert.Equal("Integer", declaring.TypeOf(product)?.Type.Name);
    }

    private static BoundModule Normalized(string source)
    {
        var modules = Parse(source);
        return NormalizedModules.Bind(Rewrite(modules), modules);
    }

    private static ModuleDecl Rewrite(ModuleDecl[] modules) =>
        NormalizedModules.Rewrite(modules[0], modules, calleeEmits: NormalizedModules.CalleeEmits(modules));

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
