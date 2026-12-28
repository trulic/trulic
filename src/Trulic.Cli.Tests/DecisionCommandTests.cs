using System;
using System.IO;
using System.Linq;
using System.Text.Json;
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
        File.WriteAllText(FileName, Source.Replace("[#Window]:", "@Secret\n[#Window]:") + "\nconst Price: Integer = 4 [#\"Price?\"]");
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
