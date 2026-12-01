using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis.Mutation;

/// <summary>
/// The <c>Generate(module, allModules)</c> overload resolved against an
/// import closure: binder facts that live in an IMPORTED module — a variant
/// domain, a visible function name — must behave exactly as same-module
/// facts do, in both directions (a swap that becomes possible, and a
/// collision that must still decline).
/// </summary>
public class MutationCrossModuleTests
{
    private const string LibSource = """
        module Probe.MutationLib

        error TransferError {
          Empty
          Late
        }
        """;

    private const string AppSource = """
        module Probe.MutationApp

        import Probe.MutationLib

        pure Take(amount: Decimal): Decimal
          rejects TransferError.Empty
          verify "take" {
            (5.0) == 5.0
            (0.0) rejects TransferError.Empty
          }
        {
          if (amount <= 0.0) {
            reject TransferError.Empty;
          }
          return amount;
        }
        """;

    private static (ModuleDecl App, ModuleDecl Lib) ParseAnalysisClean()
    {
        var app = TrulicParser.Parse(AppSource);
        var lib = TrulicParser.Parse(LibSource);
        var result = SemanticAnalyzer.Analyze([app, lib]);
        var errors = result.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0,
            "Cross-module mutation fixture must be analysis-clean; got:\n" + string.Join("\n", errors));
        return (app, lib);
    }

    [Fact]
    public void RejectionSwap_ResolvesTheErrorDomain_FromAnImportedModule()
    {
        var (app, lib) = ParseAnalysisClean();

        var variants = MutationVariantGenerator.Generate(app, [app, lib]);

        // Exactly the relational swap on the guard, the guard's deletion, and
        // ONE rejection-kind swap (Empty → Late, both zero-payload) resolved
        // through the imported error declaration.
        Assert.Equal(3, variants.Count);
        Assert.Single(variants, v => v.Op == MutationOp.GuardDeletion);
        var rejection = Assert.Single(variants, v => v.Op == MutationOp.RejectionKindSwap);
        Assert.Equal("Probe.MutationApp.Take", rejection.TargetFqn);
        Assert.Equal("TransferError.Empty", rejection.Original);
        Assert.Equal("TransferError.Late", rejection.Replacement);
        Assert.Single(variants, v => v.Op == MutationOp.RelationalSwap);
    }

    [Fact]
    public void RejectionSwap_DeclinesWithoutTheImportClosure()
    {
        // The same module WITHOUT its import closure cannot positively
        // resolve TransferError, so the rejection swap declines — only the
        // relational swap and the guard deletion remain. The overload pair is
        // the differential.
        var (app, _) = ParseAnalysisClean();

        var variants = MutationVariantGenerator.Generate(app);

        Assert.Equal(
            [MutationOp.RelationalSwap, MutationOp.GuardDeletion],
            variants.Select(v => v.Op).Order().ToArray());
    }

}
