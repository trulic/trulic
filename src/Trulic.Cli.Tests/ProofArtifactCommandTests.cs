using System.Text.Json.Nodes;
using Json.Schema;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class ProofArtifactCommandTests : IDisposable
{
    private readonly string _workspace = Path.Combine(
        Path.GetTempPath(), "trulic-proof-artifacts-" + Guid.NewGuid().ToString("N"));

    private const string ThreeProofs = """
        module Test.ProofArtifacts

        pure IntegerIdentity(n: Integer): Integer
          verify "integer" { (3) == 3 }
          proof "integer identity" forall (n) where n >= -1000 && n <= 1000 {
            (n) == n
          }
        {
          return n;
        }

        pure DecimalIdentity(n: Decimal): Decimal
          verify "decimal" { (3.25) == 3.25 }
          proof "decimal identity" forall (n) {
            (n) == n
          }
        {
          return n;
        }

        pure MultirowIdentity(n: Integer): Integer
          verify "multirow" { (4) == 4 }
          proof "two goals" forall (n) where n >= -1000 && n <= 1000 {
            (n) == n
            (n + 1) == n + 1
          }
        {
          return n;
        }
        """;

    public ProofArtifactCommandTests() => Directory.CreateDirectory(_workspace);

    public void Dispose()
    {
        try { Directory.Delete(_workspace, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ProofArtifacts_WritesCheckedIntegerDecimalAndMultirowArtifacts()
    {
        WriteSource(ThreeProofs);
        var outputDirectory = Path.Combine(_workspace, "artifacts");

        var (exit, output) = CliCommandHarness.Run<CompileVerifyCommand>(
            "verify", "--input", _workspace, "--no-cache", "--proof-artifacts", outputDirectory);

        Assert.Equal(0, exit);
        Assert.Contains("Checked proof artifacts written", output, StringComparison.Ordinal);
        var directories = Directory.GetDirectories(outputDirectory);
        Assert.Equal(3, directories.Length);

        var expectedFunctions = new[] { "DecimalIdentity", "IntegerIdentity", "MultirowIdentity" };
        var actualFunctions = new List<string>();
        var schema = JsonSchema.FromText(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "spec", "proof-check-result.schema.json")));
        foreach (var directory in directories)
        {
            var queryPath = Path.Combine(directory, "query.smt2");
            var proofPath = Path.Combine(directory, "proof.smt2");
            var resultPath = Path.Combine(directory, "check-result.json");
            Assert.True(File.Exists(queryPath));
            Assert.True(new FileInfo(queryPath).Length > 0);
            Assert.True(File.Exists(proofPath));
            Assert.True(new FileInfo(proofPath).Length > 0);

            var result = JsonNode.Parse(File.ReadAllText(resultPath))!.AsObject();
            var evaluation = schema.Evaluate(result, new EvaluationOptions { OutputFormat = OutputFormat.List });
            Assert.True(evaluation.IsValid, evaluation.ToString());
            Assert.Equal("0.1", result["schemaVersion"]!.GetValue<string>());
            Assert.Equal("Checked", result["status"]!.GetValue<string>());
            Assert.Equal("Test.ProofArtifacts", result["module"]!.GetValue<string>());
            Assert.Equal("query.smt2", result["queryFile"]!.GetValue<string>());
            Assert.Equal("proof.smt2", result["proofLogFile"]!.GetValue<string>());
            Assert.Equal(new FileInfo(proofPath).Length, result["proofLogBytes"]!.GetValue<long>());
            actualFunctions.Add(result["function"]!.GetValue<string>());
        }

        Assert.Equal(expectedFunctions, actualFunctions.OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public void ProofArtifacts_BypassesAWarmProofCache()
    {
        WriteSource(ThreeProofs);
        var first = CliCommandHarness.Run<CompileVerifyCommand>("verify", "--input", _workspace);
        Assert.Equal(0, first.ExitCode);
        Assert.Single(Directory.GetFiles(
            Path.Combine(_workspace, ".trulic", "proof-cache"), "*.json"));

        var outputDirectory = Path.Combine(_workspace, "artifacts");
        var second = CliCommandHarness.Run<CompileVerifyCommand>(
            "verify", "--input", _workspace, "--proof-artifacts", outputDirectory);

        Assert.Equal(0, second.ExitCode);
        Assert.Equal(3, Directory.GetDirectories(outputDirectory).Length);
    }

    [Fact]
    public void ProofArtifacts_FailsSeparatelyWhenNoVerifiedProofQueryExists()
    {
        WriteSource("""
            module Test.NoProof
            pure Identity(n: Integer): Integer
              verify "identity" { (1) == 1 }
            { return n; }
            """);
        var outputDirectory = Path.Combine(_workspace, "artifacts");

        var (exit, output) = CliCommandHarness.Run<CompileVerifyCommand>(
            "verify", "--input", _workspace, "--proof-artifacts", outputDirectory);

        Assert.Equal(1, exit);
        Assert.Contains("Proof artifact failed: verification run (GenerationRejected).", output, StringComparison.Ordinal);
        Assert.Contains("Verification passed, but the requested proof artifact operation failed.", output, StringComparison.Ordinal);
        Assert.Contains("Verified", output, StringComparison.Ordinal);
        Assert.Empty(Directory.GetDirectories(outputDirectory));
    }

    private void WriteSource(string source) =>
        File.WriteAllText(Path.Combine(_workspace, "Module.trulic"), source);
}
