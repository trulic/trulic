using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class TransitionContestedOwnershipTests
{
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public void ADecoratingScope_DistinguishesContestedAndInaccessibleFaultImports(bool reverse, int privateNamesakes)
    {
        const string library = "module P.C\nerror Fault {\nBad\nWorse\n}\nshape Holder { Bad: Fault }";
        const string union = """
            module P.A
            import P.C
            union Phase {
              Draft
              Paid
              transitions {
                init Draft
                Pay(k: Holder, at: Integer) {
                  Draft => Paid when at > 0
                  otherwise rejects Fault.Bad
                }
                verify "u" {
                  Pay(Draft, Holder { Bad: Fault.Worse }, 1) is Paid
                  Pay(Draft, Holder { Bad: Fault.Worse }, 0) rejects Fault.Bad
                }
              }
            }
            """;
        var libraryImport = privateNamesakes == 0 ? "import P.C as Cx { Holder, Fault }" : "import P.C as Cx { Holder }";
        var others = privateNamesakes == 2 ? "import P.D\nimport P.E" : "import P.D";
        var imports = reverse ? others + "\n" + libraryImport : libraryImport + "\n" + others;
        var decorating = $$"""
            module P.B
            import P.A { Phase }
            {{imports}}
            shape Order {
              St: Phase
              H: Holder
              Paid: Integer
              transitions on St {
                verify "o" {
                  Pay(Order { St: Phase.Draft, H: Holder { Bad: Cx.Fault.Bad }, Paid: 0 },
                    Holder { Bad: Cx.Fault.Worse }, 1) is { St: Phase.Paid }
                }
              }
            }
            """;
        var visibility = privateNamesakes == 0 ? "" : "private ";
        var sources = new List<string> { library, union, decorating, $"module P.D {visibility}shape Fault {{ X: Integer }}" };
        if (privateNamesakes == 2) sources.Add("module P.E private type Fault: String");
        var diagnostics = SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList()).Diagnostics;
        if (privateNamesakes == 0)
            AssertCollision(diagnostics, reverse ? "P.D" : "P.C", reverse ? "P.C" : "P.D", 4);
        else
            AssertMissingImport(diagnostics, privateNamesakes == 2 ? 10 : 9, 3,
                "the `transitions on St` block of shape 'Order' takes over transition 'Pay' of union 'Phase', whose "
                + "`rejects Fault.Bad` names 'Fault' of module 'P.C'; module 'P.B' does not import it, and the shape's entries name it",
                "import it: `import P.C { Fault }`");
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public void ARejectionRow_DistinguishesContestedAndInaccessibleFaultImports(bool reverse, int privateNamesakes)
    {
        const string library = """
            module P.L
            error Fault {
              Bad
              Worse
            }
            shape Holder { Bad: Fault }
            pure MakeHolder(): Holder
              verify "make" { () is { Bad: Fault.Worse } }
            { return Holder { Bad: Fault.Worse }; }
            """;
        var imports = privateNamesakes == 1 ? "import P.D" : reverse ? "import P.E\nimport P.D" : "import P.D\nimport P.E";
        var consumer = $$"""
            module P.M
            import P.L as L { Holder, MakeHolder }
            {{imports}}
            error Kind { Bad }
            shape Box {
              Kind: Holder
              N: Integer
              transitions {
                init { Kind: MakeHolder(), N: 0 }
                Go(n: Integer): _ => with { N: n }
                  check n != 3 rejects Kind.Bad
                verify "go" {
                  Go(Box { Kind: MakeHolder(), N: 0 }, 1) is { N: 1 }
                  Go(Box { Kind: MakeHolder(), N: 0 }, 3) rejects Fault.Worse
                }
              }
            }
            """;
        var visibility = privateNamesakes == 0 ? "" : "private ";
        var modules = new[] { library, consumer, $"module P.D {visibility}shape Fault {{ X: Integer }}", $"module P.E {visibility}type Fault: String" }
            .Select(TrulicParser.Parse).ToList();
        var diagnostics = SemanticAnalyzer.Analyze(modules).Diagnostics;
        if (privateNamesakes > 0)
        {
            AssertMissingImport(diagnostics, privateNamesakes == 1 ? 14 : 15, 55,
                "Verify row rejects 'Fault.Worse', but 'Fault' is not a declared error type; 'Box' transitions rejects 'P.L.Fault'.",
                "'Fault' is declared in 'P.L', and this module does not import it by name. A row that names "
                + "the block's error needs it in scope: `import P.L { Fault }`. A row that writes the member alone "
                + "(`rejects Worse`) is read in the block's error and needs no import.");
            return;
        }
        AssertCollision(diagnostics, reverse ? "P.E" : "P.D", reverse ? "P.D" : "P.E", 4);
        var rewritten = modules.Single(m => m.Name == "P.M");
        var analysis = ModuleAnalysis.Build(rewritten, modules);
        var error = Assert.IsType<VariantDomain>(TransitionRejections.BlockError(
            rewritten.Declarations.OfType<ShapeDecl>().Single().Transitions!, analysis));
        Assert.Null(TransitionRejections.HiddenOf(error, analysis));
    }

    private static void AssertMissingImport(IReadOnlyList<Diagnostic> diagnostics, int line, int column, string message, string help)
    {
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2001", diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(line, diagnostic.Location.Line);
        Assert.Equal(column, diagnostic.Location.Column);
        Assert.Equal(help, diagnostic.Help);
    }

    private static void AssertCollision(IReadOnlyList<Diagnostic> diagnostics, string first, string second, int line)
    {
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("TRULIC2082", diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal($"Name 'Fault' is imported from both module '{first}' and module '{second}'. Each visible name must "
            + $"have exactly one source: use a selective import (import {first} {{ … }} / import {second} {{ … }}) "
            + "to bring in only the names you need, or rename the declaration at its source.", diagnostic.Message);
        Assert.Equal(line, diagnostic.Location.Line);
        Assert.Equal(1, diagnostic.Location.Column);
        Assert.Null(diagnostic.Help);
    }
}
