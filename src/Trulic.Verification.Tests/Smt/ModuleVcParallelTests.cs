using System;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Parallel module-VC discharge (#1014) writes into pre-ordered slots:
/// degree 4 matches degree 1 on results and diagnostics, including
/// encoder-failure diagnostics.
/// </summary>
public sealed class ModuleVcParallelTests
{
    private const string Source = """
        module Test.ParallelVc

        type PositiveInt: Integer check value > 0 rejects InvalidValue("must be positive")

        error E {
          Bad
        }

        pure SafeGuard(n: Integer): Integer
          rejects E
          check n >= 0 rejects E.Bad
          verify "guard" {
            (1) == 1
            (0) == 0
            (-1) rejects E.Bad
          }
        {
          return n;
        }

        pure Sign(n: Integer): Integer
          verify "sign" {
            (1) == 1
            (-1) == -1
            (0) == 0
          }
        {
          return match n {
            _ when n > 0 => 1,
            _ when n < 0 => -1,
            _ => 0,
          };
        }
        """;

    [Fact]
    public void Discharge_DegreeFour_MatchesSequential_OrderAndDiagnostics()
    {
        var module = Parse(Source);
        var subjects = ModuleVcGenerator.CollectSubjects([module], ["t.trulic"]);
        Assert.True(subjects.Count >= 2, "fixture must yield several VCs so slot order is load-bearing.");

        var sequential = ModuleVcGenerator.Discharge(subjects, maxParallelSmt: 1);
        var parallel = ModuleVcGenerator.Discharge(subjects, maxParallelSmt: 4);

        Assert.Equal(Render(sequential), Render(parallel));
        Assert.Equal(RenderDiagnostics(sequential), RenderDiagnostics(parallel));
    }

    [Fact]
    public void Run_RejectsNonPositiveBound()
    {
        var module = Parse(Source);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ModuleVcGenerator.Run([module], ["t.trulic"], maxParallelSmt: 0));
    }

    private static ModuleDecl Parse(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var analysis = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module!]);
        Assert.DoesNotContain(analysis.Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        return module!;
    }

    private static System.Collections.Generic.List<string> Render(ModuleVcGenerator.Output output) =>
        output.Results.Select(r =>
            $"{r.EntryName}|{r.TargetFunction}|{r.Claim}|{r.State}|{r.Reason}|{r.Line}|{r.Column}|{r.Message}").ToList();

    private static System.Collections.Generic.List<string> RenderDiagnostics(ModuleVcGenerator.Output output) =>
        output.Diagnostics.Select(d => $"{d.Code}|{d.Severity}|{d.Location.Line}|{d.Message}").ToList();
}
