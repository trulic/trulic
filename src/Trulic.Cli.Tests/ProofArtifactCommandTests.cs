using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Trulic.Cli.Commands;
using Trulic.Cli.ProofChecking;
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
          verify "integer identity" forall (n) where n >= -1000 && n <= 1000 {
            (n) == n
          }
        {
          return n;
        }

        pure DecimalIdentity(n: Decimal): Decimal
          verify "decimal" { (3.25) == 3.25 }
          verify "decimal identity" forall (n) {
            (n) == n
          }
        {
          return n;
        }

        pure MultirowIdentity(n: Integer): Integer
          verify "multirow" { (4) == 4 }
          verify "two goals" forall (n) where n >= -1000 && n <= 1000 {
            (n) == n
            (n + 1) == n + 1
          }
        {
          return n;
        }
        """;

    public ProofArtifactCommandTests() => CliCommandHarness.MakeRoot(_workspace);

    public void Dispose()
    {
        try { Directory.Delete(_workspace, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProofArtifacts_WritesCheckedIntegerDecimalAndMultirowArtifacts(bool warmCache)
    {
        WriteSource(ThreeProofs);
        var outputDirectory = Path.Combine(_workspace, "artifacts");
        if (warmCache)
        {
            var first = CliCommandHarness.RunIn<CompileCommand>(_workspace, "compile");
            Assert.Equal(0, first.ExitCode);
            Assert.Single(Directory.GetFiles(
                Path.Combine(_workspace, ".trulic", "proof-cache"), "*.json"));
            Assert.Empty(Directory.GetFiles(_workspace, "check-result.json", SearchOption.AllDirectories));
        }

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(
            _workspace, "compile", "--report", $"proofs={outputDirectory}");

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
    public void ProofArtifacts_ChecksQuarterProof()
    {
        WriteSource("""
            module Test.Quarter

            pure Quarter(n: Decimal): Rational
              verify "concrete case" { (2.0) == 0.5 }
              verify "a quarter is a division by four" forall (n) where n >= -0.75 && n <= 0.75 {
                (n) == n / 4.0
              }
            {
              return n * 0.25;
            }
            """);
        var outputDirectory = Path.Combine(_workspace, "artifacts");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(
            _workspace, "compile", "--report", $"proofs={outputDirectory}");

        Assert.True(exit == 0, output);
        var resultPath = Assert.Single(Directory.GetFiles(outputDirectory, "check-result.json", SearchOption.AllDirectories));
        var result = JsonNode.Parse(File.ReadAllText(resultPath))!.AsObject();
        Assert.Equal("Checked", result["status"]!.GetValue<string>());
        Assert.Equal("Test.Quarter", result["module"]!.GetValue<string>());
        Assert.Equal("Quarter", result["function"]!.GetValue<string>());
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

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(
            _workspace, "compile", "--report", $"proofs={outputDirectory}");

        Assert.Equal(1, exit);
        Assert.Contains("Proof artifact failed: verification run (GenerationRejected).", output, StringComparison.Ordinal);
        // The claims passed; only the artifact failed, and that fails the build.
        Assert.DoesNotContain("FAIL", output, StringComparison.Ordinal);
        Assert.Contains("Build failed.", output, StringComparison.Ordinal);
        Assert.Empty(Directory.GetDirectories(outputDirectory));
    }

    [Fact]
    public void ProofArtifacts_FailsSeparatelyWhenTheOutputPathIsAFile()
    {
        WriteSource(ThreeProofs);
        var outputPath = Path.Combine(_workspace, "occupied");
        File.WriteAllText(outputPath, "not a directory");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(
            _workspace, "compile", "--report", $"proofs={outputPath}");

        Assert.Equal(1, exit);
        Assert.Contains("Proof artifact failed:", output, StringComparison.Ordinal);
        Assert.Contains("Build failed.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProofCheckResultSchema_MatchesTheCompleteSerializedShape()
    {
        var schemaPath = Path.Combine(
            AppContext.BaseDirectory, "spec", "proof-check-result.schema.json");
        using var document = JsonDocument.Parse(File.ReadAllText(schemaPath));
        var root = document.RootElement;
        var schemaProperties = root.GetProperty("properties").EnumerateObject()
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var recordProperties = typeof(ProofCheckArtifact).GetProperties()
            .Select(property => JsonNamingPolicy.CamelCase.ConvertName(property.Name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var required = root.GetProperty("required").EnumerateArray()
            .Select(value => value.GetString()!)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var statuses = root.GetProperty("properties").GetProperty("status").GetProperty("enum")
            .EnumerateArray().Select(value => value.GetString()!).ToArray();

        Assert.Equal("0.1", root.GetProperty("schemaVersion").GetString());
        Assert.Contains("MUST bump `schemaVersion`", root.GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.Equal(recordProperties, schemaProperties);
        Assert.Equal(recordProperties, required);
        Assert.Equal(new[]
        {
            "Checked", "Generated", "ArtifactPathCollision",
            "GenerationRejected", "ProofRejected", "TimedOut",
        }, statuses);
        Assert.Equal(6, statuses.Length);

        var changelog = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "spec", "proof-check-result.CHANGELOG.md"));
        Assert.Contains("## 0.1", changelog, StringComparison.Ordinal);
    }

    private void WriteSource(string source) =>
        File.WriteAllText(Path.Combine(_workspace, "Module.trulic"), source);
}
