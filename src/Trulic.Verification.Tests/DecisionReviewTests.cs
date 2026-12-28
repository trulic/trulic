using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using System.Text.Json;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Xunit;
using static Trulic.Compiler.Docs.DocReviewStatus;

namespace Trulic.Verification.Tests;

public sealed class DecisionReviewTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private const string Refund = """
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

    private VerifyRun Run(string source)
    {
        File.WriteAllText(Path.Combine(_root, "Orders.trulic"), source);
        var run = VerifyRunner.RunFiles(Directory.GetFiles(_root, "*.trulic"), configDirectory: _root);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        return run;
    }

    [Fact]
    public void SettlementDoesNotApproveTheImplementation()
    {
        var run = Run(Refund);
        Assert.Equal([VerificationState.Verified, VerificationState.Verified], run.Results.Select(r => r.State));
        Assert.Equal(["TRULIC4028", "TRULIC4028"], run.Diagnostics.Where(d => d.Code.StartsWith("TRULIC402", StringComparison.Ordinal)).Select(d => d.Code));
        Assert.Empty(Directory.GetFiles(_root, "*.decisions.json"));
    }

    [Fact]
    public void AProofCannotSilentlyBecomeASample()
    {
        var source = Refund.ReplaceLineEndings("\n").Replace("true [#Window]", "true").Replace("    }\n}", """
                }
                verify "all days" forall (days) [#Window] {
                    (days) == (days <= 14)
                }
            }
            """);
        Reviewed(source);
        var run = Run(source);
        var claim = Assert.Single(run.Results, VerificationStatePolicy.IsForall);
        Assert.True(VerificationStatePolicy.IsProven(claim));
        Assert.Equal([Current, Current], Reviews(run).Select(r => r.Status));
        foreach (var (state, cases, status, sampled) in new[]
        {
            (VerificationState.Verified, 10, NeedsReview, true),
            (VerificationState.Refused, 0, Unconfirmed, false),
            (VerificationState.Unverified, 10, Unconfirmed, false),
            (VerificationState.Failed, 10, Unconfirmed, false),
        })
        {
            var comparison = DecisionReviews.Compare(run.Analysis!, run.ModuleFiles, _root,
                [claim with { State = state, SampledCases = cases }], _ => { })[1];
            Assert.Equal(status, comparison.Target.Review!.Status);
            Assert.Equal(sampled, comparison.Evidence!.Sampled);
        }
    }

    [Fact]
    public void AChangedObservationMattersEvenWhenTheVerdictPasses()
    {
        var source = Refund.Replace("Boolean", "Integer").Replace("days <= 14", "days")
            .Replace("== true", "> 0").Replace("== false", "> 0");
        Reviewed(source);
        var run = Run(source.Replace("return days", "return 2"));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
        Assert.Equal(["The result changed."], Reviews(run)[1].Reasons);
    }

    [Fact]
    public void SeparateExamplesDoNotInvalidateADeclaration()
    {
        var source = Refund.Replace(": Boolean {", ": Boolean [#Window] {")
            .Replace("14 [#Window]", "14").Replace("true [#Window]", "true");
        Reviewed(source);
        var run = Run(source.Replace("Refund", "Accept").Replace("(15) == false", "(16) == false"));
        Assert.Equal(Current, Assert.Single(Reviews(run)).Status);
    }

    [Fact]
    public void MovingTheSameReturnToTheOppositeBranchChangesItsCondition()
    {
        var source = Refund.Replace("return days <= 14 [#Window]",
            "if (days <= 14) { return true [#Window] } else { return true }").Replace("(15) == false", "(15) == true");
        Reviewed(source);
        var moved = source.Replace("true [#Window] } else { return true", "true } else { return true [#Window]");
        Assert.Equal([NeedsReview, Current], Reviews(Run(moved)).Select(r => r.Status));
    }

    [Fact]
    public void ANewTargetDoesNotInheritAnExistingReview()
    {
        Reviewed(Refund);
        var run = Run(Refund.Replace("(15) == false", "(15) == false [#Window]"));
        Assert.Equal([Current, Current, NeedsReview], Reviews(run).Select(r => r.Status));
        Assert.Equal(["No review for this target."], Reviews(run)[2].Reasons);
    }

    [Fact]
    public void ACorruptReviewFileCannotSupplyApproval()
    {
        File.WriteAllText(PathOfReview, "{");
        File.WriteAllText(Path.Combine(_root, "Orders.trulic"), Refund);
        var run = VerifyRunner.RunFiles(Directory.GetFiles(_root, "*.trulic"), configDirectory: _root);
        Assert.Equal(["TRULIC4030"], run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code));
        Assert.Equal([NeedsReview, NeedsReview], Reviews(run).Select(r => r.Status));
        Assert.Equal("{", File.ReadAllText(PathOfReview));
    }

    private string PathOfReview => Path.Combine(_root, "Orders.decisions.json");

    private string Reviewed(string source)
    {
        var run = Run(source);
        var file = new ReviewFile(1, run.DecisionReviews.Select(r =>
            new ReviewedTarget(r.Current, "River", new DateOnly(2026, 10, 13))).ToArray());
        var json = JsonSerializer.Serialize(file, ReviewFile.Options);
        File.WriteAllText(PathOfReview, json);
        return json;
    }

    private static DocDecisionReview[] Reviews(VerifyRun run) =>
        run.DecisionReviews.Select(r => r.Target.Review!).ToArray();

    [Fact]
    public void TheRuleAndTheExampleHaveIndependentReviews()
    {
        var json = Reviewed(Refund);
        Assert.DoesNotContain("Fourteen", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Window", json, StringComparison.Ordinal);
        Assert.Equal([Current, Current], Reviews(Run(Refund)).Select(r => r.Status));
        var rewrite = Run(Refund.Replace("days <= 14", "days < 15"));
        Assert.Equal([NeedsReview, Current], Reviews(rewrite).Select(r => r.Status));
        Assert.Equal(["The rule changed."], Reviews(rewrite)[0].Reasons);
        var boundary = Run(Refund.Replace("days <= 14", "days < 14").Replace("(14) == true", "(13) == true")
            .Replace("(15) == false", "(14) == false"));
        Assert.All(boundary.Results, row => Assert.Equal(VerificationState.Verified, row.State));
        Assert.Equal([NeedsReview, NeedsReview], Reviews(boundary).Select(r => r.Status));
        Assert.Equal(["The specification changed.", "The inputs changed."], Reviews(boundary)[1].Reasons);
        var answer = Run(Refund.Replace("Contract", "New contract"));
        Assert.All(Reviews(answer), r => Assert.Equal(["The business answer changed."], r.Reasons));
        Assert.Equal(json, File.ReadAllText(PathOfReview));
    }

    [Fact]
    public void PublicAndProtectedReviewsInAllFormats()
    {
        foreach (var secret in new[] { false, true })
        {
            var run = Run(secret ? Refund.Replace("[#Window]:", "@Secret\n[#Window]:") : Refund);
            var system = DocSystemBuilder.Build(run.Modules, run.Analysis).System;
            var decision = Assert.Single(system.Decisions);
            Assert.Equal(NeedsReview, decision.Review!.Status);
            Assert.Equal(secret ? 0 : 2, decision.Targets.Count);
            var log = DocumentationMarkdownEmitter.EmitDecisions(system)!;
            var html = DocumentationHtmlEmitter.Emit(system, [new("decisions", "Decision log", log, null),
                .. DocumentationMarkdownEmitter.ModulePages(system, "mark")], "", "mark");
            foreach (var output in new[] { log, html, DocumentationJsonEmitter.Emit(system) })
            {
                Assert.Equal(!secret, output.Contains("No review for this target.", StringComparison.Ordinal));
                Assert.Equal(!secret, output.Contains("Fourteen days.", StringComparison.Ordinal));
            }
            Assert.Contains("Needs review", log, StringComparison.Ordinal);
            Assert.Contains("Needs review", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PreserveOnlyUnambiguousRenamesAndIgnoreEditorialChanges()
    {
        Reviewed(Refund);
        var run = Run(Refund.Replace("Window", "Limit").Replace("Refund", "Accept")
            .Replace("because", "context \"Discuss later\"\n    because").Replace("return", "// note\n    return"));
        Assert.Equal([Current, Current], Reviews(run).Select(r => r.Status));
    }

    [Fact]
    public void FileAndAnswerChangesGiveBothReasons()
    {
        var source = Refund.Replace("because", "reference \"memo.txt\"\n    because");
        var path = Path.Combine(_root, "memo.txt");
        File.WriteAllText(path, "First");
        Reviewed(source);
        File.WriteAllText(path, "Second");
        var changed = Run(source.Replace("Contract", "Policy"));
        Assert.All(Reviews(changed), r => Assert.Equal(["The business answer changed.", "A reference changed."], r.Reasons));
    }

    [Fact]
    public void GuardsAndDependenciesControlAReviewedReturn()
    {
        var path = Path.Combine(_root, "Rates.trulic");
        File.WriteAllText(path, "module Rates\nconst Limit: Integer = 0");
        var source = Refund.Replace("module Orders", "module Orders\nimport Rates")
            .Replace("(15) == false", "(15) == false\n        (0) == false")
            .Replace("return days", "let threshold = Rates.Limit + 1\n    if (days < threshold) { return false }\n    return days");
        Reviewed(source);
        var other = Run(source.Replace("return false", "return true").Replace("(0) == false", "(0) == true"));
        Assert.Equal([Current, Current], Reviews(other).Select(r => r.Status));
        var guard = Run(source.Replace("< threshold", "<= threshold"));
        Assert.Equal(["The rule changed."], Reviews(guard)[0].Reasons);
        File.WriteAllText(path, "module Rates\nconst Limit: Integer = 1");
        Assert.Equal(["A dependency changed."], Reviews(Run(source))[0].Reasons);
    }

    [Fact]
    public void MissingEvidenceAndChangesAreIndependentAndRecover()
    {
        var block = Refund.Replace("\"boundary\" {", "\"boundary\" [#Window] {").Replace("true [#Window]", "true");
        Reviewed(block);
        var run = Run(block.Replace("days <= 14", "days < 15"));
        var diagnostics = new System.Collections.Generic.List<Trulic.Compiler.Analysis.ModuleDiagnostic>();
        var compared = DecisionReviews.Compare(run.Analysis!, run.ModuleFiles, _root, [run.Results[0]], diagnostics.Add);
        Assert.Equal([NeedsReview, Unconfirmed], compared.Select(c => c.Target.Review!.Status));
        var aggregate = compared[0].Decision.Review!;
        Assert.Equal(NeedsReview, aggregate.Status);
        Assert.Equal(["The rule changed.", "Verification evidence is unavailable."], aggregate.Reasons);
        Assert.Equal(["TRULIC4028", "TRULIC4029"], diagnostics.Select(d => d.Diagnostic.Code));
        Assert.Equal([Current, Current], Reviews(Run(block)).Select(r => r.Status));
    }
}
