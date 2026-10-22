using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// End-to-end coverage for the verification status <c>trulic compile</c>
/// renders into its docs (#407): a refused proof is warning-level (exit 0), so
/// without status threading it would render identically to a verified claim.
/// The build runs every claim and annotates each outcome in both the Markdown
/// and JSON artifacts, so a refused, unverified or skipped claim is never
/// presented as established behavior.
/// </summary>
[Collection("CliConsole")]
public sealed class DocsVerificationStatusTests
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

    private const string VacuousProofModule = """
        module Test.Docs.Vacuous

        pure Identity(n: Integer): Integer
          verify "identity" { (1) == 1 }
          proof "contradictory domain" forall (n) where n > 0 && n < 0 {
            (n) == n
          }
        {
          return n;
        }
        """;

    private static (string input, string output) Workspace()
    {
        var input = Path.Combine(Path.GetTempPath(), "trulic-docs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(input);
        // The JSON artifact is opt-in; these tests read it.
        File.WriteAllText(
            Path.Combine(input, "trulic.json"), """{ "docs": { "formats": ["markdown", "json"] } }""");
        File.WriteAllText(Path.Combine(input, "Module.trulic"), RefusedProofModule);
        return (input, Path.Combine(input, "docs", "generated"));
    }

    private static (int ExitCode, string Output) Compile(string input) =>
        CliCommandHarness.RunIn<CompileCommand>(input, "compile");

    [Fact]
    public void ByDefault_RefusedProof_IsMarkedRefused_InMarkdownAndJson()
    {
        // The build runs every claim, and the refused proof is annotated in
        // both artifacts.
        var (input, output) = Workspace();
        var (exit, _) = Compile(input);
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
    public void OptedInVacuousProof_RendersEvidence_InMarkdownAndJson()
    {
        var (input, output) = Workspace();
        File.WriteAllText(Path.Combine(input, "Module.trulic"), VacuousProofModule);
        File.WriteAllText(Path.Combine(input, "trulic.json"),
            """{ "verify": { "collectProofEvidence": true }, "docs": { "formats": ["markdown", "json"] } }""");

        var (exit, _) = Compile(input);
        Assert.Equal(0, exit);

        var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Vacuous.md"));
        Assert.Contains("Assumption evidence:", md);
        Assert.Contains("vacuously verified", md);

        var json = File.ReadAllText(Path.Combine(output, "docs.json"));
        using var doc = JsonDocument.Parse(json);
        var proof = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("proofs")[0];
        Assert.Contains("vacuously verified", proof.GetProperty("assumptionEvidence").GetString());
        Assert.NotEmpty(Directory.GetFiles(
            Path.Combine(input, ".trulic", "proof-cache"), "*.json"));

        var (cachedExit, _) = Compile(input);
        Assert.Equal(0, cachedExit);
        Assert.Equal(md, File.ReadAllText(Path.Combine(output, "Test.Docs.Vacuous.md")));
        Assert.Equal(json, File.ReadAllText(Path.Combine(output, "docs.json")));

        File.WriteAllText(Path.Combine(input, "trulic.json"),
            """{ "verify": { "collectProofEvidence": false }, "docs": { "formats": ["markdown", "json"] } }""");
        var (defaultExit, _) = Compile(input);
        Assert.Equal(0, defaultExit);
        Assert.DoesNotContain("Assumption evidence:",
            File.ReadAllText(Path.Combine(output, "Test.Docs.Vacuous.md")));
        using var defaultDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "docs.json")));
        var defaultProof = defaultDoc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("proofs")[0];
        Assert.False(defaultProof.TryGetProperty("assumptionEvidence", out _));
    }

    [Fact]
    public void WithoutClaims_OmitsStatus_InMarkdownAndJson()
    {
        // The test seam renders the docs without running a claim: no Z3 run,
        // no status badge or field, and the verdict says so.
        var (input, output) = Workspace();
        int exit;
        string text;
        using (CompileCommand.WithoutClaims())
            (exit, text) = Compile(input);
        Assert.Equal(0, exit);
        Assert.Contains("Build passed (claims not run).", text, StringComparison.Ordinal);

        var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Refused.md"));
        Assert.DoesNotContain("_[refused]_", md);

        var json = File.ReadAllText(Path.Combine(output, "docs.json"));
        using var doc = JsonDocument.Parse(json);
        var proof = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("proofs")[0];
        Assert.False(proof.TryGetProperty("status", out _));
    }

    // Q48: the example row fails, so the proof over the same function is not
    // run; it renders as skipped, not as refused or failed.
    private const string FailedRowModule = """
        module Test.Docs.Skipped

        pure Double(n: Integer): Integer
          verify "wrong expectation" {
            (3) == 7
          }
          proof "doubling is even" forall (n) where n >= 0 && n <= 1000 {
            (n) == n + n
          }
        {
          return n * 2;
        }
        """;

    [Fact]
    public void AFailedRow_SkipsTheProof_AndTheDocsSaySo()
    {
        var (input, output) = Workspace();
        File.WriteAllText(Path.Combine(input, "Module.trulic"), FailedRowModule);

        var (exit, text) = Compile(input);

        Assert.Equal(1, exit);
        var lines = text.Split('\n');
        Assert.Single(lines, l => l.StartsWith("  FAIL Module.trulic(", StringComparison.Ordinal));
        var skip = Assert.Single(lines, l => l.StartsWith("  SKIP Module.trulic(", StringComparison.Ordinal));
        Assert.EndsWith(" (rows failed)", skip, StringComparison.Ordinal);
        Assert.Contains("│ Skipped  │", text, StringComparison.Ordinal);

        var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Skipped.md"));
        Assert.Contains("_[failed]_", md, StringComparison.Ordinal);
        Assert.Contains("_[skipped: rows failed]_", md, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "docs.json")));
        var proof = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("proofs")[0];
        Assert.Equal("skipped", proof.GetProperty("status").GetString());
    }

    [Fact]
    public void APassingRow_RunsTheProof()
    {
        // The silence twin: the same proof under a passing row is discharged.
        var (input, output) = Workspace();
        File.WriteAllText(
            Path.Combine(input, "Module.trulic"),
            FailedRowModule.Replace("(3) == 7", "(3) == 6", StringComparison.Ordinal));

        var (exit, text) = Compile(input);

        Assert.Equal(0, exit);
        Assert.DoesNotContain("SKIP", text, StringComparison.Ordinal);
        var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Skipped.md"));
        Assert.DoesNotContain("skipped", md, StringComparison.Ordinal);
        Assert.Contains("_[verified]_", md, StringComparison.Ordinal);
    }
}
