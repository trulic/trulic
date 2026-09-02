using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Trulic.Compiler.CodeGen;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// End-to-end coverage for the generated index page (#787) — the half of the
/// contract that only exists in <see cref="CompileDocsCommand"/> and cannot
/// go red from the emitter's side: which file the run writes, whether the
/// manifest owns it, and whether the links it renders point at files that
/// same run produced. <c>CompileDocsCommand</c> Phase 4 states why the page
/// is <c>README.md</c>.
/// </summary>
[Collection("CliConsole")]
public sealed class CompileDocsIndexTests : IDisposable
{
    private readonly List<string> _roots = [];

    /// <summary>
    /// Each test writes into a fresh temp workspace; without this the suite
    /// leaves a <c>trulic-index-*</c> directory behind on every run, on
    /// developer machines and CI agents alike. Best effort: a failed delete
    /// must not turn a passing test red.
    /// </summary>
    public void Dispose()
    {
        foreach (var root in _roots)
        {
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private const string AlphaModule = """
        module Test.Index.Alpha

        rationale {
          Alpha's stated reason. A second sentence the index must not carry.
        }

        pure Twice(n: Integer): Integer
          verify "doubles its input" {
            (2) == 4
          }
        {
          return n * 2;
        }
        """;

    // Tagged, so the run also writes GOVERNANCE.md and the index has a
    // derived-view link to resolve.
    private const string BetaModule = """
        module Test.Index.Beta

        tag Audited

        shape Record {
          @Audited
          Id: Uuid
        }

        pure Identity(n: Integer): Integer
          verify "returns its input" {
            (1) == 1
          }
        {
          return n;
        }
        """;

    // `/ 2.0` over Decimal is not statically exact, so the proof is refused
    // (TRULIC3006) while the verify row passes — the module's worst outcome
    // is therefore `refused`, not `verified`.
    private const string RefusedModule = """
        module Test.Index.Refused

        pure Half(n: Decimal): Decimal
          verify "concrete case" {
            (10.0) == 5.00
          }
          proof "halving is exact" forall (n) {
            (n) == n / 2.0
          }
        {
          return n / 2.0 rounded HalfUp to 2;
        }
        """;

    // The only claim this module makes hangs off the shape, not off a
    // function: IncrementalDriver files a transition verify row under
    // `Test.Index.Transition.Doc`. The row is wrong on purpose — `Finish`
    // moves Draft => Done — so the module's one outcome is not `verified`.
    private const string TransitionModule = """
        module Test.Index.Transition

        union DocStatus {
          Draft
          Done
        }

        shape Doc {
          State: DocStatus

          transitions on State {
            Finish() {
              Draft => Done
            }

            verify "lifecycle" {
              Finish(Doc.Start) is { State: DocStatus.Draft }
            }
          }

          example Start {
            State: DocStatus.Draft
          }
        }
        """;

    // An empty verify block is legal and produces no result row, so this
    // module carries one answered claim and one unanswered one at the same
    // time. That is the mixed case, and it is reachable from source — no
    // emit failure or partial run needed.
    private const string MixedModule = """
        module Test.Index.Mixed

        pure Twice(n: Integer): Integer
          verify "pending" {
          }
          verify "doubles" {
            (2) == 4
          }
        {
          return n * 2;
        }
        """;

    private (string input, string output) Workspace(params string[] modules)
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-index-" + Guid.NewGuid().ToString("N"));
        _roots.Add(root);
        var input = Path.Combine(root, "src");
        var output = Path.Combine(root, "out");
        Directory.CreateDirectory(input);
        for (var i = 0; i < modules.Length; i++)
            File.WriteAllText(Path.Combine(input, $"M{i}.trulic"), modules[i]);
        return (input, output);
    }

    private static int RunDocs(string input, string output, params string[] extra)
    {
        var args = new[] { "--input", input, "--output", output, "--deterministic" }
            .Concat(extra).ToArray();
        var (exit, _) = CliCommandHarness.Run<CompileDocsCommand>("docs", args);
        return exit;
    }

    [Fact]
    public void MarkdownRun_WritesReadmeAndRecordsItInTheManifest()
    {
        var (input, output) = Workspace(AlphaModule, BetaModule);
        Assert.Equal(0, RunDocs(input, output, "--format", "markdown"));

        Assert.True(File.Exists(Path.Combine(output, "README.md")));

        // Recorded, so the next run that stops producing it deletes it rather
        // than leaving an index describing modules that no longer exist.
        var manifest = File.ReadAllLines(Path.Combine(output, DocumentationManifest.FileName));
        Assert.Contains("README.md", manifest);
    }

    [Fact]
    public void JsonOnlyRun_WritesNoReadme_AndDeletesOneAPriorRunLeft()
    {
        var (input, output) = Workspace(AlphaModule);
        Assert.Equal(0, RunDocs(input, output, "--format", "markdown"));
        Assert.True(File.Exists(Path.Combine(output, "README.md")));

        // README.md is a Markdown artifact, so a JSON-only run does not
        // produce it — and the manifest from the previous run makes the
        // leftover stale rather than permanent.
        Assert.Equal(0, RunDocs(input, output, "--format", "json"));
        Assert.False(File.Exists(Path.Combine(output, "README.md")));
    }

    [Fact]
    public void EveryLinkInTheReadme_ResolvesToAFileTheSameRunWrote()
    {
        // The index and the writer each spell the module page's file name
        // independently; this is the only place they are checked against each
        // other, and a disagreement here is a page of dead links.
        var (input, output) = Workspace(AlphaModule, BetaModule);
        Assert.Equal(0, RunDocs(input, output, "--format", "all"));

        var readme = File.ReadAllText(Path.Combine(output, "README.md"));
        var targets = Regex.Matches(readme, @"\]\(([^)]+)\)").Select(m => m.Groups[1].Value).ToList();

        // Two module pages plus GOVERNANCE.md — assert the count so a link
        // silently disappearing fails too.
        Assert.Equal(3, targets.Count);
        foreach (var target in targets)
            Assert.True(File.Exists(Path.Combine(output, target)), $"Index links '{target}', which no file matches.");
    }

    [Fact]
    public void ByDefault_TheStatusColumnCarriesTheModulesWorstOutcome()
    {
        var (input, output) = Workspace(AlphaModule, RefusedModule);
        Assert.Equal(0, RunDocs(input, output, "--format", "markdown"));

        var readme = File.ReadAllText(Path.Combine(output, "README.md"));
        Assert.Contains("| Module | Summary | Status |", readme, StringComparison.Ordinal);

        // The refused proof dominates the passing verify row on the same
        // module: presenting this row as `verified` is exactly the rendering
        // #407 closed one altitude down.
        var refusedRow = Assert.Single(
            readme.Split('\n'), l => l.Contains("Test.Index.Refused`]", StringComparison.Ordinal));
        Assert.EndsWith("| refused |", refusedRow, StringComparison.Ordinal);

        var alphaRow = Assert.Single(
            readme.Split('\n'), l => l.Contains("Test.Index.Alpha`]", StringComparison.Ordinal));
        Assert.EndsWith("| verified |", alphaRow, StringComparison.Ordinal);
        // First sentence only, from the module's rationale.
        Assert.Contains("| Alpha's stated reason. |", alphaRow, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStatusColumn_SeesAClaimOwnedByADeclarationRatherThanAFunction()
    {
        // The unit fixtures for this hand-build their result rows. This one
        // takes them from the driver, so the rollup is measured against what
        // verification actually files rather than against my reading of it.
        var (input, output) = Workspace(TransitionModule);
        Assert.Equal(0, RunDocs(input, output, "--format", "markdown"));

        var readme = File.ReadAllText(Path.Combine(output, "README.md"));
        var row = Assert.Single(
            readme.Split('\n'), l => l.Contains("Test.Index.Transition`]", StringComparison.Ordinal));

        // Neither `_no claims_` nor `verified`: the module makes exactly one
        // claim and it did not hold.
        Assert.EndsWith("| failed |", row, StringComparison.Ordinal);
    }

    [Fact]
    public void AModuleWithAnAnsweredAndAnUnansweredClaim_DoesNotReadVerified()
    {
        // The badge summarizes every claim the module declares. With the fold
        // running over the answered ones only, this row read `verified` while
        // an unanswered claim sat on the module — a summary saying more than
        // the run established.
        var (input, output) = Workspace(MixedModule);
        Assert.Equal(0, RunDocs(input, output, "--format", "markdown"));

        var readme = File.ReadAllText(Path.Combine(output, "README.md"));
        var row = Assert.Single(
            readme.Split('\n'), l => l.Contains("Test.Index.Mixed`]", StringComparison.Ordinal));

        Assert.EndsWith("| unverified |", row, StringComparison.Ordinal);
    }

    [Fact]
    public void NoVerificationStatus_OmitsTheStatusColumn()
    {
        var (input, output) = Workspace(AlphaModule, RefusedModule);
        Assert.Equal(0, RunDocs(input, output, "--format", "markdown", "--no-verification-status"));

        var readme = File.ReadAllText(Path.Combine(output, "README.md"));
        Assert.Contains("| Module | Summary |", readme, StringComparison.Ordinal);
        Assert.DoesNotContain("Status", readme, StringComparison.Ordinal);
    }
}
