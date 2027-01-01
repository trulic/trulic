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

    private static void Approve(string directory, string target)
    {
        string[] args = ["decisions", "review", target, "--reviewer", "River", "--json"];
        var token = JsonNode.Parse(Run(directory, 0, args))!["confirmation"]!.GetValue<string>();
        Run(directory, 0, [.. args, "--confirm", token]);
    }

    [Fact]
    public void ReplayUsesTheSameMembersWhenTheOrderOfCasesChanges()
    {
        const string source = """
            module Orders
            union Color { Red, Blue }
            pure Colors(xs: Set<Color>): List<Color> {
                return xs.Values
                verify "both" { (Set<Color> { Color.Red, Color.Blue }) == [Color.Red, Color.Blue] }
            }
            """;
        Write("old", source);
        Write("new", source.Replace("Red, Blue", "Blue, Red").Replace("[Color.Red, Color.Blue]", "[Color.Blue, Color.Red]"));
        var replay = Compare("Orders.Colors", 1)["replay"]!;
        var example = Assert.Single(replay["cases"]!.AsArray())!;
        Assert.Equal("xs = Set<Color> { Orders.Color.Red, Orders.Color.Blue }", (string?)example["input"]);
        Assert.Equal("[Orders.Color.Red, Orders.Color.Blue]", (string?)example["baseline"]!["value"]);
        Assert.Equal("[Orders.Color.Blue, Orders.Color.Red]", (string?)example["candidate"]!["value"]);
    }

    [Fact]
    public void ReplayKeepsSetsDistinctFromLists()
    {
        const string source = """
            module Orders
            pure Grants(xs: Set<String>): Set<String> {
                return xs.add("a")
                verify "grant" { (Set<String> { "b", "b" }) == Set<String> { "a", "b" } }
            }
            """;
        Write("old", source);
        Write("new", source.Replace("\"a\"", "\"c\""));
        var replay = Compare("Orders.Grants", 1)["replay"]!;
        var example = Assert.Single(replay["cases"]!.AsArray())!;
        Assert.Equal("""xs = Set<String> { "b" }""", (string?)example["input"]);
        Assert.Equal("""Set<String> { "a", "b" }""", (string?)example["baseline"]!["value"]);
        Assert.Equal("""Set<String> { "b", "c" }""", (string?)example["candidate"]!["value"]);
    }

    [Fact]
    public void ThePaymentApprovalDoesNotApplyToShipping()
    {
        var orders = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "examples", "Orders.trulic")).ReplaceLineEndings("\n")
            .Replace("rejects OrderError.InvalidPayment\n", "rejects OrderError.InvalidPayment [#Payment]\n");
        var source = orders + """

            [#Payment]: "Pay?" {
              decision "Exact."
              date "2026-10-12"
              because "Contract"
            }
            """;
        var old = Write("old", source);
        Write("new", source);
        Approve(old, "Commerce.Orders.Payment@Commerce.Orders:55:7");
        Run(old, 0, "compile");
        Assert.Single(Compare(Pay, 0)["baseline"]!["approvals"]!.AsArray());
        var ship = Compare("Commerce.Orders.Order.Ship", 0)["baseline"]!;
        Assert.Empty(ship["approvals"]!.AsArray());
        Assert.Empty(ship["reviews"]!.AsArray());
    }

    [Fact]
    public void ASharedDecisionKeepsTheLostApprovalWhenTheLastRefundTargetGoesAway()
    {
        var source = Refund.Replace("} [#Window]", "}") + """

            pure Exchange(days: Integer): Boolean {
                return true [#Window]
                verify "exchange" {
                    (29) == true
                    (30) == true [#Window]
                }
            }
            """;
        var old = Write("old", source);
        Approve(old, "Orders.Window@Orders:10:9");
        Approve(old, "Orders.Window@Orders:23:9");
        var candidate = Write("new", source.Replace("(30) == true [#Window]", "").Replace("<= 30", "<= 29"));
        File.Copy(Path.Combine(old, "Orders.decisions.json"), Path.Combine(candidate, "Orders.decisions.json"));
        Run(old, 0, "compile");
        Run(candidate, 0, "compile");
        var after = Compare("Orders.Refund", 1)["candidate"]!;
        var lost = Assert.Single(after["approvals"]!.AsArray())!;
        Assert.Equal("lost", (string?)lost["status"]);
        Assert.Equal("Refund(30) == true", (string?)lost["expectation"]);
        Assert.Equal("Orders.Window", (string?)Assert.Single(after["reviews"]!.AsArray())!["decision"]);
    }

    [Fact]
    public void AnUnsupportedTransitionReportsTheEvaluatorLimit()
    {
        const string source = """
            module Orders
            union State { Draft, Paid }
            shape Order<T> {
              Status: State
              Value: T
              transitions on Status {
                init Draft
                Pay: Draft => Paid
              }
            }
            """;
        Write("old", source);
        Write("new", source);
        var error = Compare("Orders.Order.Pay", 2);
        Assert.Equal("Choose a non-generic transition without creation, delegation, capabilities or events.", (string?)error["error"]);
    }

    [Fact]
    public void RemovedApprovedRowStillReplaysAndKeepsItsExpectation()
    {
        var old = Write("old", Refund);
        foreach (var target in new[] { "Orders.Window@Orders:4:5", "Orders.Window@Orders:10:9" })
            Approve(old, target);
        var candidate = Write("new", Refund.Replace("<= 30", "<= 29").Replace("(30) == true [#Window]", ""));
        File.Copy(Path.Combine(old, "Orders.decisions.json"), Path.Combine(candidate, "Orders.decisions.json"));
        Run(candidate, 0, "compile");
        var oneReport = Compare("Orders.Refund", 1);
        Assert.Equal("absent", (string?)oneReport["baseline"]!["records"]);
        var loss = Assert.Single(oneReport["candidate"]!["approvals"]!.AsArray())!;
        Assert.Equal("lost", (string?)loss["status"]);
        Assert.Equal("Refund(30) == true", (string?)loss["expectation"]);
        Run(old, 0, "compile");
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

    [Fact]
    public void ReorderingTheOrderFieldsPreservesBothTheInputAndTheReturnedOrder()
    {
        var orders = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "examples", "Orders.trulic")).ReplaceLineEndings("\n");
        Write("old", orders);
        Write("new", orders.Replace("Total: Money\n  DueAt: Instant", "DueAt: Instant\n  Total: Money"));
        var replay = Compare(Pay, 0)["replay"]!;
        Assert.Equal(3, (int)replay["completed"]!);
        Assert.Equal(0, (int)replay["changed"]!);
    }

    [Fact]
    public void ReplayChecksTheHeldRecordInsideATypeCase()
    {
        const string source = """
            module Orders
            shape Price { Base: String }
            union Payment(Price, Integer)
            pure Fee(p: Payment): Boolean {
                return match p {
                    Price x => true
                    Integer n => false
                }
                verify "fee" { (1) == false }
            }
            """;
        Write("old", source);
        Write("new", source.Replace("Base: String", "Base: Boolean").Replace("=> true", "=> false"));
        var replay = Compare("Orders.Fee", 2)["replay"]!;
        Assert.NotEmpty(replay["cases"]!.AsArray());
        Assert.All(replay["cases"]!.AsArray(), c => Assert.StartsWith("p = Orders.Payment.Integer(", (string?)c!["input"]));
        var incompatible = replay["skipped"]!.AsArray().Where(c => c!["input"] is not null).ToList();
        Assert.NotEmpty(incompatible);
        Assert.All(incompatible, c => Assert.StartsWith("p = Orders.Payment.Price(", (string?)c!["input"]));
    }

    [Fact]
    public void AnAdditionalRejectionChannelDoesNotChangeTheFirstRejection()
    {
        const string source = """
            module Orders
            error First { Bad }
            error Second { Bad }
            pure Fee(n: Integer): Integer rejects First
              check n != 0 rejects First.Bad
            {
                return n
                verify "fee" {
                    (1) == 1
                    (0) rejects First.Bad
                }
            }
            """;
        Write("old", source);
        Write("new", source.Replace("Integer rejects First", "Integer rejects First | Second")
            .Replace("check n", "check n != -1 rejects Second.Bad\n  check n")
            .Replace("(1) == 1", "(1) == 1\n        (-1) rejects Second.Bad"));
        var replay = Compare("Orders.Fee", 1)["replay"]!;
        var changed = Assert.Single(replay["cases"]!.AsArray(), c => (bool)c!["changed"]!)!;
        Assert.Equal("n = -1", (string?)changed["input"]);
        Assert.Equal("Orders.Second.Bad", (string?)changed["candidate"]!["value"]);
    }

    [Fact]
    public void ReviewWarningsPromotedToErrorsDoNotBlockReplay()
    {
        foreach (var name in new[] { "old", "new" })
            File.WriteAllText(Path.Combine(Write(name, Refund), "trulic.json"), """{"diagnostics":{"TRULIC4028":"error"}}""");
        Assert.True((bool)Compare("Orders.Refund", 0)["replay"]!["complete"]!);
    }

    [Fact]
    public void AddingATypeCaseDoesNotChangeTheExistingNamedCase()
    {
        const string source = """
            module Orders
            shape Card { Id: Integer }
            union Pay { Cash(Amount: Integer) }
            pure DefaultPay(n: Integer): Pay {
                return Pay.Cash { Amount: n }
                verify "pay" { (1) == Pay.Cash { Amount: 1 } }
            }
            """;
        Write("old", source);
        Write("new", source.Replace("union Pay {", "union Pay(Card) {"));
        var replay = Compare("Orders.DefaultPay", 0)["replay"]!;
        Assert.All(replay["cases"]!.AsArray(), c => Assert.Equal(c!["baseline"]!.ToJsonString(), c["candidate"]!.ToJsonString()));
    }

    [Fact]
    public void AUnionPayloadUsesTheNamesInEachDeclaration()
    {
        const string source = """
            module Orders
            enum Bit { On, Off }
            union Payment { Pair(A: Bit, B: Boolean), Other }
            pure Fee(p: Payment): Boolean {
                return p == Payment.Pair { A: Bit.On, B: false }
                verify "fee" { (Payment.Pair { A: Bit.On, B: false }) == true }
            }
            """;
        Write("old", source);
        Write("new", source.Replace("A: Bit, B: Boolean", "B: Boolean, A: Bit")
            .Replace("p == Payment.Pair { A: Bit.On, B: false }", "p == Payment.Pair { A: Bit.Off, B: true }")
            .Replace(") == true", ") == false"));
        var replay = Compare("Orders.Fee", 1)["replay"]!;
        Assert.Equal(5, (int)replay["completed"]!);
        Assert.Equal(2, (int)replay["changed"]!);
        Assert.Empty(replay["skipped"]!.AsArray());
    }

    [Fact]
    public void AnEnumMemberKeepsItsNameWhenItsNumberChanges()
    {
        const string source = """
            module Orders
            enum State { Draft, Paid }
            pure Keep(s: State): State {
                return s
                verify "same" { (State.Draft) == State.Draft }
            }
            """;
        Write("old", source);
        Write("new", source.Replace("{ Draft,", "{ Zero, Draft,"));
        var result = Compare("Orders.Keep", 2)["replay"]!;
        Assert.Equal(2, (int)result["completed"]!);
        Assert.Equal(0, (int)result["changed"]!);
        Assert.Equal("s = Orders.State.Zero", (string?)Assert.Single(result["skipped"]!.AsArray())!["input"]);
    }

    [Fact]
    public void ARemovedExampleReachesTheNewThresholdInTheOtherRevision()
    {
        const string source = """
            module Orders
            union State { Draft, Paid }
            error Payment { Low, High }
            shape Order {
              Status: State
              transitions on Status {
                init Draft
                Pay(amount: Decimal): Draft => Paid
                  check amount >= 20.00 rejects Payment.Low
                verify "pay" {
                  Pay(Order.Draft, 19.00) rejects Payment.Low
                  Pay(Order.Draft, 25.00) is { Status: State.Paid }
                }
              }
              example Draft { Status: State.Draft }
            }
            """;
        Write("old", source);
        Write("new", source.Replace("Pay(Order.Draft, 25.00) is { Status: State.Paid }", "")
            .Replace("rejects Payment.Low\n    verify", "rejects Payment.Low\n      check amount <= 500.00 rejects Payment.High\n    verify"));
        var replay = Compare("Orders.Order.Pay", 1)["replay"]!;
        var changed = Assert.Single(replay["cases"]!.AsArray(), c => (bool)c!["changed"]!)!;
        Assert.EndsWith("amount = 500.01", (string?)changed["input"]);
        Assert.Equal("Orders.Payment.High", (string?)changed["candidate"]!["value"]);
    }

    [Fact]
    public void NoTransitionInputGivesNoVerdictOfAgreement()
    {
        const string source = """
            module Orders
            union State { Draft, Paid }
            shape Order {
              Status: State
              transitions on Status {
                init Draft
                Pay: Draft => Paid
              }
            }
            """;
        Write("old", source);
        Write("new", source);
        var report = Compare("Orders.Order.Pay", 2);
        Assert.Equal(0, (int)report["replay"]!["completed"]!);
        var digest = (string)report["baseline"]!["source"]!;
        Assert.Equal($"""
            Orders.Order.Pay
            0 of 0 completed replays changed. 0 skipped.
            Replay incomplete.
            Impact unknown. No input ran to completion on both revisions.
            Search limit: Evaluator budget: 20,000 steps per call.
            Search limit: baseline: in this transition, try reached comparisons of a parameter with a literal, constant, field or parameter. Try the threshold and one step either side (1 or 0.01).
            Search limit: candidate: in this transition, try reached comparisons of a parameter with a literal, constant, field or parameter. Try the threshold and one step either side (1 or 0.01).
            Baseline {digest}  transition Orders.Order.Pay()
              Build records: absent
            Candidate {digest}  transition Orders.Order.Pay()
              Build records: absent
            Project evidence comparison unavailable.
            """.ReplaceLineEndings("\n"), Run(_root, 2, "compare", "revisions", "old", "new", "Orders.Order.Pay"));
    }

    [Fact]
    public void ATypeCheckFaultOnOneBoundaryDoesNotDiscardOtherDifferences()
    {
        const string source = """
            module Orders
            type Amount: Integer
              check value + 1 > 0 rejects Negative
              verify "valid" { (-1) rejects Negative
                (1) == 1 }
            union State { Draft, Paid }
            error Payment { Bad }
            shape Order {
              Status: State
              transitions on Status {
                init Draft
                Pay(amount: Amount): Draft => Paid
                  check amount < 9223372036854775807 rejects Payment.Bad
                verify "pay" {
                  Pay(Order.Draft, 1) is { Status: State.Paid }
                  Pay(Order.Draft, 2) is { Status: State.Paid }
                }
              }
              example Draft { Status: State.Draft }
            }
            """;
        Write("old", source);
        Write("new", source.Replace("< 9223372036854775807", ">= 2").Replace("1) is { Status: State.Paid }", "1) rejects Payment.Bad"));
        var replay = Compare("Orders.Order.Pay", 1)["replay"]!;
        Assert.Equal(1, (int)replay["changed"]!);
        Assert.Single(replay["skipped"]!.AsArray());
        Write("new", source);
        var same = Compare("Orders.Order.Pay", 2)["replay"]!;
        var fault = Assert.Single(same["skipped"]!.AsArray())!;
        Assert.EndsWith("amount = 9223372036854775807", (string?)fault["input"]);
        Assert.Equal(["baseline", "candidate"], fault["origins"]!.AsArray().Select(c => (string)c!["revision"]!));
    }
}
