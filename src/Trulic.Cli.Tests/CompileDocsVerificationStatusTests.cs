using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// End-to-end coverage for <c>compile docs</c> verification-status annotation
/// (#407): a refused forall claim is warning-level (exit 0), so without status
/// threading it renders in living docs identically to a verified claim. Annotation is
/// default-on — <c>compile docs</c> runs verification and annotates each claim's
/// outcome in both the Markdown and JSON artifacts so a refused/unverified claim
/// is never presented as established behavior; <c>--no-verification-status</c>
/// opts out to AST-only docs.
/// </summary>
[Collection("CliConsole")]
public sealed class CompileDocsVerificationStatusTests
{
    // `rounded` over Decimal is outside Z3's exact fragment, so Z3 refuses
    // the claim (TRULIC3006); the raw `String` binding has no generator, so
    // the sampler refuses it too (TRULIC3008), while the verify row passes.
    private const string RefusedForallModule = """
        module Test.Docs.Refused

        pure Half(n: Decimal, note: String): Decimal
          verify "concrete case" {
            (10.0, "a") == 5.00
          }
          verify "halving rounds" forall (n, note) {
            (n, note) == n / 2.0 rounded HalfUp to 2
          }
        {
          return n / 2.0 rounded HalfUp to 2;
        }
        """;

    // `/ 2.0` over Decimal is outside Z3's exact fragment, so Z3 refuses the
    // claim and the sampler answers it: the badge is `sampled(N)`.
    private const string SampledForallModule = """
        module Test.Docs.Sampled

        pure Half(n: Decimal): Decimal
          verify "concrete case" {
            (10.0) == 5.0
          }
          verify "halves" forall (n) {
            (n) == n / 2.0
          }
        {
          return n / 2.0;
        }
        """;

    private const string VacuousForallModule = """
        module Test.Docs.Vacuous

        pure Identity(n: Integer): Integer
          verify "identity" { (1) == 1 }
          verify "contradictory domain" forall (n) where n > 0 && n < 0 {
            (n) == n
          }
        {
          return n;
        }
        """;

    private static (string input, string output) Workspace()
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-docs-" + Guid.NewGuid().ToString("N"));
        var input = Path.Combine(root, "src");
        var output = Path.Combine(root, "out");
        Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "Module.trulic"), RefusedForallModule);
        return (input, output);
    }

    [Fact]
    public void ByDefault_RefusedForall_IsMarkedRefused_InMarkdownAndJson()
    {
        // Default-on (#407): verification runs and the refused claim is annotated
        // in both artifacts without any extra flag.
        var (input, output) = Workspace();
        var (exit, _) = CliCommandHarness.Run<CompileDocsCommand>(
            "docs", "--input", input, "--output", output, "--format", "all", "--deterministic");
        Assert.Equal(0, exit);

        var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Refused.md"));
        Assert.Contains("_[refused]_", md);

        var json = File.ReadAllText(Path.Combine(output, "docs.json"));
        using var doc = JsonDocument.Parse(json);
        var claim = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("forallClaims")[0];
        Assert.Equal("refused", claim.GetProperty("status").GetString());
        Assert.False(Directory.Exists(Path.Combine(input, ".trulic", "proof-cache")));
    }

    [Fact]
    public void ByDefault_SampledForall_IsMarkedSampled_InMarkdownAndJson()
    {
        var (input, output) = Workspace();
        File.WriteAllText(Path.Combine(input, "Module.trulic"), SampledForallModule);

        var (exit, _) = CliCommandHarness.Run<CompileDocsCommand>(
            "docs", "--input", input, "--output", output, "--format", "all", "--deterministic");
        Assert.Equal(0, exit);

        var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Sampled.md"));
        Assert.Matches(@"_\[sampled\(\d+\)\]_", md);
        Assert.DoesNotContain("_[proven]_", md);

        var json = File.ReadAllText(Path.Combine(output, "docs.json"));
        using var doc = JsonDocument.Parse(json);
        var claim = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("forallClaims")[0];
        Assert.Equal("sampled", claim.GetProperty("status").GetString());
        Assert.True(claim.GetProperty("sampleCount").GetInt32() > 0);
    }

    [Fact]
    public void OptedInVacuousForall_RendersEvidence_InMarkdownAndJson()
    {
        var (input, output) = Workspace();
        File.WriteAllText(Path.Combine(input, "Module.trulic"), VacuousForallModule);
        File.WriteAllText(Path.Combine(input, "trulic.json"),
            """{ "verify": { "collectProofEvidence": true } }""");

        var (exit, _) = CliCommandHarness.Run<CompileDocsCommand>(
            "docs", "--input", input, "--output", output, "--format", "all", "--deterministic");
        Assert.Equal(0, exit);

        var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Vacuous.md"));
        Assert.Contains("Assumption evidence:", md);
        Assert.Contains("vacuously verified", md);

        var json = File.ReadAllText(Path.Combine(output, "docs.json"));
        using var doc = JsonDocument.Parse(json);
        var claim = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("forallClaims")[0];
        Assert.Contains("vacuously verified", claim.GetProperty("assumptionEvidence").GetString());
        Assert.NotEmpty(Directory.GetFiles(
            Path.Combine(input, ".trulic", "proof-cache"), "*.json"));

        var (cachedExit, _) = CliCommandHarness.Run<CompileDocsCommand>(
            "docs", "--input", input, "--output", output, "--format", "all", "--deterministic");
        Assert.Equal(0, cachedExit);
        Assert.Equal(md, File.ReadAllText(Path.Combine(output, "Test.Docs.Vacuous.md")));
        Assert.Equal(json, File.ReadAllText(Path.Combine(output, "docs.json")));

        File.WriteAllText(Path.Combine(input, "trulic.json"),
            """{ "verify": { "collectProofEvidence": false } }""");
        var (defaultExit, _) = CliCommandHarness.Run<CompileDocsCommand>(
            "docs", "--input", input, "--output", output, "--format", "all", "--deterministic");
        Assert.Equal(0, defaultExit);
        Assert.DoesNotContain("Assumption evidence:",
            File.ReadAllText(Path.Combine(output, "Test.Docs.Vacuous.md")));
        using var defaultDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "docs.json")));
        var defaultClaim = defaultDoc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("forallClaims")[0];
        Assert.False(defaultClaim.TryGetProperty("assumptionEvidence", out _));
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
        var claim = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("forallClaims")[0];
        Assert.False(claim.TryGetProperty("status", out _));
    }
}
