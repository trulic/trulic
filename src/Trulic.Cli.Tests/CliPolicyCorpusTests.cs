using System;
using System.IO;
using System.Linq;
using Trulic.Verification;
using Xunit;
using ReportKind = Trulic.Cli.CliPolicy.ReportKind;

namespace Trulic.Cli.Tests;

public class CliPolicyCorpusTests
{
    private static string[] DogfoodFiles()
    {
        var files = Directory.GetFiles(
            Path.Combine(AppContext.BaseDirectory, "dogfood"), "*.trulic", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        return files;
    }

    [Fact]
    public void PolicyModule_Verifies_Every_Assertion()
    {
        var run = VerifyRunner.RunFiles(DogfoodFiles());

        var errors = run.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0,
            $"policy module produced {errors.Count} error diagnostic(s):\n  " + string.Join("\n  ", errors));

        Assert.NotEmpty(run.Results);
        var notVerified = run.Results
            .Where(r => r.State != VerificationState.Verified)
            .Select(r => $"{r.EntryName} [{r.State}] {r.Message}")
            .ToList();
        Assert.True(notVerified.Count == 0,
            $"policy module produced {notVerified.Count} non-verified result(s):\n  " + string.Join("\n  ", notVerified));
    }

    [Fact]
    public void ReportKindOf_MapsEveryKindName_AndNothingElse()
    {
        var kinds = new[] { "junit", "trx", "cobertura", "proofs", "diagnostics" }
            .ToDictionary(name => name, Trulic.Cli.CliPolicy.CliPolicyFunctions.ReportKindOf);

        Assert.Equal(ReportKind.Junit, kinds["junit"]);
        Assert.Equal(ReportKind.Trx, kinds["trx"]);
        Assert.Equal(ReportKind.Cobertura, kinds["cobertura"]);
        Assert.Equal(ReportKind.Proofs, kinds["proofs"]);
        Assert.Equal(ReportKind.Diagnostics, kinds["diagnostics"]);
        // Five names, five kinds, and Unknown for the rest: the union bounds
        // the population, so a sixth kind fails here until it gets a name.
        Assert.Equal(6, typeof(ReportKind.Variants).GetNestedTypes().Length);
        Assert.Equal(ReportKind.Unknown, Trulic.Cli.CliPolicy.CliPolicyFunctions.ReportKindOf("JUnit"));
        Assert.Equal(ReportKind.Unknown, Trulic.Cli.CliPolicy.CliPolicyFunctions.ReportKindOf(""));
    }
}
