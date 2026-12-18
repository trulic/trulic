using System.Security.Cryptography;
using System.Text;
using Trulic.Cli.Build;
using Trulic.Verification;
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
        {
          return n

          verify "integer" { (3) == 3 }
          verify "integer identity" forall (n) where n >= -1000 && n <= 1000 {
            (n) == n
          }
        }

        pure DecimalIdentity(n: Decimal): Decimal
        {
          return n

          verify "decimal" { (3.25) == 3.25 }
          verify "decimal identity" forall (n) {
            (n) == n
          }
        }

        pure MultirowIdentity(n: Integer): Integer
        {
          return n

          verify "multirow" { (4) == 4 }
          verify "two goals" forall (n) where n >= -1000 && n <= 1000 {
            (n) == n
            (n + 1) == n + 1
          }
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
        var directories = ArtifactDirectories(outputDirectory, ReadCurrent(outputDirectory, "passed"));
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
            {
              return n * 0.25

              verify "concrete case" { (2.0) == 0.5 }
              verify "a quarter is a division by four" forall (n) where n >= -0.75 && n <= 0.75 {
                (n) == n / 4.0
              }
            }
            """);
        var outputDirectory = Path.Combine(_workspace, "artifacts");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(
            _workspace, "compile", "--report", $"proofs={outputDirectory}");

        Assert.True(exit == 0, output);
        var resultPath = Path.Combine(Assert.Single(ArtifactDirectories(outputDirectory, ReadCurrent(outputDirectory, "passed"))), "check-result.json");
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
            {
              return n

              verify "identity" { (1) == 1 }
            }
            """);
        var outputDirectory = Path.Combine(_workspace, "artifacts");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(
            _workspace, "compile", "--report", $"proofs={outputDirectory}");

        Assert.Equal(1, exit);
        Assert.Contains("Proof artifact failed: verification run (GenerationRejected).", output, StringComparison.Ordinal);
        // The claims passed; only the artifact failed, and that fails the build.
        Assert.DoesNotContain("FAIL", output, StringComparison.Ordinal);
        Assert.Contains("Build failed.", output, StringComparison.Ordinal);
        Assert.Empty(ReadCurrent(outputDirectory, "failed")["claims"]!.AsArray());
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

    private const string Rates = """
        module Shipping.Rates

        pure Fee(kg: Integer): Integer
        {
            return kg > 20 ? 12 : 5

            verify "rates" {
                (10) == 5
                (20) == 5
                (30) == 12
            }
            verify "price" forall (kg) {
                (kg) == (kg <= 20 ? 5 : 12)
            }
        }

        pure Net(n: Integer): Integer
        {
            return n

            verify "one" {
                (1) == 1
            }
            verify "same" forall (n) {
                (n) == n
            }
        }
        """;

    [Fact]
    public void ReusedExportMatchesFreshAfterRefactorFailureAndRemoval()
    {
        var reused = Path.Combine(_workspace, "proofs");
        Directory.CreateDirectory(reused);
        var other = Path.Combine(reused, "notes.txt");
        File.WriteAllText(other, "keep");

        File.WriteAllText(Path.Combine(_workspace, "trulic.json"), """{ "docs": { "formats": ["json"] } }""");
        var builds = new HashSet<string>();
        var revisions = new HashSet<string>();
        void Compare(string rates, int exit, params string[] expected)
        {
            WriteSource(rates);
            JsonObject Export(string directory)
            {
                var result = CliCommandHarness.RunIn<CompileCommand>(_workspace, "compile", "--report", "proofs=" + directory);
                Assert.True(result.ExitCode == exit, result.Output);
                var manifest = ReadCurrent(directory, exit == 0 ? "passed" : "failed");
                Assert.True(builds.Add(manifest["buildId"]!.GetValue<string>()));
                manifest.Remove("buildId");
                var guide = JsonNode.Parse(File.ReadAllText(Path.Combine(_workspace, "docs", "generated", "docs.json")))!;
                Assert.Equal(guide["revision"]!["sourceDigest"]!.ToString(), manifest["sourceDigest"]!.ToString());
                Assert.Equal(expected, manifest["claims"]!.AsArray().Select(c => $"{c!["proof"]}:{c["outcome"]!["kind"]}"));
                return manifest;
            }

            var fresh = Export(Path.Combine(_workspace, Guid.NewGuid().ToString("N")));
            Assert.True(revisions.Add(fresh["sourceDigest"]!.ToString()));
            Assert.Equal(fresh.ToJsonString(), Export(reused).ToJsonString());
            Assert.Equal("keep", File.ReadAllText(other));
        }

        Compare(Rates, 0, "price:proven", "same:proven");
        var first = ReadCurrent(reused, "passed");
        File.WriteAllText(Path.Combine(_workspace, "Limits.trulic"), """
            module Shipping.Limits

            pure Limit(): Integer
            {
                return 20

                verify "shipping limit" { () == 20 }
            }
            """);
        var refactor = Rates.Replace("module Shipping.Rates", "module Shipping.Rates\nimport Shipping.Limits", StringComparison.Ordinal)
            .Replace("kg > 20", "kg > Limit()", StringComparison.Ordinal);
        Compare(refactor, 0, "price:sampled", "same:proven");
        var sampled = ReadCurrent(reused, "passed")["claims"]![0]!;
        Assert.Equal(200, sampled["outcome"]!["cases"]!.GetValue<int>());
        Compare(refactor.Replace("kg >", "kg >=", StringComparison.Ordinal), 1, "price:skipped", "same:proven");
        Compare(refactor[..refactor.IndexOf("pure Net", StringComparison.Ordinal)], 1, "price:sampled");
        Assert.All(ArtifactDirectories(reused, first), path => Assert.True(Directory.Exists(path)));
        Compare(Rates[..Rates.IndexOf("    verify \"price", StringComparison.Ordinal)] + "}", 1);
    }

    internal static string[] ArtifactDirectories(string directory, JsonObject manifest) =>
        [.. manifest["claims"]!.AsArray().Select(c => c!["artifact"]).OfType<JsonObject>()
            .Select(a => Path.Combine(directory, "trulic-proofs", manifest["buildId"]!.ToString(), a["directory"]!.ToString()))];

    internal static JsonObject ReadCurrent(string directory, string status)
    {
        var root = Path.Combine(directory, "trulic-proofs");
        var bytes = File.ReadAllBytes(Path.Combine(root, "current.json"));
        var manifest = JsonNode.Parse(bytes)!.AsObject();
        var schema = JsonSchema.FromText(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "spec", "proof-manifest.schema.json")));
        var evaluation = schema.Evaluate(manifest, new EvaluationOptions { OutputFormat = OutputFormat.List });
        Assert.True(evaluation.IsValid, evaluation.ToString());
        Assert.Equal(status, manifest["buildStatus"]!.ToString());
        Assert.Equal(TrulicVersion.ProofCacheKey, manifest["toolchain"]!.ToString());
        Assert.Equal(typeof(Microsoft.Z3.Context).Assembly.GetName().Version!.ToString(), manifest["z3Version"]!.ToString());
        var run = Path.Combine(root, manifest["buildId"]!.ToString());
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(run, "manifest.json")));
        Assert.Equal(ArtifactDirectories(directory, manifest), Directory.GetDirectories(run).Order(StringComparer.Ordinal));
        foreach (var claim in manifest["claims"]!.AsArray())
        {
            if (claim!["artifact"] is not JsonObject artifact) continue;
            var folder = Path.Combine(run, artifact["directory"]!.ToString());
            Assert.EndsWith("-" + claim["claimKey"], folder, StringComparison.Ordinal);
            var hashes = artifact["sha256"]!.AsObject();
            Assert.Equal(hashes.Select(pair => pair.Key).Order(StringComparer.Ordinal),
                Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            foreach (var (file, digest) in hashes)
                Assert.Equal(digest!.ToString(), Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, file)))));
            var check = JsonNode.Parse(File.ReadAllBytes(Path.Combine(folder, "check-result.json")))!;
            Assert.Equal("Checked", check["status"]!.ToString());
            foreach (var field in new[] { "module", "function", "proof" })
                Assert.Equal(claim[field]!.ToString(), check[field]!.ToString());
        }
        return manifest;
    }

    [Fact]
    public void InterruptedPublicationAndAbortLeaveNoCurrentProof()
    {
        WriteSource(Rates);
        var directory = Path.Combine(_workspace, "proofs");
        var current = Path.Combine(directory, "trulic-proofs", "current.json");
        string[] args = ["--report", "proofs=" + directory];
        Assert.Equal(0, CliCommandHarness.RunIn<CompileCommand>(_workspace, "compile", args).ExitCode);
        var history = ReadCurrent(directory, "passed");
        using var cancellation = new CancellationTokenSource();
        using (DocsOutput.Override(new DocsOutputHooks(MoveStaging: (from, to) =>
        {
            Assert.False(File.Exists(current));
            Directory.Move(from, to);
            cancellation.Cancel();
        })))
        {
            var result = CliCommandHarness.RunCapturingStreamsIn<CompileCommand>(_workspace, "compile", args, cancellation.Token);
            Assert.Equal(CompileCommand.CancelledExitCode, result.ExitCode);
        }
        Assert.False(File.Exists(current));
        Assert.All(ArtifactDirectories(directory, history), path => Assert.True(Directory.Exists(path)));
        Assert.Equal(0, CliCommandHarness.RunIn<CompileCommand>(_workspace, "compile", args).ExitCode);
        WriteSource("module Broken\npure");
        Assert.Equal(1, CliCommandHarness.RunIn<CompileCommand>(_workspace, "compile", args).ExitCode);
        Assert.False(File.Exists(current));
    }

    [Fact]
    public void OnlyTheCurrentReachableClaimCanExportAProof()
    {
        const string law = """
            module Test.Domains
            error Bad { NonPositive }
            pure Net(n: Integer): Integer
              rejects Bad
              check n > 0 rejects Bad.NonPositive
            {
              return n

              verify "works" {
                (0) rejects Bad.NonPositive
                (1) == 1
              }
              verify "same" forall (n) where n >= -10 && n <= 10 {
                (n) == n
                (-n) == -n
              }
            }
            """;
        const string irrational = """
            module Test.Domains
            pure Net(n: Rational): Rational
            {
              return n

              verify "works" { (1.0) == 1.0 }
              verify "same" forall (n) where n * n == 2.0 { (n) == n }
            }
            """;
        var directory = Path.Combine(_workspace, "proofs");
        foreach (var (source, outcome) in new[]
        {
            (law, "proven"),
            (law.Replace("n >= -10 && n <= 10", "n > 0", StringComparison.Ordinal), "unverified"),
            (law, "proven"),
            (irrational, "unverified"),
            (law, "proven"),
            (law.Replace("n >= -10 && n <= 10", "n * n >= 0", StringComparison.Ordinal), "failed"),
        })
        {
            WriteSource(source);
            var paths = Directory.GetFiles(_workspace, "*.trulic");
            var plain = VerifyRunner.RunFiles(paths);
            var captured = VerifyRunner.RunWithProofQueries(paths, null, null,
                claim => Assert.Equal(outcome == "proven", claim.Query is not null), CancellationToken.None);
            Assert.Equal(plain.Results, captured.Results);
            Assert.Equal(plain.Diagnostics, captured.Diagnostics);
            var result = CliCommandHarness.RunIn<CompileCommand>(_workspace, "compile", "--report", "proofs=" + directory);
            Assert.True(result.ExitCode == (outcome == "proven" ? 0 : 1), result.Output);
            var manifest = ReadCurrent(directory, outcome == "proven" ? "passed" : "failed");
            var current = Assert.Single(manifest["claims"]!.AsArray())!;
            Assert.Equal(outcome, current["outcome"]!["kind"]!.ToString());
            if (outcome == "proven")
            {
                var rows = current["artifact"]!["assumptions"]!["rows"]!.AsArray();
                Assert.Equal(new[] { 14, 15 }, rows.Select(row => row!["line"]!.GetValue<int>()));
                Assert.Equal(2, rows.Select(row => Assert.Single(row!["digests"]!.AsArray())!.ToString()).Distinct().Count());
            }
            else Assert.Null(current["artifact"]);
        }
    }

    [Fact]
    public void QueryAssumptionsFollowTheirScopesAndCapturePreservesTheVerdict()
    {
        const string source = """
            module Test.Conditions

            error Bad { Negative }

            pure Net(n: Integer): Integer
                rejects Bad
                check n >= 0 rejects Bad.Negative
            {
                return n

                verify "rates" {
                    (0) == 0
                    (1) == 1
                    (-1) rejects Bad.Negative
                }
                verify "same" forall (n) where n < 99 {
                    (n) == n
                }
            }
            """;
        var directory = Path.Combine(_workspace, "proofs");
        static string Hash(string expression) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(expression)));
        foreach (var limit in new[] { "99", "98" })
        {
            WriteSource(source.Replace("99", limit, StringComparison.Ordinal));
            var paths = Directory.GetFiles(_workspace, "*.trulic");
            var plain = VerifyRunner.RunFiles(paths);
            var captured = VerifyRunner.RunWithProofQueries(paths, null, null, _ => { }, CancellationToken.None);
            Assert.Equal(plain.Diagnostics, captured.Diagnostics);
            Assert.Equal(plain.Results, captured.Results);
            var exported = CliCommandHarness.RunIn<CompileCommand>(_workspace, "compile", "--verbose", "--report", "proofs=" + directory);
            Assert.True(exported.ExitCode == 0, exported.Output);
            var manifest = ReadCurrent(directory, "passed");
            var claim = Assert.Single(manifest["claims"]!.AsArray())!;
            Assert.Equal(("Test.Conditions", "Net", "same", 16, 5), (claim["module"]!.ToString(), claim["function"]!.ToString(),
                claim["proof"]!.ToString(), claim["line"]!.GetValue<int>(), claim["column"]!.GetValue<int>()));
            var assumptions = claim["artifact"]!["assumptions"]!;
            Assert.Equal(Hash($"(< n {limit})"), Assert.Single(assumptions["global"]!.AsArray())!.ToString());
            var row = Assert.Single(assumptions["rows"]!.AsArray())!;
            Assert.Equal((17, 9), (row["line"]!.GetValue<int>(), row["column"]!.GetValue<int>()));
            Assert.Equal(Hash("(>= n 0)"), Assert.Single(row["digests"]!.AsArray())!.ToString());
        }
    }

    [Fact]
    public void WorkspaceIncludesEveryVerdictAndOnlyCheckedFiles()
    {
        File.WriteAllText(Path.Combine(_workspace, "trulic.json"), """
            { "projects": ["Rates", "Other"], "docs": { "formats": ["json"] } }
            """);
        var rates = CliCommandHarness.MakeRoot(Path.Combine(_workspace, "Rates"));
        var other = CliCommandHarness.MakeRoot(Path.Combine(_workspace, "Other"));
        File.WriteAllText(Path.Combine(rates, "Rates.trulic"), Rates.Replace("(n) == n", "(n) == 2", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(other, "Other.trulic"), """
            module Test.Other

            pure Wrap(n: Integer): List<Integer>
            {
              return [n]

              verify "wraps" { (5) == [5] }
              verify "a list" forall (n) { (n) == [n] }
            }

            pure Half(n: Decimal, note: String): Rational
            {
              return n / 2.0 rounded HalfUp to 2

              verify "concrete case" { (11.23, "a") == 5.62 }
              verify "no draw" forall (n, note, scope: SampleScope) where scope.Values == scope.Values {
                (n, note) == n / 2.0 rounded HalfUp to 2
              }
            }
            shape SampleScope { Values: List<Integer> }
            """);
        var directory = Path.Combine(_workspace, "proofs");
        var result = CliCommandHarness.RunIn<CompileCommand>(_workspace, "compile", "--report", "proofs=" + directory);
        Assert.True(result.ExitCode == 1, result.Output);
        var manifest = ReadCurrent(directory, "failed");
        var guide = JsonNode.Parse(File.ReadAllText(Path.Combine(_workspace, "docs", "generated", "docs.json")))!;
        Assert.Equal(guide["revision"]!["sourceDigest"]!.ToString(), manifest["sourceDigest"]!.ToString());
        Assert.Equal(new[] { "price:proven", "same:failed", "a list:unverified", "no draw:refused" },
            manifest["claims"]!.AsArray().Select(c => $"{c!["proof"]}:{c["outcome"]!["kind"]}"));
        Assert.Single(ArtifactDirectories(directory, manifest));
    }

    [Fact]
    public void PublicationFailureDoesNotRestoreThePreviousRunOrReplaceAnUnrelatedFile()
    {
        WriteSource(Rates);
        var directory = Path.Combine(_workspace, "proofs");
        var current = Path.Combine(directory, "trulic-proofs", "current.json");
        (int ExitCode, string Output) Export() =>
            CliCommandHarness.RunIn<CompileCommand>(_workspace, "compile", "--report", "proofs=" + directory);

        Assert.Equal(0, Export().ExitCode);
        var first = ReadCurrent(directory, "passed");
        using (DocsOutput.Override(new DocsOutputHooks(MoveStaging: (from, to) =>
        {
            Directory.Move(from, to);
            File.WriteAllText(current, "unrelated");
        })))
        {
            var failure = Export();
            Assert.Equal(1, failure.ExitCode);
            Assert.Contains("Proof artifact failed:", failure.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("Checked proof artifacts written", failure.Output, StringComparison.Ordinal);
        }
        var retry = Export();
        Assert.Equal(1, retry.ExitCode);
        Assert.Equal($"Proof artifact failed: Unrelated file at {current}.\nBuild failed.\n", retry.Output.ReplaceLineEndings("\n"));
        Assert.Equal("unrelated", File.ReadAllText(current));
        Assert.All(ArtifactDirectories(directory, first), path => Assert.True(Directory.Exists(path)));
    }

    [Fact]
    public void ProofDirectoryCannotBeInsideTheGuideThatTheBuildReplaces()
    {
        WriteSource(Rates);
        var directory = Path.Combine(_workspace, "docs", "generated", "proofs");
        Directory.CreateDirectory(directory);
        var notes = Path.Combine(directory, "notes.txt");
        File.WriteAllText(notes, "keep");
        var result = CliCommandHarness.RunIn<CompileCommand>(_workspace, "compile", "--report", "proofs=" + directory);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Proof artifact failed:", result.Output, StringComparison.Ordinal);
        Assert.Equal("keep", File.ReadAllText(notes));
    }

    private void WriteSource(string source) =>
        File.WriteAllText(Path.Combine(_workspace, "Module.trulic"), source);
}
