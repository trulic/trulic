using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// End-to-end coverage for the verification status <c>trulic compile</c>
/// renders into its docs (#407): a refused forall claim is warning-level
/// (exit 0), so without status threading it would render identically to a
/// verified claim. The build runs every claim and annotates each outcome in
/// both the Markdown and JSON artifacts, so a refused, unverified or skipped
/// claim is never presented as established behavior.
/// </summary>
[Collection("CliConsole")]
public sealed class DocsVerificationStatusTests
{
    // The collection-bearing scope prevents proof; the raw String binding
    // also prevents sampling, while the concrete row passes.
    private const string RefusedForallModule = """
        module Test.Docs.Refused

        pure Half(n: Decimal, note: String): Rational
        {
          return n / 2.0 rounded HalfUp to 2

          verify "concrete case" {
            (11.23, "a") == 5.62
          }
          verify "halving rounds" forall (n, note, scope: SampleScope) where scope.Values == scope.Values {
            (n, note) == n / 2.0 rounded HalfUp to 2
          }
        }
        shape SampleScope { Values: List<Integer> }
        """;

    // The collection-bearing scope keeps this claim on the sampled tier.
    private const string SampledForallModule = """
        module Test.Docs.Sampled

        pure Half(n: Decimal): Rational
        {
          return n / 2.0

          verify "concrete case" {
            (10.0) == 5.0
          }
          verify "halves" forall (n, scope: SampleScope) where scope.Values == scope.Values {
            (n) == n / 2.0
          }
        }
        shape SampleScope { Values: List<Integer> }
        """;

    private const string VacuousForallModule = """
        module Test.Docs.Vacuous

        pure Identity(n: Integer): Integer
        {
          return n

          verify "identity" { (1) == 1 }
          verify "contradictory domain" forall (n) where n > 0 && n < 0 {
            (n) == n
          }
        }
        """;

    private static (string input, string output) Workspace()
    {
        var input = Path.Combine(Path.GetTempPath(), "trulic-docs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(input);
        // The JSON artifact is opt-in; these tests read it.
        File.WriteAllText(
            Path.Combine(input, "trulic.json"), """{ "docs": { "formats": ["markdown", "json"] } }""");
        File.WriteAllText(Path.Combine(input, "Module.trulic"), RefusedForallModule);
        return (input, Path.Combine(input, "docs", "generated"));
    }

    private static (int ExitCode, string Output) Compile(string input) =>
        CliCommandHarness.RunIn<CompileCommand>(input, "compile");

    [Fact]
    public void ReasonsAndDomainRestrictionsAgreeAcrossTheGuideAndVerboseOutput()
    {
        var (input, output) = Workspace();
        File.WriteAllText(Path.Combine(input, "Module.trulic"), """
            module Shop
            error E { Invalid }
            pure Price(n: Integer): Integer
              rejects E
              check n > 0 rejects E.Invalid
            {
              return n
              verify "boundary"
                because "zero has no price"
              {
                (0) rejects E.Invalid
                (1) is { value > 0 }
              }
              verify "positive"
                because "the price must be positive"
                forall (n) where n > 0 {
                (n) never rejects
                (n) >= Price(1)
              }
              verify "negative" forall (n) where n <= 0 {
                (n) rejects E.Invalid
              }
            }
            """);
        var (exit, text) = CliCommandHarness.RunIn<CompileCommand>(input, "compile", "-v");
        Assert.True(exit == 0, text);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "docs.json")));
        var function = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.Equal("zero has no price", function.GetProperty("verifications")[0].GetProperty("because").GetString());
        var claims = function.GetProperty("forallClaims");
        Assert.Equal("the price must be positive", claims[0].GetProperty("because").GetString());
        Assert.Equal(["neverRejects", "compares", "rejects"], claims.EnumerateArray()
            .SelectMany(c => c.GetProperty("assertions").EnumerateArray())
            .Select(a => a.GetProperty("expected").GetProperty("kind").GetString()));
        Assert.Empty(claims[1].GetProperty("narrowedBy").EnumerateArray());
        Assert.Equal([("Shop.Price", 2, 18, 5), ("Shop.Price", 2, 18, 12)],
            claims[0].GetProperty("narrowedBy").EnumerateArray().Select(c =>
                (c.GetProperty("target").GetString(), c.GetProperty("row").GetInt32(),
                 c.GetProperty("line").GetInt32(), c.GetProperty("column").GetInt32())));
        Assert.Equal([
            "row 2 excludes inputs that Shop.Price rejects (line 18, column 5)",
            "row 2 excludes inputs that Shop.Price rejects (line 18, column 12)",
        ], text.Split('\n').Select(l => l.Trim()).Where(l => l.Contains("excludes inputs", StringComparison.Ordinal)));
        Assert.Equal([
            "  - Row 2 excludes inputs that `Shop.Price` rejects (line 18, column 5).",
            "  - Row 2 excludes inputs that `Shop.Price` rejects (line 18, column 12).",
        ], File.ReadLines(Path.Combine(output, "Shop.md")).Where(l => l.Contains("excludes inputs", StringComparison.Ordinal)));
    }

    [Fact]
    public void BareAndExplicitNullarySubjectCallsEachRestrictTheLawOnce()
    {
        var (input, output) = Workspace();
        File.WriteAllText(Path.Combine(input, "Module.trulic"), """
            module Test
            error E { Invalid }
            private pure One(): Integer
              rejects E
            {
              reject E.Invalid
              verify "demonstrates" { () rejects E.Invalid }
              verify "bare" forall (b: Boolean) {
                assert it == 1
                assert it() == 1
              }
            }
            """);
        var (exit, text) = CliCommandHarness.RunIn<CompileCommand>(input, "compile", "-v");
        Assert.Equal(1, exit);
        Assert.Equal([
            "row 1 excludes inputs that Test.One rejects (line 9, column 12)",
            "row 2 excludes inputs that Test.One rejects (line 10, column 12)",
        ], text.Split('\n').Select(l => l.Trim()).Where(l => l.Contains("excludes inputs", StringComparison.Ordinal)));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "docs.json")));
        var claim = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0].GetProperty("forallClaims")[0];
        Assert.Equal([1, 2], claim.GetProperty("narrowedBy").EnumerateArray().Select(c => c.GetProperty("row").GetInt32()));
    }

    [Fact]
    public void ByDefault_RefusedForall_IsMarkedRefused_InMarkdownAndJson()
    {
        // The build runs every claim, and the refused claim is annotated in
        // both artifacts.
        var (input, output) = Workspace();
        var (exit, _) = Compile(input);
        Assert.Equal(0, exit);

        var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Refused.md"));
        Assert.Contains("_[refused]_", md);

        var json = File.ReadAllText(Path.Combine(output, "docs.json"));
        using var doc = JsonDocument.Parse(json);
        var claim = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("forallClaims")[0];
        Assert.Equal("""{"kind":"refused"}""", claim.GetProperty("result").GetRawText().Replace(" ", "").Replace("\n", "").Replace("\r", ""));
    }

    [Fact]
    public void ByDefault_SampledForall_IsMarkedSampled_InMarkdownAndJson()
    {
        var (input, output) = Workspace();
        File.WriteAllText(Path.Combine(input, "Module.trulic"), SampledForallModule);

        var (exit, _) = Compile(input);
        Assert.Equal(0, exit);

        var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Sampled.md"));
        Assert.Matches(@"_\[sampled\(\d+\)\]_", md);
        Assert.DoesNotContain("_[proven]_", md);

        var json = File.ReadAllText(Path.Combine(output, "docs.json"));
        using var doc = JsonDocument.Parse(json);
        var claim = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("forallClaims")[0];
        var result = claim.GetProperty("result");
        Assert.Equal("sampled", result.GetProperty("kind").GetString());
        Assert.True(result.GetProperty("cases").GetInt32() > 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EmptyDomain_RemainsUnverifiedInTheGuide(bool evidence)
    {
        var (input, output) = Workspace();
        File.WriteAllText(Path.Combine(input, "Module.trulic"), VacuousForallModule);
        File.WriteAllText(Path.Combine(input, "trulic.json"),
            JsonSerializer.Serialize(new { verify = new { collectProofEvidence = evidence }, docs = new { formats = new[] { "markdown", "json" } } }));

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var (exit, text) = Compile(input);
            Assert.Equal(1, exit);
            Assert.Equal(1, Occurrences(text, "ERR TRULIC3025"));
            var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Vacuous.md"));
            Assert.Contains("_[unverified]_", md);
            Assert.DoesNotContain("_[proven]_", md);
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "docs.json")));
            var result = doc.RootElement.GetProperty("modules")[0]
                .GetProperty("functions")[0].GetProperty("forallClaims")[0].GetProperty("result");
            Assert.Equal("unverified", result.GetProperty("kind").GetString());
            Assert.False(result.TryGetProperty("assumptions", out _));
        }
    }

    [Fact]
    public void WithoutClaims_MarksEachClaimNotRun_InMarkdownAndJson()
    {
        // The test seam renders the docs without running a claim: no Z3 run,
        // each claim reads not run (#1392), and the verdict says so.
        var (input, output) = Workspace();
        int exit;
        string text;
        using (CompileCommand.WithoutClaims())
            (exit, text) = Compile(input);
        Assert.Equal(0, exit);
        Assert.Equal("Build passed (claims not run; mutation not run).",
            text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n')[^1]);

        var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Refused.md"));
        Assert.DoesNotContain("_[refused]_", md);
        Assert.Equal(2, md.Split("_[not run]_").Length - 1);

        var json = File.ReadAllText(Path.Combine(output, "docs.json"));
        using var doc = JsonDocument.Parse(json);
        var claim = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("forallClaims")[0];
        Assert.Equal("notRun", claim.GetProperty("result").GetProperty("kind").GetString());
    }

    // Q48: the example row fails, so the forall claim over the same function
    // is not run; it renders as skipped, not as refused or failed.
    private const string FailedRowModule = """
        module Test.Docs.Skipped

        pure Double(n: Rational): Rational
        {
          return n * 2

          verify "wrong expectation" {
            (3) == 7
          }
          verify "doubling is even" forall (n) where n >= 0 && n <= 1000 {
            (n) == n + n
          }
        }
        """;

    [Fact]
    public void AFailedRow_SkipsTheForallClaim_AndTheDocsSaySo()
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
        var claim = doc.RootElement.GetProperty("modules")[0]
            .GetProperty("functions")[0].GetProperty("forallClaims")[0];
        Assert.Equal("skipped", claim.GetProperty("result").GetProperty("kind").GetString());
    }

    [Fact]
    public void APassingRow_RunsTheForallClaim()
    {
        // The silence twin: the same claim under a passing row is discharged.
        var (input, output) = Workspace();
        File.WriteAllText(
            Path.Combine(input, "Module.trulic"),
            FailedRowModule.Replace("(3) == 7", "(3) == 6", StringComparison.Ordinal));

        var (exit, text) = Compile(input);

        Assert.Equal(0, exit);
        Assert.DoesNotContain("SKIP", text, StringComparison.Ordinal);
        var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Skipped.md"));
        Assert.DoesNotContain("skipped", md, StringComparison.Ordinal);
        Assert.Contains("_[proven]_", md, StringComparison.Ordinal);
    }

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
