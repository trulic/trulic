using System.Text.Json;
using Json.Schema;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class CompactDiagnosticsTests : IDisposable
{
    private static readonly JsonSchema Schema = JsonSchema.FromText(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "spec", "compact-diagnostics.schema.json")));

    private readonly string _root = Directory.CreateTempSubdirectory("trulic-report-").FullName;

    public CompactDiagnosticsTests() => Write("trulic.json", "{}");
    public void Dispose() => Directory.Delete(_root, recursive: true);
    private void Write(string name, string content) => File.WriteAllText(Path.Combine(_root, name), content);
    private (int Exit, string Output) Run(params string[] args) => CheckCommandTests.RunIn(_root, args);

    private JsonElement Json(int expected, params string[] args)
    {
        var (exit, output) = Run([.. args, "--json"]);
        Assert.True(exit == expected, output);
        var report = JsonSerializer.Deserialize<JsonElement>(output);
        Assert.True(Schema.Evaluate(report).IsValid, output);
        var findings = report.GetProperty("findings").EnumerateArray().ToArray();
        foreach (var (level, total) in new[] { ("error", "errors"), ("warning", "warnings"), ("info", "info") })
            Assert.Equal(findings.Count(f => f.GetProperty("severity").GetString() == level),
                report.GetProperty("totals").GetProperty(total).GetInt32());
        Assert.Equal(exit, report.GetProperty("exitCode").GetInt32());
        return report;
    }

    private const string Shipping = """
        module Commerce.Shipping

        pure Fee(total: Integer): Integer {
          return match total >= 5000 {
            true => 0
            false => 490
          }

          verify "boundary" {
            (5000) == 0 [#Threshold]
            (5001) == 0
          }
        }
        [#Threshold]: "When does the fee change?"
        """;

    [Fact]
    public void RepeatTheFailureWithTheSameLabelAndLineInAnotherModule()
    {
        Write("Shipping.trulic", Shipping);
        Write("Handling.trulic", Shipping.Replace("Shipping", "Handling", StringComparison.Ordinal));
        var clean = Json(0, "check");
        Assert.Equal("passed", clean.GetProperty("result").GetString());
        Write("Shipping.trulic", Shipping.Replace(">= 5000", ">= 5001", StringComparison.Ordinal));
        var report = Json(1, "check");
        var failure = Assert.Single(report.GetProperty("findings").EnumerateArray(), f => f.GetProperty("kind").GetString() == "example");
        Assert.Equal("Commerce.Shipping.Fee", failure.GetProperty("rule").GetString());
        Assert.Equal("0", failure.GetProperty("expected").GetString());
        Assert.Equal("490", failure.GetProperty("actual").GetString());
        Assert.Equal("Fee selected arm `false => 490` at 6:5", failure.GetProperty("message").GetString());
        Assert.Equal("Commerce.Shipping.Threshold", Assert.Single(failure.GetProperty("decisionIds").EnumerateArray()).GetString());
        var args = failure.GetProperty("rerun").GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToArray();
        Assert.Equal(["check", "Commerce.Shipping.Fee", "--line", "10", "--fresh"], args);
        var current = Json(1, "check");
        Assert.Equal(failure.GetRawText(), Assert.Single(current.GetProperty("findings").EnumerateArray(),
            f => f.GetProperty("kind").GetString() == "example").GetRawText());
        var repeated = Json(1, args);
        Assert.Equal(1, repeated.GetProperty("totals").GetProperty("fresh").GetInt32());
    }

    [Theory]
    [InlineData("check")]
    [InlineData("compile")]
    public void ProtectedEvidenceNeverEntersAFieldOrCommand(string command)
    {
        Write("Fee.trulic", """
            module Fee
            tag Secret redacts
            @Secret
            pure Amount(n: Integer): Integer {
              return n
              verify "privateLabel" { (7654321) == 8765432 [#PrivateDecision] }
            }
            [#PrivateDecision]: "Private?"
            """);
        string[] args = command == "check" ? ["check"] : ["compile", "--no-explore"];
        var report = Json(1, args);
        var failure = Assert.Single(report.GetProperty("findings").EnumerateArray(), f => f.GetProperty("kind").GetString() == "example");
        Assert.Equal("The evidence is protected.", failure.GetProperty("unavailable").GetString());
        Assert.False(failure.TryGetProperty("rerun", out _));
        var (exit, text) = Run([.. args, "--compact"]);
        Assert.Equal(1, exit);
        foreach (var value in new[] { "7654321", "8765432", "privateLabel", "PrivateDecision" })
        {
            Assert.DoesNotContain(value, report.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain(value, text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("check")]
    [InlineData("compile")]
    public void ParseErrorInTaggedSourceHasNoQuotation(string command)
    {
        Write("A.trulic", """
            module A
            tag Secret propagates redacts
            pure Open(user: String, pin: @Secret String): String {
                return user
                verify "open" { ("alice" "PRIVATE_SAMPLE") == "alice" }
            }
            """);
        var report = Json(1, command);
        var error = Assert.Single(report.GetProperty("findings").EnumerateArray());
        Assert.Equal("[redacted]", error.GetProperty("message").GetString());
        Assert.False(error.TryGetProperty("rerun", out _));
        Assert.DoesNotContain("PRIVATE_SAMPLE", Run(command, "--compact").Output, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyThePublicSearchHasAReplayAndReproductionIsDistinctFromPassing()
    {
        Write("Fees.trulic", """
            module Test.Fees
            tag Secret redacts
            @Secret
            pure Double(n: Integer): Integer {
              return n * 2
              verify "low" { (2) == 4 }
            }
            pure Public(n: Integer): Integer {
              return n * 2
              verify "low" { (2) == 4 }
            }
            """);
        var report = Json(1, "compile", "--explore-budget", "20", "--explore-seed", "9901");
        Assert.Equal(2, report.GetProperty("totals").GetProperty("explorationFailures").GetInt32());
        var searches = report.GetProperty("findings").EnumerateArray()
            .Where(f => f.GetProperty("kind").GetString() == "exploration").ToDictionary(f => f.GetProperty("rule").GetString()!);
        Assert.Equal(2, searches.Count);
        var hidden = searches["Test.Fees.Double"];
        Assert.False(hidden.TryGetProperty("rerun", out _));
        Assert.False(hidden.TryGetProperty("line", out _));
        Assert.Equal("The case is protected.", hidden.GetProperty("unavailable").GetString());
        var rerun = searches["Test.Fees.Public"].GetProperty("rerun");
        var args = rerun.GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToArray();
        Assert.Equal(["compile", "replay", Path.GetRelativePath(_root,
            Assert.Single(Directory.GetFiles(Path.Combine(_root, ".trulic", "replays"))))], args);
        Assert.Equal("reproduced", Json(0, args).GetProperty("result").GetString());
        Assert.Equal((0, "compile replay reproduced Test.Fees.Public (exit 0)\n"), Run([.. args, "--compact"]));
        File.AppendAllText(Path.Combine(_root, "Fees.trulic"), "\n");
        Assert.Equal("stale", Json(1, args).GetProperty("result").GetString());
        Write(args[2], "{");
        Assert.Equal("incomplete", Json(1, args).GetProperty("result").GetString());
    }

    [Theory]
    [InlineData("n", 50, 0, 1, 0, 0)]
    [InlineData("n", 49, 1, 0, 1, 0)]
    [InlineData("wrong", 50, 1, 0, 0, 1)]
    public void TextAndJsonGiveTheSameVerdict(string expression, int expected, int exit, int verified, int failed, int warnings)
    {
        Write("Fee.trulic", $$"""
            module Fee
            pure Amount(n: Integer): Integer {
              return {{expression}}
              verify "fee" { (50) == {{expected}} }
            }
            """);
        var report = Json(exit, "check", "--fresh");
        var verdict = exit == 0 ? "passed" : "failed";
        var ran = verified + failed;
        Assert.Equal(verdict, report.GetProperty("result").GetString());
        Assert.Equal(JsonSerializer.Serialize(new
        {
            errors = exit, warnings, info = 0, verified, failed, unverified = 0, refused = 0, sampled = 0,
            skipped = 0, fresh = ran, reused = 0, outside = 0, explorationFailures = 0,
        }), report.GetProperty("totals").GetRawText());
        var prefix = ran == 0 ? """
            error TRULIC2002 Fee.trulic(3,10) Fee.Amount — Value 'wrong' is not defined
              Repeat (source errors only): trulic check --errors-only
            warning TRULIC2204 Fee.trulic(2,13) Fee.Amount — `n` is never read; remove the parameter, or name it `_n` to keep it
              Repeat (source errors only): trulic check --errors-only
            Omitted: examples,
            """ + " " : failed == 1 ? """
            error example Fee.trulic(4,18) Fee.Amount row 1 failed
              Expected 49, actual 50
              Repeat (all examples of this rule on this line): trulic check Fee.Amount --line 4 --fresh
            Omitted:
            """ + " " : "Omitted: ";
        Assert.Equal((exit, prefix + "forall proofs, module VCs, dead outcomes, outcome obligations, exploration, mutation analysis, formatting, docs\n"
            + $"check {verdict} (exit {exit}) errors={exit} warnings={warnings} info=0 verified={verified} failed={failed} unverified=0 refused=0 fresh={ran} reused=0 outside=0\n"),
            Run("check", "--fresh", "--compact"));
    }
}
