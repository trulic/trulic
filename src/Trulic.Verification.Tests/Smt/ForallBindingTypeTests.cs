using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>A written <c>forall</c> binding type shadows a same-named parameter (#1309).</summary>
public class ForallBindingTypeTests : IDisposable
{
    [Fact]
    public void AWiderWrittenType_DoesNotKeepTheParametersAliasChecks()
    {
        var run = Run("""
            module Test.BindingWidens

            union PositiveError {
              NotPositive
            }

            type Positive: Integer
              check value > 0 rejects PositiveError.NotPositive
              verify "boundary" {
                (0) rejects PositiveError.NotPositive
              }

            pure Pick(q: Positive, x: Integer): Integer
              verify "concrete" {
                (1, 5) == 5
              }
              verify "pick is positive" forall (q: Integer) {
                (1, q) > 0
              }
            {
              return x;
            }
            """);

        var result = Single(run, "pick_is_positive");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Contains("q = 0", result.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public void ANarrowerWrittenAlias_KeepsItsChecks()
    {
        var run = Run("""
            module Test.BindingNarrows

            union PositiveError {
              NotPositive
            }

            type Positive: Integer
              check value > 0 rejects PositiveError.NotPositive
              verify "boundary" {
                (0) rejects PositiveError.NotPositive
              }

            pure Echo(q: Integer): Integer
              verify "concrete" {
                (1) == 1
              }
              verify "positive stays positive" forall (q: Positive) {
                (q) > 0
              }
            {
              return q;
            }
            """);

        Assert.Equal(VerificationState.Verified, Single(run, "positive_stays_positive").State);
    }

    /// <summary>
    /// The silence half. A binding that AGREES with its parameter is the
    /// ordinary spelling, and it must keep discharging. Without this row a fix
    /// that ignored every written binding type would look correct.
    /// </summary>
    [Fact]
    public void ABindingThatAgreesWithItsParameter_StillDischarges()
    {
        var run = Run("""
            module Test.BindingAgrees

            pure Span(a: Date, b: Date): Integer
              verify "one day apart" {
                ("2026-01-01", "2026-01-02") == 1
              }
              verify "an ordered pair never counts backwards" forall (a: Date, b: Date) where a <= b {
                (a, b) >= 0
              }
            {
              return a.daysUntil(b);
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "an_ordered_pair_never_counts_backwards").State);
    }

    private readonly List<string> _dirs = new();

    private VerifyRun Run(string source)
    {
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        var dir = Path.Combine(Path.GetTempPath(), "trulic-binding-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        File.WriteAllText(Path.Combine(dir, "module.trulic"), source);
        return VerifyRunner.Run(dir);
    }

    private static VerificationResult Single(VerifyRun run, string entryFragment)
    {
        var matches = run.Results
            .Where(r => r.EntryName.Contains(entryFragment, StringComparison.Ordinal))
            .ToList();
        Assert.True(matches.Count == 1,
            $"expected one result whose name carries '{entryFragment}':\n"
            + string.Join("\n", run.Results.Select(r => $"  {r.EntryName} = {r.State} ({r.Message})")));
        return matches[0];
    }

    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        GC.SuppressFinalize(this);
    }
}
