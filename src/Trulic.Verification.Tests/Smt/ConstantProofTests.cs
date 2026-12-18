using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>A proof reads a module constant as the value the build computes (#1674): a threshold in an imported module
/// proves as a local one does, and an edit to the limit it derives from reaches a warm run. The computation belongs to
/// no row, so what a row reaches does not depend on which row reads the constant first.</summary>
public sealed class ConstantProofTests
{
    private static string Limits(int baseLimit) => $$"""
        module Demo.Limits

        const BaseLimit: Integer = {{baseLimit}}

        const ApprovalLimit: Integer = Doubled(BaseLimit)

        pure Doubled(n: Integer): Integer
        {
          return n * 2

          verify "doubles" {
            (3) == 6
          }
        }
        """;

    private const string Policy = """
        module Demo.Policy

        import Demo.Limits as L { ApprovalLimit }

        pure NeedsApproval(total: Integer): Boolean
        {
          return total > L.ApprovalLimit

          verify "the limit" {
            (19) == false
            (20) == false
            (21) == true
          }
        }

        pure Escalates(total: Integer): Boolean
        {
          return total > ApprovalLimit

          verify "far from the limit" {
            (10) == false
            (30) == true
          }
          verify "above the limit escalates" forall (total) where total > 20 {
            (total) == true
          }
        }
        """;

    private static IReadOnlyList<(string Entry, VerificationState State, string? Check)> Run(string directory, string cache, int baseLimit)
    {
        File.WriteAllText(Path.Combine(directory, "Limits.trulic"), Limits(baseLimit));
        File.WriteAllText(Path.Combine(directory, "Policy.trulic"), Policy);
        var run = VerifyRunner.RunFiles(
            [Path.Combine(directory, "Limits.trulic"), Path.Combine(directory, "Policy.trulic")], cacheRoot: cache);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return [.. run.Results
            .Where(r => r.TargetFunction.StartsWith("Demo.Policy.", StringComparison.Ordinal))
            .OrderBy(r => r.Line).ThenBy(r => r.EntryName, StringComparer.Ordinal)
            .Select(r => (r.EntryName, r.State, r.State == VerificationState.Failed ? r.CrossCheck?.Detail : null))];
    }

    [Fact]
    public void An_imported_threshold_proves_and_an_edit_to_its_source_reaches_a_warm_run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "trulic-const-" + Guid.NewGuid().ToString("N"));
        var cache = Path.Combine(directory, ".cache");
        Directory.CreateDirectory(directory);
        try
        {
            var cold = Run(directory, cache, baseLimit: 10);
            var warm = Run(directory, cache, baseLimit: 10);
            var edited = Run(directory, cache, baseLimit: 11);

            const string Rows = "NeedsApproval_the_limit_Case";
            const string Far = "Escalates_far_from_the_limit_Case";
            const string Claim = "forall_Escalates_above_the_limit_escalates";
            Assert.Equal(
                [
                    (Rows + "1", VerificationState.Verified, null), (Rows + "2", VerificationState.Verified, null),
                    (Rows + "3", VerificationState.Verified, null), (Far + "1", VerificationState.Verified, null),
                    (Far + "2", VerificationState.Verified, null), (Claim, VerificationState.Verified, (string?)null),
                ],
                cold);
            Assert.Equal(cold, warm);
            Assert.Equal(
                [
                    (Rows + "1", VerificationState.Verified, null), (Rows + "2", VerificationState.Verified, null),
                    (Rows + "3", VerificationState.Failed, null), (Far + "1", VerificationState.Verified, null),
                    (Far + "2", VerificationState.Verified, null),
                    (Claim, VerificationState.Failed, (string?)"Z3's counterexample fails when run: total = 21"),
                ],
                edited);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("(21) == true", "(20) == false")]
    [InlineData("(20) == false", "(21) == true")]
    public void A_helper_branch_that_only_a_constant_reaches_is_reached_by_no_row(string first, string second)
    {
        var directory = Path.Combine(Path.GetTempPath(), "trulic-const-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "Trace.trulic");
            File.WriteAllText(file, $$"""
                module Demo.Trace

                const ApprovalLimit: Integer = Doubled(10)

                pure Doubled(n: Integer): Integer
                {
                  if (n > 5) {
                    return n * 2
                  }
                  return n + n

                  verify "doubles" {
                    (2) == 4
                  }
                }

                pure NeedsApproval(total: Integer): Boolean
                {
                  return total > ApprovalLimit

                  verify "the limit" {
                    {{first}}
                    {{second}}
                  }
                }
                """);

            var run = VerifyRunner.RunFiles([file]);

            Assert.Equal(
                ["TRULIC3005 7:14"],
                run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column}"));
            Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
