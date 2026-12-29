using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Xunit;
using static Trulic.Compiler.Docs.DocApprovalStatus;

namespace Trulic.Verification.Tests;

public sealed class DecisionApprovalTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private const string Settlement = """

        [#Window]: "How long can a customer claim a refund?" {
            decision "Through day 14."
            date "2026-12-12"
            because "The contract includes the last day."
        }
        """;

    private static readonly string Refund = """
        module Refunds
        pure Eligible(days: Integer): Boolean {
            return days <= 14 [#Window]
            verify "refund window" {
                (13) == true [#Window]
                (14) == true [#Window]
                (15) == false [#Window]
            }
        }
        """.ReplaceLineEndings("\n") + Settlement.ReplaceLineEndings("\n");

    private string PathOfReview => Path.Combine(_root, "Refunds.decisions.json");

    private VerifyRun Run(string source)
    {
        var path = Path.Combine(_root, "Refunds.trulic");
        File.WriteAllText(path, source);
        var run = VerifyRunner.RunParsed([ParsedSource.Parse(path, source)], _root, config: null, configDirectory: _root, proofClaimSink: null,
            CancellationToken.None, reviewFiles: File.Exists(PathOfReview) ? [PathOfReview] : []);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        return run;
    }

    /// <summary>Approves each target of the source, as the review command records it.</summary>
    private void Approve(string source, Func<DecisionComparison, bool>? which = null)
    {
        var run = Run(source);
        var file = new ReviewFile(1, []).WithReviews([.. run.DecisionReviews.Where(which ?? (_ => true)).Select(r =>
            run.Ledger.Reviewed(r, "River", new DateOnly(2026, 12, 13)))], run.Ledger);
        File.WriteAllText(PathOfReview, JsonSerializer.Serialize(file, ReviewFile.Options));
    }

    private static DocSystem Docs(VerifyRun run) => DocSystemBuilder.Build(run.Modules, run.Analysis).System;

    private static DocDecisionExample[] Examples(VerifyRun run) =>
        [.. Assert.Single(Docs(run).Decisions).Targets.Where(t => t.Example is not null).Select(t => t.Example!)];

    private static string[] Codes(VerifyRun run) =>
        [.. run.Diagnostics.Select(d => d.Code).Where(c => c.StartsWith("TRULIC40", StringComparison.Ordinal)).Order()];

    [Fact]
    public void TheAgreedCaseStaysVisibleInEveryFormatWhenItsRuleAndExampleChange()
    {
        Approve(Refund);
        var run = Run(Refund.Replace("<= 14", "< 14").Replace("(14) == true", "(14) == false"));
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
        var system = Docs(run);
        var log = DocumentationMarkdownEmitter.EmitDecisions(system)!;
        Assert.Equal("""
            # Decision log

            ## Decision records

            <a id="/decision/Refunds.Window"></a>

            ### How long can a customer claim a refund?

            `Refunds.Window` · Refunds (10,2) · Needs review — The rule changed. An example lost its approval.

            - **Decision** Through day 14.
            - **Date** 2026-12-12
            - **Because** The contract includes the last day.

            - [Eligible · return statement](Refunds.md#/target/3-5) · Refunds (3,5) · Needs review — The rule changed.
            - [Eligible · verify row](Refunds.md#/target/5-9) · Refunds (5,9) · Approved (one example)
              - Current: `Eligible(13) == true`
              - Result: agrees with the rule _[verified]_ — returned `true`
            - [Eligible · verify row](Refunds.md#/target/6-9) · Refunds (6,9) · Approval lost (one example) — The specification changed. The result changed.
              - Approved: `Eligible(14) == true`
              - Current: `Eligible(14) == false`
              - Result: agrees with the rule _[verified]_ — returned `false`
            - [Eligible · verify row](Refunds.md#/target/7-9) · Refunds (7,9) · Approved (one example)
              - Current: `Eligible(15) == false`
              - Result: agrees with the rule _[verified]_ — returned `false`


            """.ReplaceLineEndings("\n"), log);

        var page = DocumentationMarkdownEmitter.Emit(system, system.Modules.Single());
        var row = Assert.Single(page.Split('\n'), line => line.Contains("id=\"/target/6-9\"", StringComparison.Ordinal));
        Assert.EndsWith(" · Approval lost (one example) — The specification changed. The result changed. Approved: `Eligible(14) == true`", row, StringComparison.Ordinal);

        var html = DocumentationHtmlEmitter.Emit(system, [new("decisions", "Decision log", log, null),
            .. DocumentationMarkdownEmitter.ModulePages(system, "mark")], "", "mark");
        Assert.Contains("<li>Approved: <code>Eligible(14) == true</code></li>", html, StringComparison.Ordinal);
        Assert.Contains("<li>Current: <code>Eligible(14) == false</code></li>", html, StringComparison.Ordinal);

        using var json = JsonDocument.Parse(DocumentationJsonEmitter.Emit(system));
        var decision = Assert.Single(json.RootElement.GetProperty("decisions").EnumerateArray());
        Assert.False(decision.TryGetProperty("missingExpectation", out _));
        Assert.Equal("""{"scope":"one example","result":{"kind":"verified"},"execution":"returned","approval":{"status":"lost","reasons":["The specification changed.","The result changed."],"text":"Eligible(14) == true"},"text":"Eligible(14) == false","observed":"false"}""",
            JsonSerializer.Serialize(decision.GetProperty("targets")[2].GetProperty("example"), Compact));

        var warning = Assert.Single(run.Diagnostics, d => d.Code == DiagnosticCodes.DecisionApprovalLost);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal("Decision #Refunds.Window. Approval lost. The specification changed. The result changed. Approved: Eligible(14) == true.", warning.Message);
    }

    private static readonly JsonSerializerOptions Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Theory]
    [InlineData("same", "Approved Approved Approved", "")]
    [InlineData("title", "Approved Approved Approved", "")]
    [InlineData("equivalent rule", "Approved Approved Approved", "TRULIC4028")]
    [InlineData("answer", "Approved Approved Approved", "TRULIC4028 TRULIC4028 TRULIC4028 TRULIC4028")]
    [InlineData("rule", "Approved Unconfirmed Approved", "TRULIC4028 TRULIC4029")]
    [InlineData("expectation", "Approved Lost Approved", "TRULIC4029 TRULIC4031")]
    [InlineData("input", "Approved Lost Approved", "TRULIC4031")]
    public void OnlyAChangeToTheExampleEndsItsApproval(string edit, string approvals, string codes)
    {
        Approve(Refund);
        var run = Run(edit switch
        {
            "title" => Refund.Replace("\"refund window\"", "\"window\""),
            "equivalent rule" => Refund.Replace("days <= 14", "days < 15"),
            "answer" => Refund.Replace("Through day 14.", "Up to and including day 14."),
            "rule" => Refund.Replace("<= 14", "< 14"),
            "expectation" => Refund.Replace("(14) == true", "(14) == false"),
            "input" => Refund.Replace("(14) == true", "(12) == true"),
            _ => Refund,
        });
        Assert.Equal(approvals, string.Join(" ", Examples(run).Select(e => e.Approval.Status)));
        Assert.Equal(codes, string.Join(" ", Codes(run)));
        Assert.Equal(["Eligible(13) == true", "Eligible(14) == true", "Eligible(15) == false"], Examples(run).Select(e => e.Approval.Text));
        Assert.Empty(Assert.Single(Docs(run).Decisions).LostApprovals);
        if (codes.Contains("4029", StringComparison.Ordinal))
            Assert.False(run.DecisionReviews.Single(r => r.Evidence is { Failed: true }).Eligible);
    }

    [Theory]
    [InlineData("removal", "No current example matches it.")]
    [InlineData("detachment", "No current example matches it.")]
    [InlineData("reopening", "The question is open again.")]
    [InlineData("ambiguity", "The match with the current examples is ambiguous.")]
    public void AnApprovedCaseWithoutACurrentExampleKeepsItsText(string edit, string reason)
    {
        var source = Refund.Replace("        (15) == false [#Window]\n", "").Replace("(13) == true [#Window]", "(13) == true");
        Approve(source);
        var run = Run(edit switch
        {
            "removal" => source.Replace("        (14) == true [#Window]\n", ""),
            "detachment" => source.Replace("(14) == true [#Window]", "(14) == true"),
            "reopening" => source[..source.IndexOf("[#Window]:", StringComparison.Ordinal)] + "[#Window]: \"How long can a customer claim a refund?\"",
            _ => source.Replace("(14) == true [#Window]", "(11) == true [#Window]\n        (12) == true [#Window]"),
        });
        var system = Docs(run);
        var decision = Assert.Single(system.Decisions);
        Assert.Equal([new DocLostApproval(reason) { Text = "Eligible(14) == true" }], decision.LostApprovals);
        Assert.Null(decision.MissingExpectation);
        Assert.Contains($"- **Approval lost** — {reason} No current result.\n  - Approved: `Eligible(14) == true`\n",
            DocumentationMarkdownEmitter.EmitDecisions(system)!, StringComparison.Ordinal);
        Assert.Contains(run.Diagnostics, d => d.Code == DiagnosticCodes.DecisionApprovalLost &&
            d.Message == $"Decision #Refunds.Window. Approval lost. {reason} Approved: Eligible(14) == true.");
        if (edit != "reopening") Assert.Contains("An example lost its approval.", decision.Review!.Reasons);
    }

    [Fact]
    public void ANewTitleKeepsTheApprovalOfABlockAndAClaim()
    {
        var source = Refund.Replace("== false [#Window]", "== false").Replace("== true [#Window]", "== true").Replace("\"refund window\" {", "\"refund window\" [#Window] {")
            .Replace("verify \"refund", "verify \"early days\" forall (days) where days < 10 [#Window] { (days) == true }\n    verify \"refund");
        Approve(source);
        var run = Run(source.Replace("early days", "first days").Replace("refund window", "late claims"));
        Assert.Equal([Approved, Approved], Examples(run).Select(e => e.Approval.Status));
        Assert.Empty(Codes(run));
        var changed = Run(source.Replace("(14) == true", "(12) == true").Replace("days < 10", "days < 9"));
        Assert.Equal([Lost, Lost], Examples(changed).Select(e => e.Approval.Status));
    }

    [Theory]
    [InlineData("renamed", true)]
    [InlineData("renamed and edited", false)]
    [InlineData("another function", false)]
    public void AnApprovalFollowsOnlyARenamedFunction(string edit, bool kept)
    {
        var source = Refund + "\npure Exchange(days: Integer): Boolean {\n    return days <= 30\n    verify \"exchange\" {\n        (14) == true\n        (31) == false\n    }\n}";
        Approve(source);
        var start = source.IndexOf("pure Eligible", StringComparison.Ordinal);
        var run = Run(edit switch
        {
            "renamed" => source.Replace("Eligible", "Refundable"),
            "renamed and edited" => source.Replace("Eligible", "Refundable").Replace("days <= 14", "days < 15"),
            _ => source.Remove(start, source.IndexOf("[#Window]:", StringComparison.Ordinal) - start).Replace("days <= 30", "days <= 30 [#Window]")
                .Replace("        (14) == true\n", "        (14) == true [#Window]\n"),
        });
        Assert.All(Examples(run), e => Assert.Equal(kept ? Approved : NotApproved, e.Approval.Status));
        Assert.Equal(kept ? 0 : 3, Assert.Single(Docs(run).Decisions).LostApprovals.Count);
    }

    [Theory]
    [InlineData("days <= 14")]
    [InlineData("days <= 30")]
    public void AnEqualExampleElsewhereDoesNotTakeAnApproval(string before)
    {
        const string rule = "(days: Integer): Boolean {\n    return days <= 14\n    verify \"window\" { (14) == true [#Window] }\n}\n";
        Approve("module Refunds\npure Refund" + rule + "pure Exchange" + rule.Replace("days <= 14", before) + Settlement, r => r.Target.Example!.Text == "Refund(14) == true");
        var run = Run("module Refunds\npure Exchange" + rule + Settlement);
        Assert.Equal(NotApproved, Assert.Single(Examples(run)).Approval.Status);
        Assert.Equal("Refund(14) == true", Assert.Single(Assert.Single(Docs(run).Decisions).LostApprovals).Text);

        const string blocks = """
            module Refunds
            pure Refund(days: Integer): Boolean {
                return days <= 14
                verify "first" [#Window] { (14) == true }
                verify "second" [#Window] { (14) == true }
                verify "third" { (13) == true }
            }
            """;
        Approve(blocks + Settlement, r => r.Target.Owner.Location.Line == 4);
        Assert.Equal([Approved, NotApproved], Examples(Run(blocks.Replace("first", "last day") + Settlement)).Select(e => e.Approval.Status));
        run = Run(blocks.Replace("\"first\" [#Window]", "\"first\"").Replace("\"third\"", "\"third\" [#Window]") + Settlement);
        Assert.DoesNotContain(Examples(run), e => e.Approval.Status == Approved);
        Assert.Contains(DiagnosticCodes.DecisionApprovalLost, Codes(run));
    }

    [Theory]
    [InlineData("a new title", true)]
    [InlineData("the marker moves", false)]
    [InlineData("the marker moves and the title changes", false)]
    [InlineData("the approved block goes", false)]
    public void AnEqualBlockWithoutAMarkerDoesNotTakeAnApproval(string edit, bool kept)
    {
        const string source = """
            module Refunds
            pure Refund(days: Integer): Boolean {
                return days <= 14
                verify "first" [#Window] { (14) == true }
                verify "second" { (14) == true }
            }
            """;
        const string first = "    verify \"first\" [#Window] { (14) == true }\n";
        Approve(source + Settlement);
        var moved = source.Replace("\"second\"", "\"second\" [#Window]");
        var run = Run(edit switch
        {
            "a new title" => source.Replace("first", "last day"),
            "the marker moves" => moved.Replace("\"first\" [#Window]", "\"first\""),
            "the marker moves and the title changes" => moved.Replace("\"first\" [#Window]", "\"first\"").Replace("second", "third"),
            _ => moved.Replace(first, ""),
        } + Settlement);
        Assert.Equal(kept ? Approved : NotApproved, Assert.Single(Examples(run)).Approval.Status);
        Assert.Equal(kept ? 0 : 1, Assert.Single(Docs(run).Decisions).LostApprovals.Count);
    }

    [Theory]
    [InlineData(true, "Approved Approved")]
    [InlineData(false, "NotApproved Lost")]
    public void ARenamedFunctionKeepsItsEqualBlocksApart(bool both, string approvals)
    {
        const string source = """
            module Refunds
            pure Refund(days: Integer): Boolean {
                return days <= 14
                verify "first" [#Window] { (14) == true }
                verify "second" [#Window] { (14) == true }
                verify "third" { (13) == true }
            }
            """;
        Approve(source + Settlement, r => both || r.Target.Owner.Location.Line == 4);
        var renamed = source.Replace("Refund(", "Accept(");
        var run = Run((both ? renamed : renamed.Replace("\"first\" [#Window]", "\"first\"").Replace("\"third\"", "\"third\" [#Window]")) + Settlement);
        Assert.Equal(approvals, string.Join(" ", Examples(run).Select(e => e.Approval.Status)));
    }

    [Theory]
    [InlineData("amount: Integer, tip: Integer", "tip: Integer, amount: Integer", false)]
    [InlineData("amount: Integer, tip: Integer", "extra: Integer, paid: Integer", false)]
    [InlineData("amount: Integer, tip: Integer", "paid: Integer, tip: Integer", true)]
    public void AParameterThatMovesEndsTheApprovalOfAnExample(string from, string to, bool kept)
    {
        const string source = """
            module Refunds
            pure Positive(amount: Integer, tip: Integer): Boolean {
                return true
                verify "sum" { (20, 5) == true [#Window] }
                verify "all" forall (n: Integer, m: Integer) where n > m [#Window] { (n, m) == true }
            }
            union Status { Draft, Paid }
            entity Order {
                Id: Integer
                Status: Status
                transitions on Status {
                    init Draft
                    Pay(amount: Integer, tip: Integer): Draft => Paid
                    verify "pay" { Pay(Order.Draft, 20, 5) is { Status: Status.Paid } [#Window] }
                }
                example Draft { Id: 1, Status: Status.Draft }
            }
            """;
        Approve(source + Settlement);
        Assert.All(Examples(Run(source.Replace(from, to) + Settlement)), e =>
        {
            Assert.Equal(kept ? Approved : Lost, e.Approval.Status);
            Assert.Equal(kept ? [] : ["The parameters changed."], e.Approval.Reasons);
        });
    }

    [Theory]
    [InlineData("Pay(amount: Integer, fee: Integer, extra: Integer)", "Pay(fee: Integer, amount: Integer, extra: Integer)", "Lost Approved")]
    [InlineData("Pay(note: String, code: String)", "Pay(code: String, note: String)", "Lost Approved")]
    [InlineData("Settle(amount: Integer, tip: Integer)", "Settle(tip: Integer, amount: Integer)", "Approved Lost")]
    [InlineData("Pay(note: String, code: String)", "Pay(note: String, key: String)", "Approved Approved")]
    [InlineData("init Draft\n        Pay", "init Draft\n        Pay(a: Integer, b: Integer, c: Integer, d: Integer): Draft => Paid\n        Pay", "Approved Approved")]
    public void ASwapInACommandEndsTheApprovalOfAnExampleThatNamesIt(string from, string to, string approvals)
    {
        var source = """
            module Refunds
            union Status { Draft, Paid, Sent, Done }
            entity Order {
                Id: Integer
                Status: Status
                transitions on Status {
                    init Draft
                    Pay(amount: Integer, tip: Integer): Draft => Paid
                    Pay(note: String, code: String): Paid => Sent
                    Pay(amount: Integer, fee: Integer, extra: Integer): Sent => Done
                    verify "pay" [#Window] {
                        Pay(Order.Draft, 7, 8) is { Status: Status.Paid }
                        Pay(Order.Paid, "a", "b") is { Status: Status.Sent }
                        Pay(Order.Sent, 20, 5, 1) is { Status: Status.Done }
                    }
                }
                example Draft { Id: 1, Status: Status.Draft }
                example Paid { Id: 1, Status: Status.Paid }
                example Sent { Id: 1, Status: Status.Sent }
            }
            error BillError { WrongAmount }
            union BillStatus {
                Open
                Settled
                transitions {
                    init Open
                    Settle: Open => Settled
                    verify "settle" { Settle(Open) == Settled }
                }
            }
            shape Bill {
                Status: BillStatus
                transitions on Status {
                    Settle(amount: Integer, tip: Integer)
                        check amount > 0 rejects BillError.WrongAmount
                    verify "bill" {
                        Settle(Bill { Status: BillStatus.Open }, 20, 25) is { Status: BillStatus.Settled } [#Window]
                        Settle(Bill { Status: BillStatus.Open }, 0, 0) rejects BillError.WrongAmount
                    }
                }
            }
            """.ReplaceLineEndings("\n");
        Assert.Contains(from, source, StringComparison.Ordinal);
        Approve(source + Settlement);
        Assert.Equal(approvals, string.Join(" ", Examples(Run(source.Replace(from, to) + Settlement)).Select(e => e.Approval.Status)));
    }

    [Fact]
    public void AnEditedExampleDoesNotBlameTheParameters()
    {
        const string source = "module Refunds\npure Positive(amount: Integer, tip: Integer): Boolean {\n    return true\n    verify \"sum\" { (20, 5) == true [#Window] }\n}\n";
        Approve(source + Settlement);
        var run = Run(source.Replace("tip: Integer", "tip: Integer, fee: Integer").Replace("(20, 5)", "(20, 5, 1)") + Settlement);
        Assert.Equal(["The specification changed.", "The inputs changed."], Assert.Single(Examples(run)).Approval.Reasons);
    }

    [Fact]
    public void ARepeatedParameterNameInAMarkedExampleGetsItsDiagnostic()
    {
        const string source = """
            module Refunds
            pure Fits(days: Integer, days: Integer): Boolean {
                return days <= 14
                verify "lab" { (12) == true [#Window] }
            }
            union Status { Draft, Paid }
            entity Order {
                Id: Integer
                Status: Status
                transitions on Status {
                    init Draft
                    Pay(amount: Integer, amount: Integer): Draft => Paid
                    verify "pay" { Pay(Order.Draft, 20, 5) is { Status: Status.Paid } [#Window] }
                }
                example Draft { Id: 1, Status: Status.Draft }
            }
            """;
        var path = Path.Combine(_root, "Refunds.trulic");
        var run = VerifyRunner.RunParsed([ParsedSource.Parse(path, source + Settlement)], _root, config: null, configDirectory: _root,
            proofClaimSink: null, CancellationToken.None, reviewFiles: []);
        Assert.Equal([2, 12], run.Diagnostics.Where(d => d.Code == "TRULIC2003").Select(d => d.Location.Line).Order());
    }

    [Fact]
    public void ARemovedExampleFollowsTheNewNameOfItsDecision()
    {
        Approve(Refund);
        var run = Run(Refund.Replace("(14) == true [#Window]", "(14) == true").Replace("#Window", "#Limit"));
        var decision = Assert.Single(Docs(run).Decisions);
        Assert.Equal(DocReviewStatus.NeedsReview, decision.Review!.Status);
        Assert.Equal("Eligible(14) == true", Assert.Single(decision.LostApprovals).Text);
        Assert.Contains(run.Diagnostics, d => d.Message == "Decision #Refunds.Limit. Approval lost. No current example matches it. Approved: Eligible(14) == true.");
    }

    [Fact]
    public void ADeletedCaseKeepsItsOwnApprovalWhenAnotherExampleCouldTakeIt()
    {
        const string order = """
            module Refunds
            shape Order {
                Id: Integer
                example Small [#Window] { Id: 1 }
                example Large [#Window] { Id: 2 }
            }
            """;
        Approve(order + Settlement);
        var run = Run(order.Replace("Id: 1", "Id: 3").Replace("    example Large [#Window] { Id: 2 }\n", "") + Settlement);
        Assert.Equal((Lost, "Order.Small { Id: 1 }"), Assert.Single(Examples(run).Select(e => (e.Approval.Status, e.Approval.Text))));
        Assert.Equal("Order.Large { Id: 2 }", Assert.Single(Assert.Single(Docs(run).Decisions).LostApprovals).Text);

        var blocks = Refund.Replace("== true [#Window]", "== true").Replace("(15) == false [#Window]", "(15) == false").Replace("(14) == true", "(14) == true [#Window]");
        blocks = blocks.Replace("verify \"refund window\"", "verify \"other\" { (14) != false [#Window] }\n    verify \"refund window\"");
        Approve(blocks, r => r.Target.Example?.Text != "Eligible(14) != false");
        run = Run(blocks.Replace("(14) == true [#Window]", "(14) == true"));
        Assert.Equal(NotApproved, Assert.Single(Examples(run)).Approval.Status);
        Assert.Equal("Eligible(14) == true", Assert.Single(Assert.Single(Docs(run).Decisions).LostApprovals).Text);
    }

    [Fact]
    public void AnUnavailableReferenceStaysUnconfirmedBesideALostApproval()
    {
        var memo = Path.Combine(_root, "memo.txt");
        File.WriteAllText(memo, "Day 14 counts.");
        var source = Refund.Replace("because \"", "reference \"memo.txt\"\n    because \"");
        Approve(source);
        using var held = File.Open(memo, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var run = Run(source.Replace("<= 14", "< 14").Replace("(14) == true", "(14) == false"));
        Assert.Contains("Approval lost (one example) — The specification changed. The result changed. · Unconfirmed — A reference is unavailable.",
            DocumentationMarkdownEmitter.EmitDecisions(Docs(run))!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("block")]
    [InlineData("history")]
    [InlineData("claim")]
    [InlineData("filter")]
    [InlineData("named example")]
    public void AProtectedRowWithholdsTheTextOfItsBlockHistoryOrClaim(string kind)
    {
        const string key = "tag Secret redacts\n@Secret\nconst Pin: Integer = 8193761\npure Echo(n: Integer): Integer {\n    return n\n";
        var source = "module Refunds\n" + kind switch
        {
            "block" => key + "    verify \"echo\" [#Window] {\n        (1) == 1\n        (Pin) == 8193761\n    }\n}",
            "claim" => key + "    verify \"echo\" { (1) == 1 }\n    verify \"claim\" forall (n: Integer) where n > 0 && n < 9 [#Window] { (Pin) == 8193761 }\n}",
            "filter" => key + "    verify \"echo\" { (1) == 1 }\n    verify \"claim\" forall (n: Integer) where n == 8193761 && n == Pin [#Window] { (n) == n }\n}",
            "named example" => key.Replace("pure", "shape Box {\n    Value: Integer\n    example Closed { Value: Pin }\n}\npure") + "    verify \"echo\" [#Window] { (Box.Closed.Value) == 8193761 }\n}",
            _ => """
                tag Secret redacts
                union Status { Draft, Paid, Sent }
                entity Order {
                    Id: Integer
                    Status: Status
                    transitions on Status {
                        init Draft
                        Pay: Draft => Paid
                        Send: Paid => Sent
                        verify "history" {
                            Pay(Order.Draft) is { Status: Status.Paid }
                            and Pin() == 8193761
                            then Send() is { Status: Status.Sent } [#Window]
                        }
                    }
                    example Draft { Id: 1, Status: Status.Draft }
                }
                pure Pin(order: Order): @Secret Integer {
                    return 8193761
                    verify "pin" { (Order.Draft) == 8193761 }
                }
                """,
        } + Settlement;
        Approve(source);
        var run = Run(source);
        Assert.False(Assert.Single(Docs(run).Decisions).Restricted);
        var example = Assert.Single(Examples(run));
        Assert.Equal((Approved, null), (example.Approval.Status, example.Text));
        foreach (var output in new[] { File.ReadAllText(PathOfReview), DocumentationMarkdownEmitter.EmitDecisions(Docs(run))!,
            JsonSerializer.Serialize(Docs(run).Decisions) })
            Assert.DoesNotContain("8193761", output, StringComparison.Ordinal);
        if (kind == "block")
            Assert.Contains("  - Current:\n    - `Echo(1) == 1` _[verified]_ — returned `1`\n    - Text not available _[verified]_ — returned a value\n",
                DocumentationMarkdownEmitter.EmitDecisions(Docs(run)), StringComparison.Ordinal);
    }

    [Fact]
    public void AnEditedCaseFindsItsOwnApprovalWhenAnApprovedPeerIsGone()
    {
        Approve(Refund);
        var run = Run(Refund.Replace("<= 14", "< 14").Replace("        (13) == true [#Window]\n", "").Replace("(14) == true", "(14) == false"));
        Assert.Equal([(Lost, "Eligible(14) == true"), (Approved, "Eligible(15) == false")],
            Examples(run).Select(e => (e.Approval.Status, e.Approval.Text)));
        Assert.Equal("Eligible(13) == true", Assert.Single(Assert.Single(Docs(run).Decisions).LostApprovals).Text);
    }

    [Theory]
    [InlineData("nothing", true)]
    [InlineData("decision", false)]
    [InlineData("subject", false)]
    [InlineData("removed subject", false)]
    [InlineData("removed decision", false)]
    public void ApprovedTextStaysOutOfEveryOutputOnceItsExampleIsProtected(string protection, bool shown)
    {
        var source = Refund.Replace("pure Eligible", "tag Secret redacts\npure Eligible") + """

            pure Kept(n: Integer): Integer { return n; verify "kept" { (1) == 1 [#Window] } }
            pure Other(n: Integer): Integer { return n; verify "other" { (1) == 1 } }
            """;
        Approve(source);
        Assert.Contains("Eligible(14) == true", File.ReadAllText(PathOfReview), StringComparison.Ordinal);
        var edited = source.Replace("(14) == true [#Window]", "(12) == true [#Window]");
        var start = source.IndexOf("pure Eligible", StringComparison.Ordinal);
        var end = source.IndexOf("\n[#Window]:", StringComparison.Ordinal);
        var gone = source[..start] + source[(end + 1)..];
        var run = Run(protection switch
        {
            "nothing" => gone,
            "decision" => edited.Replace("[#Window]:", "@Secret\n[#Window]:"),
            "subject" => edited.Replace("days: Integer", "days: @Secret Integer"),
            "removed subject" => gone.Replace("Other(n: Integer", "Other(n: @Secret Integer"),
            _ => source[..end].Replace(" [#Window]", ""),
        });
        var system = Docs(run);
        var log = DocumentationMarkdownEmitter.EmitDecisions(system) ?? "";
        // The page of a module can still show a public row that nothing links to the decision.
        foreach (var output in new[] { log, DocumentationJsonEmitter.Emit(system with { Modules = [] }), string.Join("\n", run.Diagnostics.Select(d => d.Message)) })
            Assert.Equal(shown, output.Contains("Eligible(14)", StringComparison.Ordinal));
        Assert.Contains(DiagnosticCodes.DecisionApprovalLost, Codes(run));
    }

    [Theory]
    [InlineData("nothing", true)]
    [InlineData("helper", false)]
    [InlineData("renamed helper", false)]
    [InlineData("constant", false)]
    [InlineData("input moved to another function", false)]
    [InlineData("rule that reads a protected constant", false)]
    public void ApprovedTextIsWithheldOnceTheTagsProtectAnotherPlace(string protection, bool shown)
    {
        const string source = """
            module Refunds
            tag Secret redacts
            @Secret
            const Key: Integer = 5
            const Pin: Integer = 8193761
            pure Read(pin: Integer): Integer {
                return pin > 0 ? 17 : 0
                verify "read" {
                    (9) == 17
                    (0) == 0
                }
            }
            pure Echo(n: Integer): Integer {
                return n
                verify "echo" {
                    (Read(8193761)) == 17 [#Window]
                    (Pin) == 8193761 [#Window]
                }
            }
            """;
        Approve(source + Settlement);
        var edited = source.Replace("(Read(8193761)) == 17", "(17) == 17").Replace("(Pin) == 8193761", "(3) == 3");
        var run = Run(protection switch
        {
            "helper" => edited.Replace("pin: Integer", "pin: @Secret Integer"),
            "renamed helper" => edited.Replace("Read(pin: Integer", "Fetch(pin: @Secret Integer"),
            "constant" => edited.Replace("const Pin", "@Secret\nconst Pin"),
            "input moved to another function" => edited + "\npure Check(code: @Secret Integer): Integer { return 1; verify \"check\" { (1) == 1 } }",
            "rule that reads a protected constant" => edited.Replace("pin > 0", "pin > Key"),
            _ => edited,
        } + Settlement);
        var lost = Assert.Single(Docs(run).Decisions);
        Assert.Equal(DocReviewStatus.NeedsReview, lost.Review!.Status);
        Assert.Equal(2, lost.Targets.Count(t => t.Example!.Approval.Status == Lost));
        var output = DocumentationMarkdownEmitter.EmitDecisions(Docs(run))! + string.Join("\n", run.Diagnostics.Select(d => d.Message));
        Assert.Equal(shown, output.Contains("8193761", StringComparison.Ordinal));
        Assert.Equal(!shown, output.Contains("The approved text is not available.", StringComparison.Ordinal));
    }

    [Fact]
    public void ADecisionNeedsReviewWhenTrulicWithholdsALostApproval()
    {
        var source = Refund.Replace("(14) == true [#Window]", "(14) == true") + "\ntag Secret redacts\npure Pin(n: Integer): Integer { return 1; verify \"pin\" { (1) == 1 } }"
            + "\npure Kept(n: Integer): Integer { return n; verify \"kept\" { (1) == 1 [#Window] } }";
        Approve(source);
        var start = source.IndexOf("pure Eligible", StringComparison.Ordinal);
        var run = Run(source.Remove(start, source.IndexOf("[#Window]:", StringComparison.Ordinal) - start).Replace("Pin(n: ", "Pin(n: @Secret "));
        var decision = Assert.Single(Docs(run).Decisions);
        Assert.Equal((DocReviewStatus.NeedsReview, "An example lost its approval."), (decision.Review!.Status, Assert.Single(decision.Review.Reasons)));
        Assert.Equal([null, null], decision.LostApprovals.Select(lost => lost.Text));
        Assert.Contains("- **Approval lost** — No current example matches it. No current result.\n  - The approved text is not available.\n",
            DocumentationMarkdownEmitter.EmitDecisions(Docs(run))!, StringComparison.Ordinal);
    }

    [Fact]
    public void AProtectedExampleLeavesNoTextInTheReviewFile()
    {
        Approve(Refund.Replace("pure Eligible(days: Integer)", "tag Secret redacts\npure Eligible(days: @Secret Integer)"));
        var saved = File.ReadAllText(PathOfReview);
        Assert.DoesNotContain("Eligible", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("\"example\":", saved, StringComparison.Ordinal);
    }

    [Fact]
    public void AReviewWithoutTextStillFindsALostApproval()
    {
        var file = new ReviewFile(1, [.. Run(Refund).DecisionReviews.Select(r => new ReviewedTarget(r.Current, "River", new DateOnly(2026, 12, 13)))]);
        File.WriteAllText(PathOfReview, JsonSerializer.Serialize(file, ReviewFile.Options));
        var run = Run(Refund.Replace("<= 14", "< 14").Replace("(14) == true", "(14) == false"));
        Assert.Equal([Approved, Lost, Approved], Examples(run).Select(e => e.Approval.Status));
        Assert.Contains("  - The approved text is not available.\n  - Current: `Eligible(14) == false`\n",
            DocumentationMarkdownEmitter.EmitDecisions(Docs(run))!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "Eligible(14) == true")]
    [InlineData(1, " ")]
    public void ReviewTextMustBelongToAnExample(int target, string text)
    {
        Approve(Refund);
        var file = ReviewFile.Read(PathOfReview);
        file.Reviews[target] = file.Reviews[target] with { Example = text };
        File.WriteAllText(PathOfReview, JsonSerializer.Serialize(file, ReviewFile.Options));
        File.WriteAllText(Path.Combine(_root, "Refunds.trulic"), Refund);
        var run = VerifyRunner.RunFiles([Path.Combine(_root, "Refunds.trulic")], cacheRoot: _root, configDirectory: _root);
        Assert.Contains(run.Diagnostics, d => d.Code == DiagnosticCodes.InvalidDecisionReview);
        Assert.All(Examples(run), e => Assert.Equal(NotApproved, e.Approval.Status));
    }

    [Fact]
    public void AMissingExpectationAnUnavailableResultAndADisagreementStayDistinct()
    {
        var unlinked = Docs(Run(Refund.Replace("== true [#Window]", "== true").Replace("== false [#Window]", "== false")));
        Assert.True(Assert.Single(unlinked.Decisions).MissingExpectation);
        Assert.Contains("\n- No linked example states the expected result.\n", DocumentationMarkdownEmitter.EmitDecisions(unlinked)!, StringComparison.Ordinal);

        var open = Docs(Run(Refund[..Refund.IndexOf("[#Window]:", StringComparison.Ordinal)] + "[#Window]: \"How long?\""));
        Assert.Null(Assert.Single(open.Decisions).MissingExpectation);

        Approve(Refund);
        var run = Run(Refund.Replace("<= 14", "< 14"));
        var failed = Examples(run)[1];
        Assert.IsType<ClaimResult.Failed>(failed.Result);
        Assert.Equal((DocExecution.Returned, "false"), (failed.Execution, failed.Observed));
        Assert.Contains("  - Result: disagrees with the rule _[failed]_ — returned `false`\n",
            DocumentationMarkdownEmitter.EmitDecisions(Docs(run))!, StringComparison.Ordinal);

        run = Run(Refund);
        DecisionReviews.Compare(run.Analysis!, run.ModuleFiles, _root, [], _ => { });
        Assert.All(Examples(run), e => Assert.Equal((Unconfirmed, DocExecution.Unknown), (e.Approval.Status, e.Execution)));
        Assert.Equal(3, DocumentationMarkdownEmitter.EmitDecisions(Docs(run))!.Split("  - Result: not available _[").Length - 1);
    }

    [Fact]
    public void AnApprovalStatesTheTextAndTheScopeOfEachKindOfExample()
    {
        var run = Run("""
            module Refunds
            type Days: Integer
              check value >= 0 rejects Negative
              verify "days" {
                (-1) rejects Negative [#Window]
                (0) == 0
              }

            union Status { Draft, Paid, Sent }
            entity Order {
                Id: Integer
                Status: Status
                transitions on Status {
                    init Draft
                    Pay: Draft => Paid
                    Send: Paid => Sent
                    verify "row" {
                        Pay(Order {
                            Id: 1

                            Status: Status.Draft
                        }) is { Status: Status.Paid } [#Window]
                    }
                    verify "history" {
                        Pay(Order.Draft) is { Status: Status.Paid }
                        then Send is { Status: Status.Sent } [#Window]
                    }
                }
                example Draft [#Window] { Id: 1, Status: Status.Draft }
            }

            pure Double(n: Integer): Integer {
                return n * 2
                verify "block" [#Window] {
                    (1) == 2
                    (n: 2) == 4
                }
                verify "claim" forall (n) where n > 0 && n < 100 [#Window] { (n) == n + n }
                verify "assertions" forall (n: Integer) where n > 0 && n < 100 {
                    (n) == n + n [#Window]
                }
            }
            """ + Settlement);
        const string paid = "returned Order { Id = 1, Status = Paid }", sent = "returned Order { Id = 1, Status = Sent }";
        Assert.Equal<(string, string?, string?)>([
            ("one example", "Days(-1) rejects Negative", null),
            ("one example", "Pay(Order { Id: 1, Status: Status.Draft }) is { Status: Status.Paid }", paid),
            ("a history of 2 steps", "Pay(Order.Draft) is { Status: Status.Paid }\nthen Send() is { Status: Status.Sent }", sent),
            ("one named example", "Order.Draft { Id: 1, Status: Status.Draft }", null),
            ("a block of 2 examples", "Double(1) == 2\nDouble(n: 2) == 4", null),
            ("every input of the claim", "forall (n) where n > 0 && n < 100: Double(n) == n + n", null),
            ("every input of the claim", "forall (n: Integer) where n > 0 && n < 100: Double(n) == n + n", null),
        ], Examples(run).Select(e => (e.Scope, e.Text, e.OutcomeText())));
        Assert.Contains("  - Current:\n    - `Double(1) == 2` _[verified]_ — returned `2`\n    - `Double(n: 2) == 4` _[verified]_ — returned `4`\n"
            + "  - Result: agrees with the rule _[verified]_\n",
            DocumentationMarkdownEmitter.EmitDecisions(Docs(run))!, StringComparison.Ordinal);
    }
}
