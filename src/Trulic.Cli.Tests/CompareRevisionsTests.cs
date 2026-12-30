using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trulic.Testing;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class CompareRevisionsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-revisions-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private const string Pay = "Commerce.Orders.Order.Pay";
    private const string Refund = """
        module Orders
        error RefundError { WindowExpired }
        pure Refund(days: Integer): Boolean rejects RefundError {
            return match days <= 30 {
                true => true
                false => reject RefundError.WindowExpired
            } [#Window]
            verify "boundary" {
                (29) == true
                (30) == true [#Window]
                (31) rejects RefundError.WindowExpired
            }
        }
        [#Window]: "How long?" {
            decision "Through day 30."
            date "2026-10-12"
            because "Contract"
        }
        """;

    private string Write(string name, string source)
    {
        var path = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        File.WriteAllText(Path.Combine(path, "trulic.json"), """{"docs":{"formats":["json","markdown"]}}""");
        File.WriteAllText(Path.Combine(path, "Orders.trulic"), source);
        return path;
    }

    private static string Run(string directory, int exit, params string[] args)
    {
        var result = CheckCommandTests.RunIn(directory, args);
        Assert.True(exit == result.Exit, result.Output);
        return result.Output.ReplaceLineEndings("\n").TrimEnd();
    }

    private JsonNode Compare(string target, int exit)
    {
        var result = JsonNode.Parse(Run(_root, exit, "compare", "revisions", "old", "new", target, "--json"))!;
        Assert.Equal(1, (int)result["version"]!);
        if (result["replay"] is { } replay)
        {
            var cases = replay["cases"]!.AsArray();
            Assert.Equal(cases.Count, (int)replay["completed"]!);
            Assert.Equal(cases.Count(c => (bool)c!["changed"]!), (int)replay["changed"]!);
            Assert.Equal(cases.Count, cases.Select(c => (string)c!["input"]!).Distinct().Count());
            Assert.Equal(cases.Count > 0 && replay["skipped"]!.AsArray().Count == 0, (bool)replay["complete"]!);
        }
        return result;
    }

    [Fact]
    public void RemovedApprovedRowStillReplaysAndKeepsItsExpectation()
    {
        var old = Write("old", Refund);
        foreach (var target in new[] { "Orders.Window@Orders:4:5", "Orders.Window@Orders:10:9" })
        {
            string[] args = ["decisions", "review", target, "--reviewer", "River", "--json"];
            var token = JsonNode.Parse(Run(old, 0, args))!["confirmation"]!.GetValue<string>();
            Run(old, 0, [.. args, "--confirm", token]);
        }
        var candidate = Write("new", Refund.Replace("<= 30", "<= 29").Replace("(30) == true [#Window]", ""));
        File.Copy(Path.Combine(old, "Orders.decisions.json"), Path.Combine(candidate, "Orders.decisions.json"));
        Run(old, 0, "compile");
        Run(candidate, 0, "compile");
        var report = Compare("Orders.Refund", 1);
        var day = Assert.Single(report["replay"]!["cases"]!.AsArray(), c => (bool)c!["changed"]!)!;
        Assert.Equal("days = 30", (string?)day["input"]);
        Assert.Equal("""{"kind":"returns","value":"true"}""", day["baseline"]!.ToJsonString());
        Assert.Equal("""{"kind":"rejects","value":"Orders.RefundError.WindowExpired"}""", day["candidate"]!.ToJsonString());
        var row = Assert.Single(day["origins"]!.AsArray(), o => o!["expectation"] is not null)!;
        Assert.Equal("(30) == true", (string?)row["expectation"]);
        Assert.Equal("""["Orders.Window"]""", row["approvals"]!.ToJsonString());
        Assert.Equal("approved", (string?)report["baseline"]!["approvals"]![0]!["status"]);
        Assert.Equal("lost", (string?)report["candidate"]!["approvals"]![0]!["status"]);
        Assert.Equal("needsReview", (string?)report["candidate"]!["reviews"]![0]!["status"]);
        Assert.Equal("lost", (string?)Assert.Single(report["projectEvidence"]!.AsArray())!["finding"]);
        Write("new", Refund.Replace("<= 30", "< 31"));
        var rewrite = Compare("Orders.Refund", 0);
        Assert.Equal("stale", (string?)rewrite["candidate"]!["records"]);
        Assert.Null(rewrite["projectEvidence"]);
        Assert.Equal(0, (int)rewrite["replay"]!["changed"]!);
    }

    [Fact]
    public void OverpaymentComesFromTheBoundaryAndIncludesTheWholeOrder()
    {
        var source = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "examples", "Orders.trulic"));
        Write("old", source);
        Write("new", source.Replace("amount == Total", "amount >= Total"));
        var report = Compare(Pay, 1);
        Assert.Null(report["projectEvidence"]);
        var replay = report["replay"]!;
        Assert.Equal(3, (int)replay["completed"]!);
        Assert.Empty(replay["skipped"]!.AsArray());
        var over = Assert.Single(replay["cases"]!.AsArray(), c => (bool)c!["changed"]!)!;
        const string draft = """Commerce.Orders.Order { Id: "11111111-1111-1111-1111-111111111111", Total: 20.00, DueAt: "2026-03-01T00:00:00Z", Status: Commerce.Orders.OrderStatus.Draft }""";
        Assert.Equal($"initial state = {draft}, amount = 20.01", (string?)over["input"]);
        Assert.Equal("Commerce.Orders.OrderError.InvalidPayment { Expected: 20.00, Received: 20.01 }", (string?)over["baseline"]!["value"]);
        Assert.Equal(draft.Replace("Draft", "Paid"), (string?)over["candidate"]!["value"]);
        Assert.Equal(["baseline", "candidate"], over["origins"]!.AsArray().Select(c => (string)c!["revision"]!));
        Assert.All(over["origins"]!.AsArray(), o => Assert.Null(o!["expectation"]));
        Assert.Equal("""["Changed Commerce.Orders.Order.Pay"]""", report["structuralChanges"]!.ToJsonString());
    }

    [Fact]
    public void LostEvidenceAndWordingDoNotSetTheReplayExit()
    {
        var orders = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "examples", "Orders.trulic")).ReplaceLineEndings("\n");
        const string under = "      Pay(Order.Draft, 19.99) rejects OrderError.InvalidPayment\n";
        // Keep the rejection that starts the history in both revisions.
        var source = orders.Replace(under, under + under.Replace("19.99", "19.98"));
        var old = Write("old", source);
        var candidate = Write("new", source.Replace(under, ""));
        Assert.Null(Compare(Pay, 0)["projectEvidence"]);
        Run(old, 0, "compile");
        Run(candidate, 0, "compile");
        Run(_root, 1, "compare", "old/docs/generated/docs.json", "new/docs/generated/docs.json");
        var report = Compare(Pay, 0);
        var loss = Assert.Single(report["projectEvidence"]!.AsArray())!;
        Assert.Equal("lost", (string?)loss["finding"]);
        Assert.Equal("""  "lifecycle": Pay(Order.Draft, 19.99) rejects OrderError.InvalidPayment   (verified)""", (string?)loss["details"]![1]);
        Assert.Equal(4, (int)report["replay"]!["completed"]!);
        Assert.Equal(0, (int)report["replay"]!["changed"]!);
        Write("new", source.Replace("an unpaid draft", "a draft without payment"));
        var wording = Compare(Pay, 0);
        Assert.Equal("""["Module rationale changed"]""", wording["wordingChanges"]!.ToJsonString());
        Assert.Empty(wording["structuralChanges"]!.AsArray());
    }

    [Theory]
    [InlineData("other: Integer", "Incompatible inputs. Match parameter names and declared types.")]
    [InlineData("days: @Secret Integer", "The comparison would disclose protected evidence.")]
    public void IncompatibleAndProtectedInputsFailWithoutResults(string parameter, string reason)
    {
        const string source = """
            module Orders
            tag Secret propagates redacts
            pure Fee(days: Integer): Integer {
              return 0
              verify "fee" { (12) == 0 }
            }
            """;
        Write("old", source);
        Write("new", source.Replace("days: Integer", parameter));
        var result = Compare("Orders.Fee", 2);
        Assert.Equal(JsonSerializer.Serialize(new { version = 1, error = reason }), result.ToJsonString());
        Assert.Equal("Comparison incomplete. " + reason, Run(_root, 2, "compare", "revisions", "old", "new", "Orders.Fee"));
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public void AConfirmedDifferenceTakesPrecedenceOverSkippedInputs(bool change, int exit)
    {
        const string source = """
            module Orders
            type Day: Integer
              check value >= 0 rejects Negative
              verify "valid" { (-1) rejects Negative
                (1) == 1 }
            pure Fee(day: Day): Boolean {
              return true
              verify "fee" { (0) == true
                (1) == true }
            }
            """;
        Write("old", source);
        var next = source.Replace(">= 0", ">= 1").Replace("(0) == true", "");
        Write("new", change ? next.Replace("true", "false") : next);
        var report = Compare("Orders.Fee", exit)["replay"]!;
        Assert.False((bool)report["complete"]!);
        Assert.Equal("day = 0", (string?)Assert.Single(report["skipped"]!.AsArray())!["input"]);
        Assert.Equal(change ? (int)report["completed"]! : 0, (int)report["changed"]!);
    }

    [Fact]
    public void ReorderedArgumentsShareOneCaseWithBothExpectationsAndTheCaller()
    {
        const string old = """
            module Orders
            pure Fee(a: Boolean, b: Boolean): Boolean {
                return a && !b
                verify "fee" { (a: true, b: false) == true }
            }
            pure Checkout(): Boolean {
                return Fee(a: true, b: false)
                verify "checkout" { () == true }
            }
            """;
        Write("old", old);
        Write("new", old.Replace("a: Boolean, b: Boolean", "b: Boolean, a: Boolean")
            .Replace("a && !b", "a && b").Replace("== true", "== false"));
        var result = Compare("Orders.Fee", 1);
        Assert.Equal("""["Orders.Checkout"]""", result["baseline"]!["directCallers"]!.ToJsonString());
        var replay = result["replay"]!;
        Assert.Equal(4, (int)replay["completed"]!);
        Assert.Equal(2, (int)replay["changed"]!);
        var item = Assert.Single(replay["cases"]!.AsArray(), c => (string?)c!["input"] == "a = true, b = false")!;
        Assert.Equal(["(a: true, b: false) == true", "(a: true, b: false) == false"],
            item["origins"]!.AsArray().Select(c => (string?)c!["expectation"]).OfType<string>());
    }
}
