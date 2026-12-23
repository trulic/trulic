using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Internal;
using Xunit;

namespace Trulic.Verification.Tests.Docs;

/// <summary>
/// Pins #1740 (per-source-state citations on shared multi-source transition arrows without altering outcome
/// obligations) and #1767 (living documentation revision/stale-evidence detection, lifecycle creation vs
/// restoration, reachability, action-by-field effects, assumed vs demonstrated starts, and redaction).
/// </summary>
public sealed class LivingDocsAndPerSourceCitationsTests
{
    private const string Fees = """
        module Shop.Fees
        pure Fee(weight: Integer): Integer
        {
          return weight >= 20 ? 9 : 5

          verify "rates" {
            (10) == 5
            (20) == 5
            (30) == 9
          }
        }
        """;

    [Fact]
    public void MixedBlockCitesOnlyItsOwnResults()
    {
        var run = RunSingleModule(Fees);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));
        var claims = DocClaimStatusMap.Build(run.Modules, run.Results);
        var system = DocSystemBuilder.Build(run.Modules, run.Analysis, run: new DocRunFacts
        {
            EvidenceRevision = DocSystemBuilder.SourceDigest(run.Modules),
            Claims = claims,
        }).System;
        using var json = JsonDocument.Parse(DocumentationJsonEmitter.Emit(system));
        var block = json.RootElement.GetProperty("modules")[0].GetProperty("functions")[0].GetProperty("verifications")[0];
        Assert.Equal("failed", block.GetProperty("result").GetProperty("kind").GetString());
        var module = system.Modules.Single();
        var md = DocumentationMarkdownEmitter.Emit(system, module);
        Assert.Equal(new[]
        {
            "  - `10` == 5 _[verified]_ — returned `5`",
            "  - <a id=\"/functions/Fee/verify/1/row/2\"></a>`20` == 5 _[failed]_ — returned `9`",
            "  - `30` == 9 _[verified]_ — returned `9`",
        }, md.Split('\n').Where(l => l.Contains("— returned", StringComparison.Ordinal)));
        var marked = DocumentationMarkdownEmitter.Emit(system, module, "MARK");
        var html = DocumentationHtmlEmitter.Emit(system, [new HtmlDocPage("m-0", module.Name, marked, module.Name)], "", "MARK");
        Assert.Equal(new[] { "verified", "failed", "verified" },
            System.Text.RegularExpressions.Regex.Matches(html, "class=\"badge (\\w+)\">\\w+</span> — returned")
                .Select(match => match.Groups[1].Value));
        var rows = block.GetProperty("assertions").EnumerateArray().Select(a => a.GetProperty("example")).ToList();
        Assert.Equal(["verified", "failed", "verified"], rows.Select(r => r.GetProperty("result").GetProperty("kind").GetString()));
        Assert.Equal(["5", "9", "9"], rows.Select(r => r.GetProperty("observed").GetProperty("text").GetString()));
        Assert.Equal(["Fee_rates_Case1", "Fee_rates_Case2", "Fee_rates_Case3"],
            rows.Select(r => r.GetProperty("reference").GetProperty("entry").GetString()));
    }

    [Fact]
    public void InputSubjectAndExpectationOverflowHaveDifferentSubjects()
    {
        var run = RunSingleModule("""
            module Shop.Fees
            pure Fee(weight: Integer): Integer
            {
              return weight + 1 > 20 ? 9 : 5

              verify "rates" {
                (10) == 5
                (20) == 9
                (Fee(10) + 9223372036854775807) == 9
                (9223372036854775807) == 9
                (10) == Fee(20) + 9223372036854775807
              }
            }
            """);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));
        var system = DocSystemBuilder.Build(run.Modules, run.Analysis, run: new DocRunFacts
        {
            EvidenceRevision = DocSystemBuilder.SourceDigest(run.Modules),
            Claims = DocClaimStatusMap.Build(run.Modules, run.Results),
        }).System;
        var rows = system.Modules.Single().Functions.Single().Verifications.Single().Assertions.Select(a => a.Example!).ToList();
        Assert.Equal(["verified", "verified", "unverified", "unverified", "unverified"], rows.Select(r => r.Result.Label()));
        Assert.Equal([DocExecution.Returned, DocExecution.Returned, DocExecution.Unknown, DocExecution.Threw, DocExecution.Returned],
            rows.Select(r => r.Execution));
        Assert.Equal(["5", "9", null, null, "5"], rows.Select(r => (r.Observed as DocValue.Shown)?.Text));

        var evaluator = CoreEvaluator.Build(run.Modules, run.ModuleFiles.Values.ToArray(), config: null);
        var comparison = CoreEvaluatorParity.Compare(run.Results, run.BranchTables, evaluator,
            CoreEvaluatorParity.Run(evaluator, filter: null, default));
        Assert.True(comparison.Compared == 5 && comparison.Mismatches.Count == 0, comparison.Report);
    }

    [Fact]
    public void PartialOrDuplicateRowResultsCannotCertifyABlock()
    {
        var run = RunSingleModule(Fees.Replace("(20) == 5", "(20) == 9", StringComparison.Ordinal));
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));
        var rows = run.Results.Where(r => r.TargetFunction == "Shop.Fees.Fee" && r.Claim == ModuleVcClaim.None)
            .OrderBy(r => r.Line).ToArray();
        Assert.Equal(3, rows.Length);
        foreach (var results in new[] { rows[..2], rows.Append(rows[2]).ToArray(), rows[..2].Append(rows[2] with { EntryName = "another" }).ToArray() })
        {
            var system = DocSystemBuilder.Build(run.Modules, run.Analysis, run: new DocRunFacts
            {
                EvidenceRevision = DocSystemBuilder.SourceDigest(run.Modules),
                Claims = DocClaimStatusMap.Build(run.Modules, results),
                ModuleBadges = DocClaimStatusMap.BuildModuleRollup(run.Modules, results),
            }).System;
            var module = system.Modules.Single();
            var block = module.Functions.Single().Verifications.Single();
            Assert.Equal(["verified", "verified", "no result"], block.Assertions.Select(a => a.Example!.Result.Label()));
            Assert.IsType<ClaimResult.Unverified>(block.Result);
            Assert.Equal(DocModuleBadge.Unverified, module.Badge);
        }
    }

    [Fact]
    public void ABlockAloneDoesNotSupplyEvidenceForItsRows()
    {
        var run = RunSingleModule(Fees.Replace("(20) == 5", "(20) == 9", StringComparison.Ordinal));
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));
        var claims = DocClaimStatusMap.Build(run.Modules, run.Results);
        var system = DocSystemBuilder.Build(run.Modules, run.Analysis, run: new DocRunFacts
        {
            EvidenceRevision = DocSystemBuilder.SourceDigest(run.Modules),
            Claims = claims with { Rows = new System.Collections.Generic.Dictionary<(DocEvidenceReference, int, int), DocRowRun>() },
        }).System;
        var module = system.Modules.Single();
        var block = module.Functions.Single().Verifications.Single();
        Assert.IsType<ClaimResult.Verified>(block.Result);
        Assert.Equal(3, block.Assertions.Count);
        Assert.All(block.Assertions, row =>
        {
            var example = Assert.IsType<DocExampleEvidence>(row.Example);
            Assert.IsType<ClaimResult.NoResult>(example.Result);
            Assert.Equal(DocExecution.Unknown, example.Execution);
            Assert.Null(example.Observed);
        });
        var md = DocumentationMarkdownEmitter.Emit(system, module);
        Assert.Equal(1, md.Split("_[verified]_ — block only").Length - 1);
        Assert.Equal(3, md.Split("_[no result]_ — execution unknown").Length - 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALogicDigestOrMissingRevisionCannotCertifyEditedRows(bool supplyLogicDigest)
    {
        var run = RunSingleModule(Fees.Replace("(20) == 5", "(20) == 9", StringComparison.Ordinal));
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));
        var before = DocSystemBuilder.Build(run.Modules).System.Revision!;
        var after = DocSystemBuilder.Build([TrulicParser.Parse(Fees)], run: new DocRunFacts
        {
            EvidenceRevision = supplyLogicDigest ? before.LogicDigest : null,
            Claims = DocClaimStatusMap.Build(run.Modules, run.Results),
        }).System;
        Assert.Equal(before.LogicDigest, after.Revision!.LogicDigest);
        Assert.NotEqual(before.SourceDigest, after.Revision.SourceDigest);
        Assert.True(after.Revision.StaleEvidence);
        var module = after.Modules.Single();
        var block = module.Functions.Single().Verifications.Single();
        Assert.IsType<ClaimResult.NotRun>(block.Result);
        Assert.All(block.Assertions, row =>
        {
            Assert.IsType<ClaimResult.NotRun>(row.Example!.Result);
            Assert.Null(row.Example.Observed);
        });
        var md = DocumentationMarkdownEmitter.Emit(after, module, "MARK");
        var html = DocumentationHtmlEmitter.Emit(after, [new HtmlDocPage("m-0", module.Name, md, module.Name)], "", "MARK");
        Assert.DoesNotContain("_[MARKverified]_", md, StringComparison.Ordinal);
        Assert.DoesNotContain("class=\"badge verified\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("\"kind\": \"verified\"", DocumentationJsonEmitter.Emit(after), StringComparison.Ordinal);
    }

    private static string OrderModuleWithCancelRows(string cancelVerifyRows) => $$"""
        module Commerce.CancelMatrix

        union OrderStatus {
          Draft
          Paid
          Shipped
          Cancelled(Reason: String)
        }

        entity Order {
          Id: String
          Total: Integer
          Status: OrderStatus

          transitions on Status {
            init Draft

            Pay: Draft => Paid
            Ship: Paid => Shipped
            Cancel(reason: String): [Draft, Paid] => Cancelled(reason)

            verify "lifecycle" {
              Pay(Order.Draft) is { Status: OrderStatus.Paid }
              Ship(Order.Paid) is { Status: OrderStatus.Shipped }
              {{cancelVerifyRows}}
            }
          }

          example Draft {
            Id: "o-1"
            Total: 20
            Status: OrderStatus.Draft
          }

          example Paid {
            Id: "o-2"
            Total: 20
            Status: OrderStatus.Paid
          }
        }
        """;

    private static VerifyRun RunSingleModule(string source, string fileName = "Orders.trulic")
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-docs-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, fileName), source);
            return VerifyRunner.Run(dir);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    private static (DocSystem System, string Markdown, string Json, string Html, VerifyRun Run) BuildDocsWithEvidence(string source)
    {
        var run = RunSingleModule(source);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));
        var evidence = DocEvidenceEntries.From(run, mutations: null);
        var system = DocSystemBuilder.Build(run.Modules, run.Analysis, run: new DocRunFacts { Evidence = evidence, EvidenceRevision = DocSystemBuilder.SourceDigest(run.Modules) }).System;
        var mod = Assert.Single(system.Modules);
        var md = DocumentationMarkdownEmitter.Emit(system, mod);
        var json = DocumentationJsonEmitter.Emit(system);
        var html = DocumentationHtmlEmitter.Emit(system, [new HtmlDocPage("m-0", mod.Name, md, mod.Name)], "");
        return (system, md, json, html, run);
    }

    // ── #1740 Exact 3-row per-source-state citation matrix across Markdown, JSON, HTML ──

    [Theory]
    [InlineData(
        "Cancel(Order.Draft, \"user\") is { Status: OrderStatus.Cancelled { Reason: \"user\" } }",
        new[] { "row 3" },
        new string[0])]
    [InlineData(
        "Cancel(Order.Paid, \"user\") is { Status: OrderStatus.Cancelled { Reason: \"user\" } }",
        new string[0],
        new[] { "row 3" })]
    [InlineData(
        "Cancel(Order.Draft, \"from draft\") is { Status: OrderStatus.Cancelled { Reason: \"from draft\" } }\n      Cancel(Order.Paid, \"from paid\") is { Status: OrderStatus.Cancelled { Reason: \"from paid\" } }",
        new[] { "row 3" },
        new[] { "row 4" })]
    public void SharedMultiSourceArrow_CitesOnlyRowsExercisingThatSourceState_AcrossMarkdownJsonHtml(
        string cancelRows, string[] expectedDraftRows, string[] expectedPaidRows)
    {
        var (system, md, json, html, run) = BuildDocsWithEvidence(OrderModuleWithCancelRows(cancelRows));

        // Outcome obligation for the shared Cancel arrow is unchanged (still 1 arrow outcome in coverage).
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        var cancelOutcomes = system.Evidence!.Outcomes
            .Where(o => o.Id.Owner.EndsWith(".Cancel", StringComparison.Ordinal))
            .ToList();
        Assert.Single(cancelOutcomes);

        // Model assertions: Draft cell vs Paid cell for Cancel.
        var coverage = system.Modules[0].Entities[0].TransitionCoverage!;
        var draftCell = coverage.Cells.Single(c => c.State == "Draft" && c.Command == "Cancel");
        var paidCell = coverage.Cells.Single(c => c.State == "Paid" && c.Command == "Cancel");
        Assert.Equal(expectedDraftRows.Length, draftCell.Arrows.Single().References.Count);
        Assert.Equal(expectedPaidRows.Length, paidCell.Arrows.Single().References.Count);

        // Markdown assertions: exact table row lines for Draft and Paid.
        var draftLine = md.Split('\n').Single(l => l.StartsWith("| `Draft` |", StringComparison.Ordinal));
        var paidLine = md.Split('\n').Single(l => l.StartsWith("| `Paid` |", StringComparison.Ordinal));
        var draftCancelCol = draftLine.Split('|')[4];
        var paidCancelCol = paidLine.Split('|')[4];

        foreach (var r in expectedDraftRows)
            Assert.Contains(r, draftCancelCol, StringComparison.Ordinal);
        if (expectedDraftRows.Length == 0)
            Assert.DoesNotContain("row ", draftCancelCol, StringComparison.Ordinal);

        foreach (var r in expectedPaidRows)
            Assert.Contains(r, paidCancelCol, StringComparison.Ordinal);
        if (expectedPaidRows.Length == 0)
            Assert.DoesNotContain("row ", paidCancelCol, StringComparison.Ordinal);

        // Serialized JSON and HTML carry the exact same citation split.
        using var doc = JsonDocument.Parse(json);
        var cells = doc.RootElement.GetProperty("modules")[0].GetProperty("entities")[0]
            .GetProperty("transitionCoverage").GetProperty("cells").EnumerateArray().ToList();
        var jsonDraftRefs = cells.Single(c => c.GetProperty("state").GetString() == "Draft" && c.GetProperty("command").GetString() == "Cancel")
            .GetProperty("arrows")[0].GetProperty("references").GetArrayLength();
        var jsonPaidRefs = cells.Single(c => c.GetProperty("state").GetString() == "Paid" && c.GetProperty("command").GetString() == "Cancel")
            .GetProperty("arrows")[0].GetProperty("references").GetArrayLength();
        Assert.Equal(expectedDraftRows.Length, jsonDraftRefs);
        Assert.Equal(expectedPaidRows.Length, jsonPaidRefs);

        foreach (var r in expectedDraftRows.Concat(expectedPaidRows).Distinct())
            Assert.Contains(r, html, StringComparison.Ordinal);
    }

    // ── #1767 StartKind (initial vs assumed vs demonstrated), StaleEvidence, and Redaction ──

    [Fact]
    public void LivingDocs_DistinguishInitialAssumedAndDemonstratedStarts_AndWithholdStaleEvidence()
    {
        const string source = """
            module Probe.LivingDocs

            tag Secret propagates redacts

            union Status {
              Draft
              Paid
              Shipped
              Orphaned
            }

            entity Order {
              Id: String
              @Secret Token: String
              Total: Integer
              Status: Status

              transitions on Status {
                init Draft

                Adjust(amount: Integer): Draft => unchanged
                  with { Total: amount }

                Pay: Draft => Paid
                Ship: Paid => Shipped

                verify "starts" {
                  Pay(Order.Draft) is { Status: Status.Paid }
                  Ship(Order.Paid) is { Status: Status.Shipped }
                  Adjust(Order.Draft, 30) is { Total: 30 }
                }
              }

              example Draft {
                Id: "o-1"
                Token: "super-secret-value-42"
                Total: 20
                Status: Status.Draft
              }

              example Paid {
                Id: "o-2"
                Token: "super-secret-value-99"
                Total: 20
                Status: Status.Paid
              }
            }
            """;

        var run = RunSingleModule(source, "Living.trulic");
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));
        var evidence = DocEvidenceEntries.From(run, mutations: null);

        // Fresh build: evidence matches revision, StartKind distinguishes initial vs assumed.
        var fresh = DocSystemBuilder.Build(run.Modules, run.Analysis, run: new DocRunFacts { Evidence = evidence, EvidenceRevision = DocSystemBuilder.SourceDigest(run.Modules) }).System;
        Assert.NotNull(fresh.Revision);
        Assert.False(fresh.Revision!.StaleEvidence);
        Assert.NotNull(fresh.Evidence);
        var order = Assert.Single(fresh.Modules[0].Entities);
        var rows = order.TransitionGraph!.Verifications.Single().Assertions;
        Assert.Equal("initial", rows[0].StartKind);
        Assert.Equal("assumed", rows[1].StartKind);
        Assert.Equal("initial", rows[2].StartKind);

        // Orphaned is restorable-only; Draft/Paid/Shipped are reachable.
        Assert.Equal(["Orphaned"], order.Lifecycle!.RestorableOnlyStates);
        Assert.Contains("Shipped", order.Lifecycle.ReachableStates);

        // Redaction: @Secret token values never leak into rendered Markdown, JSON, or HTML.
        var md = DocumentationMarkdownEmitter.Emit(fresh, fresh.Modules[0]);
        var json = DocumentationJsonEmitter.Emit(fresh);
        var html = DocumentationHtmlEmitter.Emit(fresh, [new HtmlDocPage("m-0", fresh.Modules[0].Name, md, fresh.Modules[0].Name)], "");
        Assert.Contains("_(starts in `init`)_", md, StringComparison.Ordinal);
        Assert.Contains("_(assumed start)_", md, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value-42", md, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value-99", md, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value-42", json, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-value-99", html, StringComparison.Ordinal);

        // Stale evidence: mismatching EvidenceRevision sets StaleEvidence=true, withholds stale verdicts, and emits warning banner.
        var stale = DocSystemBuilder.Build(
            run.Modules,
            run.Analysis,
            run: new DocRunFacts { Evidence = evidence, EvidenceRevision = "0000000000000000" }).System;
        Assert.True(stale.Revision!.StaleEvidence);
        Assert.Equal("0000000000000000", stale.Revision.EvidenceRevision);
        Assert.Null(stale.Evidence);
        var staleIndex = DocumentationMarkdownEmitter.EmitIndex(stale, hasRequirements: false, hasGovernance: false);
        Assert.Contains("stale", staleIndex, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LivingDocs_DemonstratedStart_IsClassifiedForFactReplayFromInit()
    {
        const string source = """
            module Probe.DemoStart

            union Ev {
              Paid
              Shipped
            }

            union Status {
              Draft
              Paid
              Shipped
            }

            entity Order {
              Id: String
              Status: Status

              transitions on Status {
                init { Id: "o-1", Status: Status.Draft }

                Ev {
                  Paid {
                    Draft => Paid
                    _ => unchanged
                  }
                  Shipped {
                    Paid => Shipped
                    _ => unchanged
                  }
                }

                verify "sequences" {
                  [Ev.Paid, Ev.Shipped] is { Status: Status.Shipped }
                  [Ev.Shipped] from Paid is { Status: Status.Shipped }
                }
              }
            }
            """;

        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));

        var system = DocSystemBuilder.Build([module], analysis).System;
        var rows = system.Modules[0].Entities[0].TransitionGraph!.Verifications.Single().Assertions;
        Assert.Equal("demonstrated", rows[0].StartKind);
        Assert.Equal("assumed", rows[1].StartKind);

        var md = DocumentationMarkdownEmitter.Emit(system, system.Modules[0]);
        Assert.Contains("_(demonstrated sequence)_", md, StringComparison.Ordinal);
        Assert.Contains("_(assumed start)_", md, StringComparison.Ordinal);
    }

    [Fact]
    public void LivingDocs_UnrelatedHelperNamedLikeTransition_StaysAssumed_AndReadModelGetsFieldEffects()
    {
        const string helperSource = """
            module Probe.Other

            pure Pay(id: String): String
            {
              return id

              verify "other pay" { ("p-1") == "p-1" }
            }
            """;

        const string source = """
            module Probe.HelperAndReadModel
            import Probe.Other as Other

            union Status {
              Draft
              Paid
              Shipped
            }

            union Ev {
              Added(Delta: Integer)
              Reset
            }

            shape Tally {
              Label: String
              Count: Integer

              transitions {
                init { Label: "main", Count: 0 }

                Ev {
                  Added(d): _ => with { Count: Count + d }
                  Reset: _ => with { Count: 0 }
                }

                verify "tally" {
                  [Ev.Added(3)] is { Count: 3 }
                }
              }
            }

            union OverloadedState {
              Draft
              Paid
              Shipped

              transitions {
                Move: init => Draft
                Move(n: Integer): Paid => Shipped

                verify "overloads" {
                  Move() == Draft
                  Move(Paid, 1) == Shipped
                }
              }
            }

            shape Order {
              Id: String
              Status: Status

              transitions on Status {
                init Draft
                Pay: Draft => Paid
                Ship: Paid => Shipped

                verify "starts" {
                  Ship(Order { Id: Other.Pay("p-1"), Status: Status.Paid }) is { Status: Status.Shipped }
                  Ship(Order.Paid) is { Status: Status.Shipped }
                }
              }

              example Paid {
                Id: "p-1"
                Status: Status.Paid
              }
            }
            """;

        var module = TrulicParser.Parse(source);
        var helperModule = TrulicParser.Parse(helperSource);
        var analysis = SemanticAnalyzer.Analyze([module, helperModule]);
        Assert.Empty(analysis.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));

        var system = DocSystemBuilder.Build([module, helperModule], analysis).System;
        var mod = Assert.Single(system.Modules, m => m.Name == "Probe.HelperAndReadModel");

        // Read model (fact-driven transitions) must emit field effects for its fact arrows.
        var tally = Assert.Single(mod.Shapes, s => s.Name == "Tally");
        Assert.NotNull(tally.Lifecycle);
        Assert.Equal(2, tally.Lifecycle!.FieldEffects.Count);
        var added = Assert.Single(tally.Lifecycle.FieldEffects, a => a.Action == "Added");
        Assert.Equal("changed", added.Fields.Single(f => f.Field == "Count").Effect);
        Assert.Equal("preserved", added.Fields.Single(f => f.Field == "Label").Effect);

        // Calling an unrelated function (even if named Pay) must NOT classify as demonstrated.
        var order = Assert.Single(mod.Shapes, s => s.Name == "Order");
        var rows = order.TransitionGraph!.Verifications.Single().Assertions;
        Assert.Equal("assumed", rows[0].StartKind);
        Assert.Equal("assumed", rows[1].StartKind);

        // Overloaded creation + non-creation transition must select by arity, not take first entry.
        var overloaded = Assert.Single(mod.Unions, u => u.Name == "OverloadedState");
        var oRows = overloaded.TransitionGraph!.Verifications.Single().Assertions;
        Assert.Equal("initial", oRows[0].StartKind);
        Assert.Equal("assumed", oRows[1].StartKind);
    }
}
