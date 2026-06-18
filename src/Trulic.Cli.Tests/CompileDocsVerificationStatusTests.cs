using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// End-to-end coverage for <c>compile docs</c> verification-status annotation
/// (#407): a refused proof is warning-level (exit 0), so without status threading
/// it renders in living docs identically to a verified claim. Annotation is
/// default-on — <c>compile docs</c> runs verification and annotates each claim's
/// outcome in both the Markdown and JSON artifacts so a refused/unverified claim
/// is never presented as established behavior; <c>--no-verification-status</c>
/// opts out to AST-only docs.
/// </summary>
[Collection("CliConsole")]
public sealed class CompileDocsVerificationStatusTests
{
    // `/ 2.0` over Decimal is not statically exact, so the proof is refused
    // (TRULIC3006) while the verify row passes.
    private const string RefusedProofModule = """
        module Test.Docs.Refused

        pure Half(n: Decimal): Decimal
          verify "concrete case" {
            (10.0) == 5.00
          }
          proof "halving is exact" forall (n) {
            (n) == n / 2.0
          }
        {
          return n / 2.0 rounded HalfUp to 2;
        }
        """;

    private static (string input, string output) Workspace()
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-docs-" + Guid.NewGuid().ToString("N"));
        var input = Path.Combine(root, "src");
        var output = Path.Combine(root, "out");
        Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "Module.trulic"), RefusedProofModule);
        return (input, output);
    }

    [Fact]
    public void ByDefault_RefusedProof_IsMarkedRefused_InMarkdownAndJson()
    {
        // Default-on (#407): verification runs and the refused proof is annotated
        // in both artifacts without any extra flag.
        var (input, output) = Workspace();
        var (exit, _) = CliCommandHarness.Run<CompileDocsCommand>(
            "docs", "--input", input, "--output", output, "--format", "all", "--deterministic");
        Assert.Equal(0, exit);

        var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Refused.md"));
        Assert.Contains("_[refused]_", md);

        var json = File.ReadAllText(Path.Combine(output, "docs.json"));
        using var doc = JsonDocument.Parse(json);
        var proof = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("proofs")[0];
        Assert.Equal("refused", proof.GetProperty("status").GetString());
    }

    [Fact]
    public void WithNoVerificationStatus_OmitsStatus_InMarkdownAndJson()
    {
        // The opt-out generates AST-only docs: no Z3 run, no status badge/field.
        var (input, output) = Workspace();
        var (exit, _) = CliCommandHarness.Run<CompileDocsCommand>(
            "docs", "--input", input, "--output", output, "--format", "all",
            "--deterministic", "--no-verification-status");
        Assert.Equal(0, exit);

        var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Refused.md"));
        Assert.DoesNotContain("_[refused]_", md);

        var json = File.ReadAllText(Path.Combine(output, "docs.json"));
        using var doc = JsonDocument.Parse(json);
        var proof = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("proofs")[0];
        Assert.False(proof.TryGetProperty("status", out _));
    }
}
