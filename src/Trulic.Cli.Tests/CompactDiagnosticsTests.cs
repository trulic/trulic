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

    [Fact]
    public void SameRuleInTwoMembersRepeatsTheLineAcrossTheWorkspace()
    {
        Write("trulic.json", """{"projects":["a","b"]}""");
        foreach (var member in new[] { "a", "b" })
        {
            Directory.CreateDirectory(Path.Combine(_root, member));
            Write(member + "/trulic.json", "{}");
            Write(member + "/Shipping.trulic", Shipping.Replace(">= 5000", ">= 5001", StringComparison.Ordinal));
        }
        var report = Json(1, "check", "--all");
        var rows = report.GetProperty("findings").EnumerateArray().Where(f => f.GetProperty("kind").GetString() == "example").ToArray();
        Assert.Equal(["a/Shipping.trulic", "b/Shipping.trulic"], rows.Select(f => f.GetProperty("file").GetString()));
        Assert.Equal(["a/Commerce.Shipping.Threshold", "b/Commerce.Shipping.Threshold"],
            rows.Select(f => Assert.Single(f.GetProperty("decisionIds").EnumerateArray()).GetString()));
        var command = rows[0].GetProperty("rerun");
        Assert.Equal("all workspace examples on this line", command.GetProperty("scope").GetString());
        var args = command.GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToArray();
        var repeated = Json(1, args);
        Assert.Equal(2, repeated.GetProperty("totals").GetProperty("failed").GetInt32());
        Assert.Equal(2, repeated.GetProperty("totals").GetProperty("fresh").GetInt32());
    }

    [Fact]
    public void ExcludingClaimsCannotWaiveAFailedExample()
    {
        Write("trulic.json", """{"verify":{"failOn":[]}}""");
        Write("Fee.trulic", """
            module Fee
            pure Double(n: Integer): Integer {
              return n * 2
              verify "wrong" { (3) == 7 }
            }
            """);
        var report = Json(1, "compile", "--no-explore");
        var errors = report.GetProperty("findings").EnumerateArray().Where(f => f.GetProperty("severity").GetString() == "error");
        Assert.Equal(["example", "mutation"], errors.Select(e => e.GetProperty("kind").GetString()));
    }

    [Theory]
    [InlineData("n >= 5001", "true", "false")]
    [InlineData("(n, n)", "(5001, _)", "(_, _)")]
    public void OnlyTheSelectedArmContributesADecision(string input, string free, string rate)
    {
        Write("Fee.trulic", $$"""
            module Fee
            pure Amount(n: Integer): Integer {
              return match {{input}} {
                {{free}} => 0 [#Free]
                {{rate}} => 490 [#Rate]
              }
              verify "fee" { (5000) == 0 }
            }
            [#Free]: "Free?"
            [#Rate]: "Rate?"
            """);
        var report = Json(1, "check");
        var failure = Assert.Single(report.GetProperty("findings").EnumerateArray(), f => f.GetProperty("kind").GetString() == "example");
        Assert.Equal("Fee.Rate", Assert.Single(failure.GetProperty("decisionIds").EnumerateArray()).GetString());
        var cached = Json(1, "check");
        Assert.Equal(1, cached.GetProperty("totals").GetProperty("reused").GetInt32());
        Assert.Equal(failure.GetRawText(), Assert.Single(cached.GetProperty("findings").EnumerateArray(),
            f => f.GetProperty("kind").GetString() == "example").GetRawText());
    }

    [Theory]
    [InlineData(9, "High", " ")]
    [InlineData(2, "Low", " ")]
    [InlineData(9, "High", "\n  ")]
    [InlineData(2, "Low", "\n  ")]
    public void AReturnDecisionNeedsAnObservedReturn(int input, string chosen, string separator)
    {
        Write("Fee.trulic", $$"""
            module Fee
            pure Amount(n: Integer): Integer {
              if (n > 5) { return 1 [#High] }{{separator}}return 2 [#Low]
              verify "fee" { ({{input}}) == 0 }
            }
            [#High]: "High?"
            [#Low]: "Low?"
            """);
        var report = Json(1, "check");
        var failure = Assert.Single(report.GetProperty("findings").EnumerateArray(), f => f.GetProperty("kind").GetString() == "example");
        Assert.Equal("Fee." + chosen, Assert.Single(failure.GetProperty("decisionIds").EnumerateArray()).GetString());
    }

    [Fact]
    public void DoNotNameALocalAfterAnEarlyReturn()
    {
        Write("Fee.trulic", """
            module Fee
            pure Amount(n: Integer): Integer {
              if (n > 5) { return 1 [#High] }
              let x = n + 1 [#Low]
              return x
              verify "fee" {
                (9) == 0
                (2) == 0
              }
            }
            [#High]: "High?"
            [#Low]: "Low?"
            """);
        var report = Json(1, "check");
        var rows = report.GetProperty("findings").EnumerateArray().Where(f => f.GetProperty("kind").GetString() == "example");
        Assert.Equal(["Fee.High", "Fee.Low"], rows.Select(f => Assert.Single(f.GetProperty("decisionIds").EnumerateArray()).GetString()));
    }

    [Fact]
    public void UseOnlyTheDecisionOfTheCalledTransition()
    {
        Write("Order.trulic", """
            module Shop
            union Order {
              Draft
              Paid
              Shipped

              transitions {
                init Draft
                Pay: Draft => Paid [#PayQ]
                Ship: Paid => Shipped [#ShipQ]
                verify "life" {
                  Ship(Order.Draft) == Order.Shipped
                  Pay(Order.Draft) == Order.Draft
                }
              }
            }
            [#PayQ]: "When can the customer pay?"
            [#ShipQ]: "When can the shop ship?"
            """);
        var report = Json(1, "check");
        var rows = report.GetProperty("findings").EnumerateArray().Where(f => f.GetProperty("kind").GetString() == "example");
        Assert.Equal(["Shop.ShipQ", "Shop.PayQ"], rows.Select(f => Assert.Single(f.GetProperty("decisionIds").EnumerateArray()).GetString()));
    }

    [Fact]
    public void BadCommandLineStillProducesOneDocument()
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("dotnet",
            [typeof(CliApp).Assembly.Location, "check", "--json", "--line"])
            { WorkingDirectory = _root, RedirectStandardOutput = true })!;
        var report = JsonSerializer.Deserialize<JsonElement>(process.StandardOutput.ReadToEnd());
        process.WaitForExit();
        Assert.Equal(1, process.ExitCode);
        Assert.True(Schema.Evaluate(report).IsValid);
        Assert.Equal("command", Assert.Single(report.GetProperty("findings").EnumerateArray()).GetProperty("kind").GetString());
    }

    [Theory]
    [InlineData(CompileCommandTests.CleanSampledModule, "sampled", 2, 0, 0)]
    [InlineData(CompileCommandTests.RefusedModule, "refused", 1, 1, 0)]
    [InlineData(CompileCommandTests.UnverifiedModule, "unverified", 1, 0, 1)]
    public void TheReportLocatesEachClaimThatTheProjectRequires(string source, string state, int verified, int refused, int unverified)
    {
        Write("trulic.json", """{"verify":{"failOn":["failed","unverified","sampled","refused"]}}""");
        Write("Rule.trulic", source);
        var report = Json(1, "compile", "--no-explore");
        var claim = Assert.Single(report.GetProperty("findings").EnumerateArray(), f => f.GetProperty("kind").GetString() == "claim");
        Assert.Equal("error", claim.GetProperty("severity").GetString());
        Assert.Equal(state, claim.GetProperty("state").GetString());
        Assert.Equal("Rule.trulic", claim.GetProperty("file").GetString());
        Assert.Equal(10, claim.GetProperty("line").GetInt32());
        Assert.Equal(3, claim.GetProperty("column").GetInt32());
        var totals = report.GetProperty("totals");
        Assert.Equal(verified, totals.GetProperty("verified").GetInt32());
        Assert.Equal(0, totals.GetProperty("failed").GetInt32());
        Assert.Equal(unverified, totals.GetProperty("unverified").GetInt32());
        Assert.Equal(refused, totals.GetProperty("refused").GetInt32());
        Assert.Equal(state == "sampled" ? 1 : 0, totals.GetProperty("sampled").GetInt32());
    }

    [Fact]
    public void EachMemberKeepsItsOwnOmissions()
    {
        Write("trulic.json", """{"projects":["a","b"]}""");
        foreach (var member in new[] { "a", "b" })
        {
            Directory.CreateDirectory(Path.Combine(_root, member));
            Write(member + "/trulic.json", "{}");
        }
        Write("a/Fee.trulic", "module Broken {");
        Write("b/Shipping.trulic", Shipping);
        var report = Json(1, "check");
        var members = report.GetProperty("memberOmissions");
        Assert.Equal(2, report.GetProperty("totals").GetProperty("fresh").GetInt32());
        Assert.Equal(new[] { "examples" }.Concat(members.GetProperty("b").EnumerateArray().Select(e => e.GetString())),
            members.GetProperty("a").EnumerateArray().Select(e => e.GetString()));
    }

    [Theory]
    [InlineData("check")]
    [InlineData("compile")]
    public void ReferencedParseErrorCannotQuoteProtectedSource(string command)
    {
        foreach (var name in new[] { "app", "core" }) Directory.CreateDirectory(Path.Combine(_root, name));
        Write("app/trulic.json", """{"references":["../core"]}""");
        Write("app/Client.trulic", "module Client");
        Write("core/trulic.json", "{}");
        Write("core/A.trulic", """
            module A
            tag Secret propagates redacts
            pure Open(user: String, pin: @Secret String): String {
                return user
                verify "open" { ("alice" "PRIVATE_SAMPLE") == "alice" }
            }
            """);
        foreach (var mode in new[] { "--json", "--compact" })
        {
            var (exit, output) = CheckCommandTests.RunIn(Path.Combine(_root, "app"), command, mode);
            Assert.Equal(1, exit);
            Assert.Contains("TRULIC4018", output, StringComparison.Ordinal);
            Assert.DoesNotContain("PRIVATE_SAMPLE", output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PublicDecisionOfTheFailedClaim()
    {
        Write("Fee.trulic", """
            module Fee
            pure Amount(n: Integer): Integer {
              return n
              verify "zero" { (0) == 0 }
              verify "positive" forall (n) [#Positive] {
                (n) >= 0
              }
            }
            [#Positive]: "Always positive?"
            """);
        var report = Json(1, "compile", "--explore-budget", "20", "--explore-seed", "9901");
        foreach (var kind in new[] { "claim", "exploration" })
        {
            var finding = Assert.Single(report.GetProperty("findings").EnumerateArray(), f => f.GetProperty("kind").GetString() == kind);
            Assert.Equal("Fee.Positive", Assert.Single(finding.GetProperty("decisionIds").EnumerateArray()).GetString());
        }
    }

    [Fact]
    public void AWorkspaceReplayUsesTheMemberThatSavedIt()
    {
        Write("trulic.json", """{"projects":["a","b"]}""");
        foreach (var member in new[] { "a", "b" })
        {
            Directory.CreateDirectory(Path.Combine(_root, member));
            Write(member + "/trulic.json", "{}");
            Write(member + "/Rate.trulic", $$"""
                module Test.Rate
                pure Double(n: Integer): Integer {
                  return n * {{(member == "a" ? 1 : 2)}}
                  verify "zero" { (0) == 0 }
                }
                """);
        }
        var report = Json(1, "compile", "--explore-budget", "30");
        var failure = Assert.Single(report.GetProperty("findings").EnumerateArray(), f => f.GetProperty("kind").GetString() == "exploration");
        var args = failure.GetProperty("rerun").GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToArray();
        Assert.Equal("reproduced", Json(0, args).GetProperty("result").GetString());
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
