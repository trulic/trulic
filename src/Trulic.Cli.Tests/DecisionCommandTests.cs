using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class DecisionCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private const string Source = """
        module Orders
        pure Refund(days: Integer): Boolean {
            return days <= 14 [#Window]
            verify "boundary" {
                (14) == true [#Window]
                (15) == false
            }
        }
        [#Window]: "How long?" {
            decision "Fourteen days."
            date "2026-10-12"
            because "Contract"
        }
        """;
    private string FileName => Path.Combine(_root, "Orders.trulic");
    private string Reviews => Path.ChangeExtension(FileName, ".decisions.json");

    public DecisionCommandTests()
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
        File.WriteAllText(FileName, Source);
    }

    private JsonElement Run(int exit, params string[] args)
    {
        var result = CheckCommandTests.RunIn(_root, ["decisions", .. args, "--json"]);
        Assert.True(exit == result.Exit, result.Output);
        return JsonSerializer.Deserialize<JsonElement>(result.Output);
    }

    private void Approve(string id)
    {
        string[] command = ["review", id, "--reviewer", "River"];
        var token = Run(0, command).GetProperty("confirmation").GetString()!;
        Run(0, [.. command, "--confirm", token]);
    }

    [Fact]
    public void GuideOverpaymentExampleLosesApprovalWhenTheRuleAndRowChangeTogether()
    {
        const string decision = "Shop.Payment.Overpayment";
        var blocks = GuideCommandTests.Blocks(GuideCommandTests.Guide("decisions").Output);
        var page = Path.Combine(_root, "docs", "generated", "Shop.Payment.md");
        void Build(string source, int expectedExit = 0)
        {
            File.WriteAllText(FileName, source);
            var result = CheckCommandTests.RunIn(_root, "compile");
            Assert.True(result.Exit == expectedExit, result.Output);
        }

        Build(blocks[0]);
        const string replay = "`Accepts(20.01)` returned `false`";
        Assert.Contains(replay, File.ReadAllText(page));
        Assert.Empty(Run(0, "list", "--open").GetProperty("decisions").EnumerateArray());

        var marked = blocks[0].Replace("return amount == 20.00", blocks[1].TrimEnd()) + "\n";
        Build(marked + blocks[2]);
        var open = Assert.Single(Run(0, "list", "--open").GetProperty("decisions").EnumerateArray());
        Assert.Equal(decision, open.GetProperty("id").GetString());
        Assert.Contains(replay, File.ReadAllText(page));

        var settled = marked.Replace("(20.00) == true\n", "(20.00) == true\n        " + blocks[4]) + blocks[3];
        Build(settled);
        Assert.DoesNotContain(replay, File.ReadAllText(page));
        var pending = Assert.Single(Run(0, "list", "--needs-review").GetProperty("decisions").EnumerateArray());
        var selectors = pending.GetProperty("targets").EnumerateArray().Select(t => t.GetProperty("selector").GetString()!).ToArray();
        Assert.Equal([decision + "@Shop.Payment:4:5", decision + "@Shop.Payment:9:9"], selectors);
        Approve(selectors[1]);
        Approve(selectors[0]);
        var current = Run(0, "show", decision).GetProperty("decisions")[0];
        Assert.Equal("Current", current.GetProperty("status").GetString());
        Assert.Equal("Approved", current.GetProperty("targets")[1].GetProperty("example").GetProperty("approval").GetString());

        var minimum = settled.Replace("amount == 20.00", "amount >= 20.00");
        Build(minimum, 1);
        Assert.False(Run(1, "review", selectors[1], "--reviewer", "River").GetProperty("eligible").GetBoolean());
        Build(minimum.Replace("(20.01) == false", "(20.01) == true"));
        var changed = Run(0, "show", decision);
        Assert.Equal(["TRULIC4028", "TRULIC4031"], changed.GetProperty("diagnostics").EnumerateArray().Select(d => d.GetProperty("code").GetString()));
        var example = changed.GetProperty("decisions")[0].GetProperty("targets")[1].GetProperty("example");
        Assert.Equal("Lost", example.GetProperty("approval").GetString());
        Assert.Equal("Accepts(20.01) == false", example.GetProperty("approved").GetString());
        Assert.Equal("Accepts(20.01) == true", example.GetProperty("text").GetString());

        File.WriteAllText(FileName, settled);
        Assert.Empty(Run(0, "check").GetProperty("diagnostics").EnumerateArray());
    }

    [Fact]
    public void SharedOverpaymentDecisionKeepsItsReferencesWhenReopened()
    {
        var blocks = GuideCommandTests.Blocks(GuideCommandTests.Guide("decisions").Output);
        var marked = blocks[0].Replace("return amount == 20.00", blocks[1].TrimEnd()) + "\n";
        var definition = blocks[3].Replace("\n}", "\n" + blocks[5] + "}");
        File.WriteAllText(FileName, marked + definition);
        File.WriteAllText(Path.Combine(_root, "Refunds.trulic"), """
            module Shop.Refunds
            pure RefundExcess(): Boolean {
                return false [#Shop.Payment.Overpayment]
                verify "no credit" { () == false }
            }
            """);
        var policy = Path.Combine(_root, "payment-policy.md");
        File.WriteAllText(policy, "The shop requires exact payment.");
        var shared = Assert.Single(Run(0, "list").GetProperty("decisions").EnumerateArray());
        var targets = shared.GetProperty("targets");
        Assert.Equal(2, targets.GetArrayLength());
        Approve(targets[0].GetProperty("selector").GetString()!);

        var question = blocks[2].TrimEnd() + " {\n" + blocks[5][..blocks[5].IndexOf("consequence", StringComparison.Ordinal)] + "}\n";
        File.WriteAllText(FileName, marked + question);
        var reopened = Run(0, "list", "--open");
        Assert.Equal("Shop.Payment.Overpayment", Assert.Single(reopened.GetProperty("decisions").EnumerateArray()).GetProperty("id").GetString());
        var pending = Assert.Single(reopened.GetProperty("pending").EnumerateArray());
        Assert.Equal("Reopening", pending.GetProperty("changeKind").GetString());
        string[] command = ["acknowledge", pending.GetProperty("selector").GetString()!, "--reviewer", "River", "--reason", "Policy reopened"];
        var token = Run(0, command).GetProperty("confirmation").GetString()!;
        Run(0, [.. command, "--confirm", token]);
        Assert.Empty(Run(0, "list").GetProperty("pending").EnumerateArray());

        File.Delete(policy);
        Assert.Contains("TRULIC2234", CheckCommandTests.RunIn(_root, "compile").Output);
    }

    [Fact]
    public void CheckReusesOnlyFreshObservationsAndCannotApproveAFailedRow()
    {
        File.WriteAllText(FileName, Source.Replace("(15) == false", "(15) == true"));
        var first = Run(0, "check");
        Assert.Equal(0, first.GetProperty("reused").GetInt32());
        var target = first.GetProperty("decisions")[0].GetProperty("targets")[1];
        Assert.True(target.GetProperty("eligible").GetBoolean());
        var row = target.GetProperty("selector").GetString()!;
        Approve(row);
        var saved = File.ReadAllText(Reviews);
        Assert.Equal(1, Run(0, "check").GetProperty("reused").GetInt32());
        File.WriteAllText(FileName, Source.Replace("<= 14", "< 14"));
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"diagnostics":{"TRULIC4028":"error","TRULIC4029":"none"}}""");
        var failed = Run(1, "check");
        Assert.Equal(0, failed.GetProperty("reused").GetInt32());
        Assert.Equal("TRULIC4028", Assert.Single(failed.GetProperty("diagnostics").EnumerateArray()).GetProperty("code").GetString());
        var preview = Run(1, "review", row, "--reviewer", "River");
        Assert.False(preview.GetProperty("eligible").GetBoolean());
        Assert.Contains("Verification failed.", preview.GetProperty("changes")[0].GetString(), StringComparison.Ordinal);
        Run(1, "review", row, "--reviewer", "River", "--confirm", preview.GetProperty("confirmation").GetString()!);
        Assert.Equal(saved, File.ReadAllText(Reviews));
    }

    [Fact]
    public void AFaultInAMarkedNamedExampleBlocksApproval()
    {
        const string example = """
            module Orders
            pure Huge(n: Integer): Integer {
                return n * 9223372036854775807
                verify "huge" { (1) == 9223372036854775807 }
            }
            shape Line {
                Item: Integer
                example Sample [#Window] { Item: Huge(2) }
            }

            """;
        File.WriteAllText(FileName, example + Settlement);
        var preview = Run(1, "review", "Orders.Window", "--reviewer", "River");
        Assert.Contains("Verification failed.", preview.GetProperty("changes")[0].GetString(), StringComparison.Ordinal);
        File.WriteAllText(FileName, example.Replace("Huge(2)", "Huge(1)") + Settlement);
        Approve("Orders.Window");
        Assert.Equal(1, Run(0, "list").GetProperty("total").GetProperty("current").GetInt32());
    }

    private static string Settlement => Source[Source.IndexOf("[#Window]:", StringComparison.Ordinal)..];

    [Fact]
    public void AnUnrelatedExampleDoesNotInvalidateCurrentEvidence()
    {
        var list = Run(0, "list");
        Assert.Equal(0, list.GetProperty("reused").GetInt32());
        File.WriteAllText(FileName, Source.Replace("(15)", "(16)"));
        Assert.Equal(1, Run(0, "check").GetProperty("reused").GetInt32());
    }

    private string Text(int exit, params string[] args)
    {
        var result = CheckCommandTests.RunIn(_root, ["decisions", .. args]);
        Assert.True(exit == result.Exit, result.Output);
        return result.Output.ReplaceLineEndings("\n");
    }

    [Fact]
    public void TheListAndThePreviewShowTheApprovedCaseBesideTheCurrentOne()
    {
        Approve("Orders.Window@Orders:3:5");
        Approve("Orders.Window@Orders:5:9");
        File.WriteAllText(FileName, Source.Replace("<= 14", "< 14").Replace("(14) == true", "(14) == false"));
        Assert.Equal("""
            Orders.Window  NeedsReview  How long?
              Orders:9:2
              decision  Fourteen days.
              date  2026-10-12
              because  Contract
              Orders.Window@Orders:3:5  ReturnStatement Refund  NeedsReview  The rule changed.
              Orders.Window@Orders:5:9  VerifyRow Refund  NeedsReview
                Approval lost (one example). The specification changed. The result changed.
                Approved: Refund(14) == true
                Current:  Refund(14) == false
                Result:   verified, returned false
            1 of 1 decisions, 2 of 2 public targets.
            Warning TRULIC4028  Orders.trulic(3,23) Decision #Orders.Window. Needs review. The rule changed.
            Warning TRULIC4031  Orders.trulic(5,24) Decision #Orders.Window. Approval lost. The specification changed. The result changed. Approved: Refund(14) == true.

            """, Text(0, "show", "Orders.Window"));
        var preview = Text(0, "review", "Orders.Window@Orders:5:9", "--reviewer", "River");
        Assert.Equal("""
            Orders.Window@Orders:5:9
            Question: How long?
            Answer:   Fourteen days.
            Approved: Refund(14) == true
            Current:  Refund(14) == false
            Result:   verified, returned false
            Approval: Approval lost (one example). The specification changed. The result changed.
            Review:   NeedsReview

            """, preview[..preview.IndexOf("Repeat", StringComparison.Ordinal)]);

        File.WriteAllText(FileName, Source.ReplaceLineEndings("\n").Replace("        (14) == true [#Window]\n", ""));
        var pending = Assert.Single(Run(0, "list").GetProperty("pending").EnumerateArray());
        var selector = pending.GetProperty("selector").GetString()!;
        Assert.Equal($$"""{"selector":"{{selector}}","changeKind":"Detachment","decision":"Orders.Window","approved":"Refund(14) == true","reason":"No current example matches it."}""",
            JsonSerializer.Serialize(pending, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Assert.Contains($"""
            {selector}  Detachment requires acknowledgement.
              Orders.Window  Approval lost. No current example matches it. No current result.
              Approved: Refund(14) == true

            """, Text(0, "list"), StringComparison.Ordinal);
        Assert.StartsWith($"{selector} · Detachment\nDecision: Orders.Window\nApproved: Refund(14) == true\n",
            Text(0, "acknowledge", selector, "--reviewer", "River", "--reason", "Contract ended"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("warning", 0)]
    [InlineData("error", 1)]
    [InlineData("none", 0)]
    public void TheProjectSetsTheSeverityOfALostApproval(string severity, int exit)
    {
        Approve("Orders.Window@Orders:3:5");
        Approve("Orders.Window@Orders:5:9");
        File.WriteAllText(Path.Combine(_root, "trulic.json"), $$$"""{"diagnostics":{"TRULIC4028":"none","TRULIC4031":"{{{severity}}}"}}""");
        Assert.Empty(Run(0, "check").GetProperty("diagnostics").EnumerateArray());
        File.WriteAllText(FileName, Source.Replace("(14) == true", "(12) == true"));
        var check = Run(exit, "check");
        Assert.Equal(severity == "none" ? [] : new[] { "TRULIC4031" },
            check.GetProperty("diagnostics").EnumerateArray().Select(d => d.GetProperty("code").GetString()));
        Assert.Equal("Lost", check.GetProperty("decisions")[0].GetProperty("targets")[1].GetProperty("example").GetProperty("approval").GetString());
    }

    [Fact]
    public void ACachedExampleStillStatesItsResult()
    {
        string First() => Run(0, "list").GetProperty("decisions")[0].GetProperty("targets")[1].GetProperty("example").GetRawText();
        var fresh = First();
        Assert.Contains("\"outcome\":\"returned true\"", fresh, StringComparison.Ordinal);
        Assert.Equal(fresh, First());
        Assert.Equal(1, Run(0, "list").GetProperty("reused").GetInt32());
    }

    [Fact]
    public void AFreshPreviewCanBeConfirmedWhenARestrictedDecisionSharesTheRow()
    {
        File.WriteAllText(FileName, Source.Replace("true [#Window]", "true [#Window, #Other]") + "\ntag Secret redacts\n@Secret\n" + Settlement.Replace("Window", "Other"));
        Approve("Orders.Window@Orders:5:9");
        var example = Run(0, "show", "Orders.Window").GetProperty("decisions")[0].GetProperty("targets")[1].GetProperty("example");
        Assert.Equal(("Approved", "returned true"), (example.GetProperty("approval").GetString(), example.GetProperty("outcome").GetString()));
    }

    [Fact]
    public void ACachedRowStatesItsResultOnceItsDecisionIsPublic()
    {
        File.WriteAllText(FileName, Source.Replace("[#Window]:", "tag Secret redacts\n@Secret\n[#Window]:"));
        Run(0, "list");
        File.WriteAllText(FileName, Source);
        Assert.Equal("returned true", Run(0, "show", "Orders.Window").GetProperty("decisions")[0].GetProperty("targets")[1]
            .GetProperty("example").GetProperty("outcome").GetString());
    }

    [Fact]
    public void ARenameAfterAReviewedRuleKeepsTheApprovalOfAnExample()
    {
        Approve("Orders.Window@Orders:5:9");
        Approve("Orders.Window@Orders:3:5");
        var edited = Source.Replace("days <= 14", "days < 15");
        File.WriteAllText(FileName, edited);
        Approve("Orders.Window@Orders:3:5");
        File.WriteAllText(FileName, edited.Replace("Refund", "Accept"));
        Assert.Equal("Current", Run(0, "show", "Orders.Window").GetProperty("decisions")[0].GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("Refund", "Accept", "Current")]
    [InlineData("\"spare\"", "\"extra\"", "NeedsReview")]
    public void AReviewElsewhereKeepsWhatFindsAnApprovedExample(string from, string to, string status)
    {
        const string spare = "    verify \"spare\" { (14) == true }\n";
        var source = Source.ReplaceLineEndings("\n").Replace("[#Window]:", "pure Exchange(days: Integer): Boolean {\n    return days <= 30 [#Window]\n    verify \"exchange\" { (20) == true }\n}\n[#Window]:")
            .Replace("    verify \"boundary\"", spare + "    verify \"boundary\"");
        File.WriteAllText(FileName, source);
        foreach (var target in new[] { "3:5", "6:9", "11:5" }) Approve("Orders.Window@Orders:" + target);
        var edited = source.Replace(from, to);
        File.WriteAllText(FileName, edited.Replace("days <= 30", "days < 31"));
        Approve("Orders.Window@Orders:11:5");
        // The equal block now takes the marker, and the approved block goes.
        if (from != "Refund") edited = edited.Remove(edited.IndexOf("    verify \"boundary\"", StringComparison.Ordinal),
            edited.IndexOf("pure Exchange", StringComparison.Ordinal) - edited.IndexOf("    verify \"boundary\"", StringComparison.Ordinal))
            .Replace("(14) == true }\n", "(14) == true [#Window] }\n}\n");
        File.WriteAllText(FileName, edited.Replace("days <= 30", "days < 31"));
        Assert.Equal(status, Run(0, "show", "Orders.Window").GetProperty("decisions")[0].GetProperty("status").GetString());
    }

    [Fact]
    public void ASwapOfParametersAfterAReviewedRenameEndsTheApproval()
    {
        var source = Source.Replace("(days: Integer)", "(days: Integer, limit: Integer)").Replace("(14)", "(14, 14)").Replace("(15)", "(15, 14)");
        File.WriteAllText(FileName, source);
        Approve("Orders.Window@Orders:3:5");
        Approve("Orders.Window@Orders:5:9");
        var renamed = source.Replace("Refund", "Accept");
        File.WriteAllText(FileName, renamed);
        Approve("Orders.Window@Orders:3:5");
        File.WriteAllText(FileName, renamed.Replace("days: Integer, limit: Integer", "limit: Integer, days: Integer"));
        Assert.Contains("Approval lost (one example). The parameters changed.", Text(0, "show", "Orders.Window"), StringComparison.Ordinal);
    }

    [Fact]
    public void AFunctionThatGetsItsOldNameBackKeepsTheApprovalBesideAnotherReviewFile()
    {
        var source = Source.ReplaceLineEndings("\n").Replace("[#Window]:", "pure Exchange(days: Integer): Boolean {\n    return days <= 30\n    verify \"exchange\" { (20) == true [#Rules.Other] }\n}\n[#Window]:")
            .Replace("module Orders\n", "module Orders\nimport Rules\n");
        File.WriteAllText(FileName, source);
        File.WriteAllText(Path.Combine(_root, "Rules.trulic"), """
            module Rules
            [#Other]: "How long for an exchange?" {
                decision "Thirty days."
                date "2026-10-12"
                because "Contract"
            }
            """);
        Approve("Orders.Window@Orders:6:9");
        Approve("Rules.Other@Orders:12:25");
        File.WriteAllText(FileName, source.Replace("Refund", "Accept"));
        Approve("Orders.Window@Orders:6:9");
        File.WriteAllText(FileName, source);
        Assert.Contains("Approved (one example).", Text(0, "show", "Orders.Window"), StringComparison.Ordinal);
    }

    [Fact]
    public void AMarkedBlockStatesTheResultOfEachRow()
    {
        File.WriteAllText(FileName, Source.Replace("true [#Window]", "true").Replace("\"boundary\" {", "\"boundary\" [#Window] {").Replace("<= 14", "< 14"));
        Assert.Contains("""
              Orders.Window@Orders:4:5  VerifyBlock Refund  NeedsReview  No review for this target. Verification failed.
                Not approved (a block of 2 examples).
                Current:  Refund(14) == true · failed, returned false
                          Refund(15) == false · verified, returned false
                Result:   failed

            """, Text(0, "show", "Orders.Window"), StringComparison.Ordinal);
        Assert.Contains("""[{"text":"Refund(14) == true","result":"failed","outcome":"returned false"},{"text":"Refund(15) == false","result":"verified","outcome":"returned false"}]""",
            Run(0, "show", "Orders.Window").GetProperty("decisions")[0].GetProperty("targets")[1].GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("error")]
    public void NoSettingApprovesAFailedCase(string severity)
    {
        Approve("Orders.Window@Orders:5:9");
        var saved = File.ReadAllText(Reviews);
        File.WriteAllText(Path.Combine(_root, "trulic.json"),
            $$$"""{"diagnostics":{"TRULIC4028":"{{{severity}}}","TRULIC4029":"{{{severity}}}","TRULIC4031":"{{{severity}}}"}}""");
        File.WriteAllText(FileName, Source.Replace("<= 14", "< 14"));
        string[] command = ["review", "Orders.Window@Orders:5:9", "--reviewer", "River"];
        var preview = Run(1, command);
        Assert.False(preview.GetProperty("eligible").GetBoolean());
        Assert.Contains("Current:  Refund(14) == true\nResult:   failed, returned false\nApproval: Approval unconfirmed (one example). Verification failed.",
            preview.GetProperty("changes")[0].GetString(), StringComparison.Ordinal);
        Run(1, [.. command, "--confirm", preview.GetProperty("confirmation").GetString()!]);
        Assert.Equal(saved, File.ReadAllText(Reviews));
    }

    [Fact]
    public void NamespaceChangesRequireFreshObservations()
    {
        Run(0, "list");
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"namespace_prefix":"Shop.V2"}""");
        Assert.Equal(0, Run(0, "check").GetProperty("reused").GetInt32());
    }

    [Fact]
    public void AnUnreviewedRestrictedFailureAppearsUnderBothFilters()
    {
        File.WriteAllText(FileName, Source.Replace("[#Window]:", "tag Secret redacts\n@Secret\n[#Window]:").Replace("(14) == true", "(14) == false"));
        foreach (var filter in new[] { "--unconfirmed", "--needs-review" })
        {
            var list = Run(0, "list", filter);
            Assert.Equal(1, list.GetProperty("filtered").GetProperty("unconfirmed").GetInt32());
            Assert.Equal(1, list.GetProperty("filtered").GetProperty("needsReview").GetInt32());
            Assert.Equal("""{"status":"NeedsReview","restricted":true}""", list.GetProperty("decisions")[0].GetRawText());
        }
    }

    [Fact]
    public void PrivateRowsDiscloseNeitherDiagnosticMultiplicityNorReuse()
    {
        File.WriteAllText(FileName, Source.Replace("[#Window]:", "tag Secret redacts\n@Secret\n[#Window]:").Replace("(15) == false", "(15) == false [#Window]"));
        Run(0, "list");
        var warm = Run(0, "check");
        Assert.Equal(0, warm.GetProperty("reused").GetInt32());
        var diagnostic = Assert.Single(warm.GetProperty("diagnostics").EnumerateArray());
        Assert.False(diagnostic.TryGetProperty("location", out _));
        Approve("Orders.Window@Orders:5:9");
        Approve("Orders.Window@Orders:6:9");
        File.Delete(FileName);
        var removed = Assert.Single(Run(0, "check").GetProperty("diagnostics").EnumerateArray());
        Assert.False(removed.TryGetProperty("location", out _));
    }

    [Fact]
    public void PublicDiagnosticsIdentifyTheExactMarker()
    {
        File.WriteAllText(FileName, Source.Replace("14 [#Window]", "14 [#Missing]"));
        var diagnostic = Run(1, "check").GetProperty("diagnostics")[0];
        Assert.Equal("TRULIC2234", diagnostic.GetProperty("code").GetString());
        Assert.Equal("""{"module":"Orders","line":3,"column":24}""", diagnostic.GetProperty("location").GetRawText());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReviewInAnotherFileIdentifiesAnExistingSubject(bool keepPolicy)
    {
        const string refund = """
            pure Refund(days: Integer): Boolean {
                return days <= 14 [#Rule]
                verify "refund" { (15) == false [#Window] }
            }

            """;
        const string exchange = """
            pure Exchange(days: Integer): Boolean {
                return days <= 14
                verify "exchange" {
                    (14) == true [#Policy.Keep]
                    (15) == false
                }
            }

            """;
        var policy = Path.Combine(_root, "Policy.trulic");
        File.WriteAllText(policy, "module Policy\n" + Settlement.Replace("Window", "Keep"));
        File.WriteAllText(FileName, "module Orders\n" + refund + exchange + Settlement + "\n" + Settlement.Replace("Window", "Rule"));
        Approve("Orders.Window");
        Approve("Orders.Rule");
        Approve("Policy.Keep");

        var changed = exchange.Replace("(15) == false", "(15) == false [#New]");
        if (!keepPolicy)
        {
            File.Delete(policy);
            changed = changed.Replace(" [#Policy.Keep]", "");
        }
        File.WriteAllText(FileName, "module Orders\n" + changed + Settlement.Replace("Window", "New"));
        var result = Run(0, "check");
        var added = result.GetProperty("decisions").EnumerateArray().Single(d => d.GetProperty("id").GetString() == "Orders.New");
        Assert.Equal("NeedsReview", added.GetProperty("status").GetString());
        Assert.Equal(Enumerable.Repeat("Removal", keepPolicy ? 2 : 3),
            result.GetProperty("pending").EnumerateArray().Select(p => p.GetProperty("changeKind").GetString()));
        if (keepPolicy) return;

        var library = Directory.CreateDirectory(Path.Combine(_root, "Lib")).FullName;
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"exclude":["Lib/**"],"references":["./Lib"]}""");
        File.WriteAllText(Path.Combine(library, "trulic.json"), "{}");
        var dependency = Path.Combine(library, "Broken.trulic");
        File.WriteAllText(dependency, "module Broken\nconst Wrong: Integer =");
        var incomplete = Run(1, "check");
        Assert.True(incomplete.GetProperty("incomplete").GetBoolean());
        Assert.Equal(["TRULIC4028", "TRULIC4029"], incomplete.GetProperty("diagnostics").EnumerateArray()
            .Select(d => d.GetProperty("code").GetString()).Order());
        File.WriteAllText(dependency, "module Broken\nconst Value: Integer = 1");

        var policyRemoval = result.GetProperty("pending")[2].GetProperty("selector").GetString()!;
        string[] command = ["acknowledge", policyRemoval, "--reviewer", "Brook", "--reason", "Policy retired"];
        Run(0, [.. command, "--confirm", Run(0, command).GetProperty("confirmation").GetString()!]);
        Assert.Empty(JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.ChangeExtension(policy, ".decisions.json")))
            .GetProperty("reviews").EnumerateArray());
        var after = Run(0, "check");
        Assert.Equal("NeedsReview", after.GetProperty("decisions")[0].GetProperty("status").GetString());
        Assert.Equal(["Removal", "Removal"], after.GetProperty("pending").EnumerateArray().Select(p => p.GetProperty("changeKind").GetString()));
    }

    [Fact]
    public void MovingARuleDoesNotGiveItsPreviousFunctionAnotherReview()
    {
        const string rule = """
            pure Exchange(days: Integer): Boolean {
                return days <= 14 [#Keep]
                verify "exchange" { (15) == false }
            }

            """;
        var definitions = Settlement + "\n" + Settlement.Replace("Window", "Keep");
        File.WriteAllText(FileName, "module Orders\n" + rule +
            rule.Replace("Exchange", "Refund").Replace(" [#Keep]", "").Replace("false", "false [#Window]") + definitions);
        Approve("Orders.Window");
        Approve("Orders.Keep");
        File.WriteAllText(FileName, "module Orders\n" +
            rule.Replace(" [#Keep]", "").Replace("false", "false [#Window]") +
            rule.Replace("Exchange", "Accept").Replace("false", "false [#New]") +
            definitions + "\n" + Settlement.Replace("Window", "New"));
        Assert.Equal("NeedsReview", Run(0, "show", "Orders.Window").GetProperty("decisions")[0].GetProperty("status").GetString());
        Approve("Orders.New");
        var result = Run(0, "check");
        Assert.Equal("NeedsReview", result.GetProperty("decisions").EnumerateArray().Single(d =>
            d.GetProperty("id").GetString() == "Orders.Window").GetProperty("status").GetString());
        Assert.Equal("Detachment", Assert.Single(result.GetProperty("pending").EnumerateArray()).GetProperty("changeKind").GetString());
    }

    [Fact]
    public void RemovingOneOfTwoReturnsPreservesItsReviewUntilAcknowledgement()
    {
        const string source = """
            module Orders
            pure Refund(days: Integer): Boolean {
                if (days < 14) { return true [#Window] }
                return false [#Window]
                verify "boundary" { (14) == false }
            }

            """;
        File.WriteAllText(FileName, source + Settlement);
        var first = Run(0, "list").GetProperty("decisions")[0].GetProperty("targets")[0];
        Approve(first.GetProperty("selector").GetString()!);
        File.WriteAllText(FileName, source.Replace("true [#Window]", "true") + Settlement);
        var pending = Assert.Single(Run(0, "list").GetProperty("pending").EnumerateArray());
        Assert.Equal("Detachment", pending.GetProperty("changeKind").GetString());
    }

    [Fact]
    public void RemovingAMarkedRowCannotTransferItsReviewToAnIdenticalPeer()
    {
        var source = Source.Replace("14 [#Window]", "14").Replace("(15) == false",
            "}\n    verify \"second\" {\n        (14) == true [#Window]");
        File.WriteAllText(FileName, source);
        var targets = Run(0, "list").GetProperty("decisions")[0].GetProperty("targets");
        Approve(targets[0].GetProperty("selector").GetString()!);
        File.WriteAllText(FileName, source.Remove(source.IndexOf(" [#Window]", StringComparison.Ordinal), " [#Window]".Length));
        var list = Run(0, "list");
        Assert.Equal(0, list.GetProperty("total").GetProperty("current").GetInt32());
        Assert.Equal("Detachment", Assert.Single(list.GetProperty("pending").EnumerateArray()).GetProperty("changeKind").GetString());
    }

    [Fact]
    public void IdenticalRowsInSeparateBlocksCanBeReviewedAndRetiredIndividually()
    {
        File.WriteAllText(FileName, Source.Replace("14 [#Window]", "14").Replace("(15) == false",
            "}\n    verify \"second\" {\n        (14) == true [#Window]"));
        var targets = Run(0, "list").GetProperty("decisions")[0].GetProperty("targets");
        foreach (var target in targets.EnumerateArray()) Approve(target.GetProperty("selector").GetString()!);
        Assert.Equal(1, Run(0, "check").GetProperty("total").GetProperty("current").GetInt32());
        File.Delete(FileName);
        var pending = Run(0, "list").GetProperty("pending");
        Assert.Equal(2, pending.EnumerateArray().Select(p => p.GetProperty("selector").GetString()).Distinct().Count());
    }

    [Fact]
    public void AnAmbiguousPairIsNotADetachment()
    {
        var source = Source.Replace("14 [#Window]", "14").Replace("(15) == false", "(15) == false [#Window]");
        File.WriteAllText(FileName, source);
        var targets = Run(0, "list").GetProperty("decisions")[0].GetProperty("targets");
        foreach (var target in targets.EnumerateArray()) Approve(target.GetProperty("selector").GetString()!);
        File.WriteAllText(FileName, source.Replace("(14)", "(13)").Replace("(15)", "(16)"));
        Assert.Empty(Run(0, "list", "--unconfirmed").GetProperty("decisions").EnumerateArray());
        Assert.Equal(["Ambiguous match", "Ambiguous match"], Run(0, "list").GetProperty("pending")
            .EnumerateArray().Select(p => p.GetProperty("changeKind").GetString()));
    }

    [Fact]
    public void DuplicateModulesReturnAnIncompleteReportWithoutDecisionDetails()
    {
        const string example = "module Orders\nconst Limit: Integer = 50 [#\"Open?\"]";
        File.WriteAllText(FileName, example);
        File.WriteAllText(Path.Combine(_root, "Copy.trulic"), example);
        var report = Run(1, "list");
        Assert.True(report.GetProperty("incomplete").GetBoolean());
        Assert.Empty(report.GetProperty("decisions").EnumerateArray());
    }

    [Fact]
    public void PublicPreviewsOmitOtherDecisionsAndUnrelatedDeclarations()
    {
        var source = Source.Replace("14 [#Window]", "14 [#Window, #Internal]") + """

            tag Secret redacts
            @Secret
            [#Internal]: "Restricted text"
            const Other: Integer = 1

            """;
        File.WriteAllText(FileName, source);
        var preview = Run(0, "review", "Orders.Window@Orders:3:5", "--reviewer", "River");
        var changes = preview.GetProperty("changes")[0].GetString()!;
        Assert.DoesNotContain("Internal", changes, StringComparison.Ordinal);
        Assert.DoesNotContain("Other", changes, StringComparison.Ordinal);
        Assert.DoesNotContain("Restricted text", changes, StringComparison.Ordinal);
        Assert.Contains("days <= 14", changes, StringComparison.Ordinal);
    }

    [Fact]
    public void APreviewIncludesTheDomainOfAClaimRow()
    {
        File.WriteAllText(FileName, Source.Replace(" [#Window]", "").Replace("    verify \"boundary\"", """
                verify "all" forall (days) where days >= 100 {
                    (days) == false [#Window]
                }
                verify "boundary"
            """));
        var preview = Run(0, "review", "Orders.Window", "--reviewer", "River");
        Assert.Contains("where days >= 100", preview.GetProperty("changes")[0].GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AcknowledgingOneDetachmentPreservesLaterComparisonsForTheSurvivor()
    {
        const string example = """
            module Orders
            pure Refund(days: Integer): Boolean {
                return days <= 14 [#Window]
                verify "boundary" { (14) == true }
            }
            pure Exchange(days: Integer): Boolean {
                return days <= 30 [#Window]
                verify "boundary" { (30) == true }
            }

            """;
        File.WriteAllText(FileName, example + Settlement);
        var targets = Run(0, "list").GetProperty("decisions")[0].GetProperty("targets");
        foreach (var target in targets.EnumerateArray()) Approve(target.GetProperty("selector").GetString()!);
        var reduced = example.Replace("30 [#Window]", "30") + Settlement;
        File.WriteAllText(FileName, reduced);
        var pending = Assert.Single(Run(0, "list").GetProperty("pending").EnumerateArray());
        string[] command = ["acknowledge", pending.GetProperty("selector").GetString()!, "--reviewer", "River", "--reason", "Separate policy"];
        var token = Run(0, command).GetProperty("confirmation").GetString()!;
        Run(0, [.. command, "--confirm", token]);
        File.WriteAllText(FileName, reduced.Replace("<= 14", "<= 15"));
        var result = Run(0, "list");
        Assert.Empty(result.GetProperty("pending").EnumerateArray());
        Assert.Equal("The rule changed.", Assert.Single(result.GetProperty("decisions")[0].GetProperty("reasons").EnumerateArray()).GetString());
    }

    [Fact]
    public void AddingAnEventHandlerInvalidatesACachedHistory()
    {
        File.WriteAllText(FileName, """
            module Orders
            union PaymentEvent { Captured(OrderId: Integer) }
            union PayState { Authorized, Captured }
            union OrderState { Draft, Paid }
            entity Payment {
                Id: Integer
                Status: PayState
                transitions on Status {
                    Capture: Authorized => Captured emits PaymentEvent.Captured(Id)
                    verify "capture" {
                        Capture(Payment { Id: 1, Status: PayState.Authorized }) is { Status: PayState.Captured }
                          emits [PaymentEvent.Captured(1)]
                          given [Order { Id: 1, Status: OrderState.Draft }]
                          expect [Order { Id: 1, Status: OrderState.Paid }] [#Window]
                    }
                }
            }
            entity Order {
                Id: Integer
                Status: OrderState
                transitions on Status {
                    PaymentEvent by OrderId {
                        Captured: Draft => Paid
                        Captured: _ => unchanged
                    }
                }
            }

            """ + Settlement);
        Approve("Orders.Window");
        Assert.Equal(1, Run(0, "check").GetProperty("reused").GetInt32());
        File.WriteAllText(Path.Combine(_root, "Audits.trulic"), """
            module Audits
            import Orders { PaymentEvent }
            union AuditState { Logged }
            entity Audit(OrderId) {
                OrderId: Integer
                Status: AuditState
                transitions on Status {
                    PaymentEvent by OrderId {
                        Captured: init => Logged
                        Captured: _ => unchanged
                    }
                }
            }
            """);
        var result = Run(0, "check");
        Assert.Equal(0, result.GetProperty("reused").GetInt32());
        Assert.Equal(1, result.GetProperty("total").GetProperty("unconfirmed").GetInt32());
        Assert.False(result.GetProperty("decisions")[0].GetProperty("targets")[0].GetProperty("eligible").GetBoolean());
    }

    [Fact]
    public async Task ARejectedTransitionKeepsItsReviewInAnotherProcess()
    {
        const string source = """
            module Orders
            error PaymentError { WrongAmount }
            union Status { Draft, Paid }
            shape Order {
                Total: Decimal
                State: Status
                transitions on State {
                    Pay(amount: Decimal): Draft => Paid check amount == Total rejects PaymentError.WrongAmount
                    verify "payment" {
                        Pay(Order { Total: 20.00, State: Status.Draft }, 20.00) is { State: Status.Paid }
                        Pay(Order { Total: 20.00, State: Status.Draft }, 20.01) rejects PaymentError.WrongAmount [#Window]
                        Pay(Order { Total: 20.00, State: Status.Paid }, 20.00) rejects NotAllowed
                    }
                }
            }

            """;
        File.WriteAllText(FileName, source + Settlement);
        Approve("Orders.Window");
        // Each process names its generated assembly afresh. The new title makes the row run again.
        File.WriteAllText(FileName, source.Replace("\"payment\"", "\"amounts\"") + Settlement);
        using var process = Process.Start(new ProcessStartInfo("dotnet",
            [typeof(ReviewDecisionCommand).Assembly.Location, "decisions", "list", "--json"])
        { WorkingDirectory = _root, RedirectStandardOutput = true })!;
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var list = JsonSerializer.Deserialize<JsonElement>(await process.StandardOutput.ReadToEndAsync(limit.Token));
        Assert.Equal(0, list.GetProperty("reused").GetInt32());
        Assert.Equal("""{"decisions":1,"publicTargets":1,"open":0,"needsReview":0,"unconfirmed":0,"current":1}""",
            list.GetProperty("total").GetRawText());
    }

    [Fact]
    public void ACorruptReviewFileHasOneFindingAndCannotBeOverwritten()
    {
        File.WriteAllText(Reviews, "broken");
        var check = Run(1, "check");
        Assert.Equal(["TRULIC4030", "TRULIC4028", "TRULIC4028"], check.GetProperty("diagnostics")
            .EnumerateArray().Select(d => d.GetProperty("code").GetString()));
        Run(1, "review", "Orders.Window@Orders:3:5", "--reviewer", "River");
        Assert.Equal("broken", File.ReadAllText(Reviews));
    }

    [Fact]
    public void TheChangedRefundBoundaryNeedsANewPreviewForBothTargets()
    {
        var targets = Run(0, "list").GetProperty("decisions")[0].GetProperty("targets");
        string[] command = ["review", .. targets.EnumerateArray().Select(t => t.GetProperty("selector").GetString()!), "--reviewer", "River"];
        var token = Run(0, command).GetProperty("confirmation").GetString()!;
        Run(0, [.. command, "--confirm", token]);
        var old = Run(0, command).GetProperty("confirmation").GetString()!;
        var saved = File.ReadAllText(Reviews);
        File.WriteAllText(FileName, Source.Replace("<= 14", "< 14").Replace("(14) == true", "(14) == false"));
        Run(1, [.. command, "--confirm", old]);
        var preview = Run(0, command);
        var changes = preview.GetProperty("changes");
        Assert.Contains("The rule changed.", changes[0].GetString(), StringComparison.Ordinal);
        Assert.Contains("The specification changed. The result changed.", changes[1].GetString(), StringComparison.Ordinal);
        Assert.Equal(saved, File.ReadAllText(Reviews));
        Assert.Contains("\"example\": \"Refund(14) == true\"", saved, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Reopening")]
    [InlineData("Detachment")]
    [InlineData("Removal")]
    public void AcknowledgementRequiresAReasonAndRetainsOtherReviews(string change)
    {
        var targets = Run(0, "list").GetProperty("decisions")[0].GetProperty("targets");
        foreach (var target in targets.EnumerateArray()) Approve(target.GetProperty("selector").GetString()!);
        var saved = File.ReadAllText(Reviews);
        if (change == "Removal") File.Delete(FileName);
        else File.WriteAllText(FileName, change == "Reopening" ? Source[..Source.IndexOf(" {", Source.IndexOf("How long?", StringComparison.Ordinal), StringComparison.Ordinal)]
            : Source.Replace("<= 14 [#Window]", "<= 14"));
        var pending = Run(0, "check").GetProperty("pending");
        Assert.Equal(change == "Detachment" ? 1 : 2, pending.GetArrayLength());
        Assert.Equal(change, pending[0].GetProperty("changeKind").GetString());
        string[] select = ["acknowledge", pending[0].GetProperty("selector").GetString()!, "--reviewer", "River"];
        Run(1, select);
        string[] command = [.. select, "--reason", "Policy retired"];
        var token = Run(0, command).GetProperty("confirmation").GetString()!;
        Assert.Equal(saved, File.ReadAllText(Reviews));
        Run(0, [.. command, "--confirm", token]);
        Assert.Equal(pending.GetArrayLength() - 1, Run(0, "check").GetProperty("pending").GetArrayLength());
        var updated = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Reviews));
        Assert.Single(updated.GetProperty("reviews").EnumerateArray());
        Assert.Equal("Policy retired", updated.GetProperty("lastAcknowledgement").GetProperty("reason").GetString());
    }

    [Fact]
    public void TheListSeparatesRestrictedRecordsFromPublicTargetCounts()
    {
        File.WriteAllText(FileName, Source.Replace("[#Window]:", "tag Secret redacts\n@Secret\n[#Window]:") + "\nconst Price: Integer = 4 [#\"Price?\"]");
        var list = Run(0, "list", "--open");
        Assert.Equal(2, list.GetProperty("total").GetProperty("decisions").GetInt32());
        Assert.Equal(1, list.GetProperty("filtered").GetProperty("decisions").GetInt32());
        Assert.Equal(1, list.GetProperty("total").GetProperty("publicTargets").GetInt32());
        var restricted = Run(0, "list", "--needs-review");
        Assert.Equal("""{"status":"NeedsReview","restricted":true}""", restricted.GetProperty("decisions")[0].GetRawText());
        Assert.DoesNotContain("Window", restricted.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Fourteen", restricted.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public void SamplesRequireExplicitConsent()
    {
        File.WriteAllText(Path.Combine(_root, "Lib.trulic"), """
            module Probe.Lib
            pure Twice(n: Integer): Integer {
                return n + n
                verify "one case" { (2) == 4 }
            }
            """);
        File.WriteAllText(FileName, """
            module Orders
            import Probe.Lib
            pure Double(n: Integer): Integer {
                return n * 2
                verify "one case" { (2) == 4 }
                verify "matches" forall (n) where n >= 0 && n <= 100 [#Window] {
                    (n) == Probe.Lib.Twice(n)
                }
            }

            """ + Source[Source.IndexOf("[#Window]:", StringComparison.Ordinal)..]);
        string[] command = ["review", "Orders.Window", "--reviewer", "River"];
        var preview = Run(0, command);
        Assert.True(preview.GetProperty("sampled").GetBoolean());
        string[] confirmed = [.. command, "--confirm", preview.GetProperty("confirmation").GetString()!];
        Run(1, confirmed);
        Assert.False(File.Exists(Reviews));
        Run(0, [.. confirmed, "--accept-sampled"]);
        Assert.Equal(1, Run(0, "list").GetProperty("total").GetProperty("current").GetInt32());
        File.WriteAllText(FileName, File.ReadAllText(FileName).Replace("\"matches\"", "\"equivalent\""));
        Assert.Equal(1, Run(0, "list").GetProperty("total").GetProperty("current").GetInt32());
    }

    [Theory]
    [InlineData("Refund", "Accept", false)]
    [InlineData("Refund", "Accept", true)]
    [InlineData("Window", "Limit", false)]
    public void ReviewingOneTargetAfterARenamePreservesTheOtherReview(string from, string to, bool separate)
    {
        var source = Source.Replace("days <= 14", "days <= Last") + "\nconst Last: Integer = 14";
        File.WriteAllText(FileName, source);
        if (separate)
        {
            source = source.Replace("true [#Window]", "true [#Policy.Keep]");
            File.WriteAllText(Path.Combine(_root, "Policy.trulic"), "module Policy\n" + Settlement.Replace("Window", "Keep"));
            File.WriteAllText(FileName, source);
        }
        Approve("Orders.Window@Orders:3:5");
        Approve(separate ? "Policy.Keep" : "Orders.Window@Orders:5:9");
        File.WriteAllText(FileName, source.Replace(from, to).Replace("Integer = 14", "Integer = 7 + 7"));
        var id = "Orders.Window".Replace(from, to);
        var selector = id + "@Orders:3:5";
        string[] command = ["review", selector, "--reviewer", "Brook"];
        var token = Run(0, command).GetProperty("confirmation").GetString()!;
        Run(0, [.. command, "--confirm", token]);
        var result = Run(0, "check");
        Assert.Empty(result.GetProperty("pending").EnumerateArray());
        Assert.Equal(["Current", "Current"], result.GetProperty("decisions").EnumerateArray()
            .SelectMany(d => d.GetProperty("targets").EnumerateArray()).Select(t => t.GetProperty("status").GetString()));
        var path = separate ? Path.Combine(_root, "Policy.decisions.json") : Reviews;
        var entries = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(path)).GetProperty("reviews");
        Assert.Single(entries.EnumerateArray(), r => r.GetProperty("reviewer").GetString() == "River");
    }

    [Fact]
    public void RenamingADecisionLeavesAnotherModulesRemovalAlone()
    {
        var original = Source.Replace("true [#Window]", "true");
        File.WriteAllText(FileName, original);
        Approve("Orders.Window");
        var billing = original.Replace("module Orders", "module Billing");
        File.WriteAllText(FileName, billing);
        Approve("Billing.Window");
        var pending = Assert.Single(Run(0, "check").GetProperty("pending").EnumerateArray());
        Assert.Equal("Removal", pending.GetProperty("changeKind").GetString());
        File.WriteAllText(FileName, billing.Replace("Window", "Limit"));
        Approve("Billing.Limit");
        Assert.Equal(pending.GetRawText(), Assert.Single(Run(0, "check").GetProperty("pending").EnumerateArray()).GetRawText());
    }

    [Fact]
    public void ADetachedPeerFollowsTheRenamedDecisionUntilAcknowledgement()
    {
        var source = Source.Replace("(15) == false", "(15) == false [#Window]");
        File.WriteAllText(FileName, source);
        foreach (var target in Run(0, "list").GetProperty("decisions")[0].GetProperty("targets").EnumerateArray())
            Approve(target.GetProperty("selector").GetString()!);
        var reduced = Source.Replace("Window", "Limit").Replace("days <= 14", "days < 15");
        File.WriteAllText(FileName, reduced);
        Approve("Orders.Limit@Orders:3:5");
        var pending = Assert.Single(Run(0, "check").GetProperty("pending").EnumerateArray());
        Assert.Equal("Detachment", pending.GetProperty("changeKind").GetString());
        string[] command = ["acknowledge", pending.GetProperty("selector").GetString()!, "--reviewer", "Brook", "--reason", "Separate policy"];
        Run(0, [.. command, "--confirm", Run(0, command).GetProperty("confirmation").GetString()!]);
        File.WriteAllText(FileName, reduced.Replace("(14)", "(13)"));
        var result = Run(0, "check");
        Assert.Empty(result.GetProperty("pending").EnumerateArray());
        Assert.Equal(["The specification changed.", "The inputs changed."], result.GetProperty("decisions")[0]
            .GetProperty("targets")[1].GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));
    }

    [Fact]
    public void AReadOnlyReviewFileLeavesBothFilesUnchanged()
    {
        var policy = Path.Combine(_root, "Policy.trulic");
        var source = Source.Replace("true [#Window]", "true [#Policy.Keep]").Replace("days <= 14", "days <= Last") + "\nconst Last: Integer = 14";
        File.WriteAllText(policy, "module Policy\n" + Settlement.Replace("Window", "Keep"));
        File.WriteAllText(FileName, source);
        Approve("Orders.Window");
        Approve("Policy.Keep");
        File.WriteAllText(FileName, source.Replace("Refund", "Accept").Replace("Integer = 14", "Integer = 7 + 7"));
        var second = Path.ChangeExtension(policy, ".decisions.json");
        var firstBytes = File.ReadAllBytes(Reviews);
        var secondBytes = File.ReadAllBytes(second);
        string[] command = ["review", "Orders.Window", "--reviewer", "Brook"];
        var token = Run(0, command).GetProperty("confirmation").GetString()!;
        File.SetAttributes(second, FileAttributes.ReadOnly);
        try
        {
            var result = Run(1, [.. command, "--confirm", token]);
            Assert.Equal("Could not read or write the project files.", result.GetProperty("error").GetString());
            Assert.Equal(firstBytes, File.ReadAllBytes(Reviews));
            Assert.Equal(secondBytes, File.ReadAllBytes(second));
        }
        finally { File.SetAttributes(second, FileAttributes.Normal); }
        Run(0, [.. command, "--confirm", token]);
        Assert.Equal(2, Run(0, "check").GetProperty("total").GetProperty("current").GetInt32());
    }

    [Fact]
    public void OnlyTheSelectedTargetAdvances()
    {
        var list = Run(0, "list");
        var entry = Assert.Single(list.GetProperty("decisions").EnumerateArray());
        var targets = entry.GetProperty("targets");
        Assert.Equal(2, targets.GetArrayLength());
        Assert.False(File.Exists(Reviews));
        Approve(targets[0].GetProperty("selector").GetString()!);
        var saved = File.ReadAllText(Reviews);
        Assert.DoesNotContain("Fourteen", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("Window", saved, StringComparison.Ordinal);
        var show = Run(0, "show", "Orders.Window").GetProperty("decisions")[0];
        Assert.Equal(["Current", "NeedsReview"], show.GetProperty("targets").EnumerateArray()
            .Select(t => t.GetProperty("status").GetString()));
        Assert.Equal(saved, File.ReadAllText(Reviews));
        Assert.Equal(Source, File.ReadAllText(FileName));
    }
}
