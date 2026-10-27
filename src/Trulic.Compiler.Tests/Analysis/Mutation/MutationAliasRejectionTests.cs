using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis.Mutation;

/// <summary>
/// An alias's own rejections are a rejection kind set like an error's
/// (#751, ADR-0041). A <c>reject</c> statement that names one of them, bare
/// or qualified, gets a kind-swap mutant to each other inline rejection of
/// the same alias, and never to a kind of another owner.
/// </summary>
public class MutationAliasRejectionTests
{
    private const string Source = """
        module Probe.MutationAlias

        error MathError {
          Overflow
        }

        type WireId: Integer
          check value >= 0 rejects Negative("a wire id is not negative")
          check value <= 1000 rejects TooLarge("a wire id is at most 1000")

        pure Qualified(i: Integer): Integer
          rejects WireId.Negative | WireId.TooLarge
          verify "qualified" {
            (1) == 1
            (-1) rejects WireId.Negative
          }
        {
          if (i < 0) {
            reject WireId.Negative;
          }
          return i;
        }

        pure Bare(i: Integer): Integer
          rejects WireId.Negative | WireId.TooLarge
          verify "bare" {
            (1) == 1
            (2000) rejects WireId.TooLarge
          }
        {
          if (i > 1000) {
            reject TooLarge;
          }
          return i;
        }
        """;

    private static ModuleDecl ParseAnalysisClean()
    {
        var module = TrulicParser.Parse(Source);
        var result = SemanticAnalyzer.Analyze([module]);
        var errors = result.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0,
            "Alias mutation fixture must be analysis-clean; got:\n" + string.Join("\n", errors));
        return module;
    }

    [Fact]
    public void QualifiedReject_SwapsToTheAliasesOtherRejection()
    {
        var module = ParseAnalysisClean();

        var swaps = MutationVariantGenerator.Generate(module)
            .Where(v => v.Op == MutationOp.RejectionKindSwap
                && v.TargetFqn == "Probe.MutationAlias.Qualified")
            .ToList();

        var swap = Assert.Single(swaps);
        Assert.Equal("WireId.Negative", swap.Original);
        Assert.Equal("WireId.TooLarge", swap.Replacement);
    }

    [Fact]
    public void BareReject_SwapsToTheAliasesOtherRejection()
    {
        var module = ParseAnalysisClean();

        var swaps = MutationVariantGenerator.Generate(module)
            .Where(v => v.Op == MutationOp.RejectionKindSwap
                && v.TargetFqn == "Probe.MutationAlias.Bare")
            .ToList();

        var swap = Assert.Single(swaps);
        Assert.Equal("TooLarge", swap.Original);
        Assert.Equal("Negative", swap.Replacement);
    }

    [Fact]
    public void ErrorReject_NeverSwapsToAnAliasRejection()
    {
        // Control: the error's only kind has no sibling, and an alias's
        // rejections are not candidates for it.
        var module = TrulicParser.Parse("""
            module Probe.MutationAliasControl

            error MathError {
              Overflow
            }

            type WireId: Integer
              check value >= 0 rejects Negative("a wire id is not negative")
              check value <= 1000 rejects TooLarge("a wire id is at most 1000")

            pure Cap(i: Integer): Integer
              rejects MathError.Overflow
              verify "cap" {
                (1) == 1
                (2000) rejects MathError.Overflow
              }
            {
              if (i > 1000) {
                reject MathError.Overflow;
              }
              return i;
            }
            """);

        var variants = MutationVariantGenerator.Generate(module);

        Assert.DoesNotContain(variants, v => v.Op == MutationOp.RejectionKindSwap);
    }
}
