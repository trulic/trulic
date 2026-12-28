using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// End-to-end coverage for the generated index page (#787) — the half of the
/// contract that only exists in the build (<see cref="CompileCommand"/>) and
/// cannot go red from the emitter's side: which file the build writes, and
/// whether the links it renders point at files that same build produced.
/// </summary>
public sealed class DocsIndexTests : IDisposable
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
        {
          return n * 2

          verify "doubles its input" {
            (3) == 6
          }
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
        {
          return n

          verify "returns its input" {
            (1) == 1
          }
        }
        """;

    // The collection-bearing scope prevents proof; the raw String binding
    // also prevents sampling, while the concrete row passes.
    private const string RefusedModule = """
        module Test.Index.Refused

        pure Half(n: Decimal, note: String): Rational
        {
          return n / 2.0 rounded HalfUp to 2

          verify "concrete case" {
            (11.23, "a") == 5.62
          }
          verify "halving rounds" forall (n, note, scope: SampleScope) where scope.Values == scope.Values {
            (n, note) == n / 2.0 rounded HalfUp to 2
          }
        }
        shape SampleScope { Values: List<Integer> }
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
            Finish {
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
        {
          return n * 2

          verify "pending" {
          }
          verify "doubles" {
            (3) == 6
          }
        }
        """;

    private (string input, string output) Workspace(params string[] modules) =>
        WorkspaceWith("{}", modules);

    private (string input, string output) WorkspaceWith(string config, params string[] modules)
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-index-" + Guid.NewGuid().ToString("N"));
        _roots.Add(root);
        var input = root;
        var output = Path.Combine(root, "docs", "generated");
        Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "trulic.json"), config);
        for (var i = 0; i < modules.Length; i++)
            File.WriteAllText(Path.Combine(input, $"M{i}.trulic"), modules[i]);
        return (input, output);
    }

    private static int Build(string input)
    {
        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(input, "compile", "--no-explore");
        return exit;
    }

    [Fact]
    public void EventCasesLinkFunctionsAndFactGroupsInAllFormats()
    {
        var (input, output) = WorkspaceWith("""{ "docs": { "formats": ["markdown", "json", "html"] } }""",
            """
            module Shop.Events
            union Notice { Sent, Lost }
            pure Send(n: Integer): Integer {
              emit Notice.Sent
              return n
              verify "sent" { (1) == 1 emits [Notice.Sent] }
            }
            """,
            """
            module Shop.Read
            import Shop.Events
            shape Log {
              Count: Integer
              transitions {
                init { Count: 0 }
                Notice {
                  Sent: _ => with { Count: Count + 1 }
                  Lost: _ => unchanged
                }
                verify "count" { [Notice.Sent, Notice.Lost] is { Count: 1 } }
              }
            }
            """);
        Assert.Equal(0, Build(input));
        string Read(string file) => File.ReadAllText(Path.Combine(output, file));
        var index = Read("README.md");
        Assert.Contains("[Event flow](EVENT-FLOW.md)", index, StringComparison.Ordinal);
        var page = Read("EVENT-FLOW.md");
        const string send = "[Shop.Events.Send](Shop.Events.md#/declarations/function/53656e64)";
        const string log = "[Shop.Read.Log](Shop.Read.md#/declarations/shape/4c6f67)";
        const string notice = "Shop.Events.md#/declarations/union/4e6f74696365";
        Assert.Equal([
            $"| [Shop.Events.Notice.Lost]({notice}) | Host supplied | {log} |",
            $"| [Shop.Events.Notice.Sent]({notice}) | {send} | {log} |",
        ], page.Split('\n').Where(line => line.StartsWith("| [", StringComparison.Ordinal)));
        Assert.Equal("""
            flowchart LR
                e0(["Shop.Events.Notice.Lost"])
                host["Host"]
                host --> e0
                n0["Shop.Read.Log"]
                e0 --> n0
                e1(["Shop.Events.Notice.Sent"])
                n1["Shop.Events.Send"]
                n1 --> e1
                e1 --> n0
            """, page.Split("```mermaid\n")[1].Split("\n```")[0]);
        const string sent = "**Event** · [Shop.Events.Notice.Sent](EVENT-FLOW.md)";
        const string lost = "**Event** · [Shop.Events.Notice.Lost](EVENT-FLOW.md)";
        string[] Links(string file) => Read(file).Split('\n').Where(l => l.StartsWith("**Event**", StringComparison.Ordinal)).ToArray();
        Assert.Equal([
            $"{sent} · Handled by {log}",
            $"{lost} · Host supplied · Handled by {log}",
            $"{sent} · Emitted by {send} · Handled by {log}",
        ], Links("Shop.Events.md"));
        Assert.Equal([$"{lost} · Host supplied", $"{sent} · Emitted by {send}"], Links("Shop.Read.md"));
        var html = Read("index.html");
        Assert.Contains("href=\"#event-flow\"", html, StringComparison.Ordinal);
        Assert.Equal(1, Regex.Count(html, "id=\"event-flow\""));
        foreach (Match link in Regex.Matches(page, @"\]\(([^)]+)\.md#([^)]+)\)"))
        {
            var destination = $"m-{link.Groups[1].Value}{link.Groups[2].Value}";
            Assert.Contains($"href=\"#{destination}\"", html, StringComparison.Ordinal);
            Assert.Equal(1, Regex.Count(html, Regex.Escape($"id=\"{destination}\"")));
        }
        using var doc = JsonDocument.Parse(Read("docs.json"));
        Assert.Equal(["Lost", "Sent"], doc.RootElement.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("case").GetString()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeclarationLinks_ResolveThroughDocsOutput_AndRepeatDeterministically(bool reverse)
    {
        var imports = reverse ? "import Links.Right as R { Item, Leaf }\nimport Links.Left" : "import Links.Left\nimport Links.Right as R { Item, Leaf }";
        var (input, output) = WorkspaceWith("""{ "docs": { "formats": ["markdown", "json", "html"] } }""",
            "module Links.Left\nprivate shape Item { V: Integer }",
            "module Links.Right\nshape Item { V: String }\npure Item(n: Integer): Integer {\n  return n\n\n  verify \"one\" { (1) == 1 }\n}\npure Leaf(n: Integer): Integer {\n  return n\n\n  verify \"one\" { (1) == 1 }\n}",
            $"module Links.Use\n{imports}\nshape Box {{ Value: List<Option<Item>> }}\nunion Event {{ Added(Value: Item) }}\ntype Local: Item\npure Run(n: Integer): Integer {{\n  return R.Item(R.Leaf(n)) + R.Leaf(n)\n\n  verify \"two\" {{ (1) == 2 }}\n}}");
        Assert.Equal(0, Build(input));
        var first = Directory.GetFiles(output).Order(StringComparer.Ordinal).ToDictionary(p => Path.GetFileName(p)!, File.ReadAllText);
        using var json = JsonDocument.Parse(first["docs.json"]);
        Assert.Equal(Trulic.Compiler.Docs.DocSystem.ArtifactVersion, json.RootElement.GetProperty("version").GetString());
        Assert.Equal(["Links.Right:function:Item:Links.Use", "Links.Right:function:Leaf:Links.Use", "Links.Right:shape:Item:Links.Use"],
            json.RootElement.GetProperty("referenceIndex").EnumerateArray().Select(e =>
                e.GetProperty("module").GetString() + ":" + e.GetProperty("kind").GetString() + ":" + e.GetProperty("name").GetString() + ":" + string.Join(',', e.GetProperty("referencedBy").EnumerateArray().Select(n => n.GetString()))));
        foreach (var page in first.Where(p => p.Key!.EndsWith(".md", StringComparison.Ordinal)))
            foreach (Match link in Regex.Matches(page.Value, @"\]\(([^)]+\.md)(#[^)]*)?\)"))
            {
                Assert.True(first.TryGetValue(link.Groups[1].Value, out var destination), link.Value);
                if (!link.Groups[2].Success) continue;
                var anchor = link.Groups[2].Value[1..];
                Assert.Equal(1, Regex.Count(destination!, Regex.Escape($"<a id=\"{anchor}\"></a>")));
                var module = Path.GetFileNameWithoutExtension(link.Groups[1].Value);
                Assert.Equal(1, Regex.Count(first["index.html"], Regex.Escape($"id=\"m-{module}{anchor}\"")));
            }
        Assert.Equal(0, Build(input));
        Assert.Equal(first, Directory.GetFiles(output).Order(StringComparer.Ordinal).ToDictionary(p => Path.GetFileName(p)!, File.ReadAllText));
    }

    [Theory]
    [InlineData("Item", "shape", "let item = Item { V: n }; return item.V;")]
    [InlineData("Flag", "enum", "let flag = Flag.On; return n;")]
    public void BodyOnlyTypeReferences_KeepTheImportUsedThroughDocsOutput(string name, string kind, string body)
    {
        var (input, output) = WorkspaceWith("""{ "docs": { "formats": ["markdown", "json", "html"] } }""",
            "module Links.Library\nshape Item { V: Integer\nexample One { V: 1 } }\nenum Flag { On\nOff }",
            "module Links.Unused\nshape Spare { V: Integer }",
            $"module Links.Use\nimport Links.Library\nimport Links.Unused\npure Run(n: Integer): Integer {{\n  {body}\n\n  verify \"one\" {{ (1) == 1 }}\n}}");
        var (exit, transcript) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");
        Assert.True(exit == 0, transcript);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "docs.json")));
        var root = json.RootElement;
        Assert.Equal([$"Links.Library:{kind}:{name}:Links.Use"], root.GetProperty("referenceIndex").EnumerateArray().Select(e =>
            $"{e.GetProperty("module").GetString()}:{e.GetProperty("kind").GetString()}:{e.GetProperty("name").GetString()}:{string.Join(',', e.GetProperty("referencedBy").EnumerateArray().Select(n => n.GetString()))}"));
        var declarations = root.GetProperty("modules").EnumerateArray().SelectMany(m => m.GetProperty("declarationLinks").EnumerateArray()).ToList();
        Assert.Equal([$"{name}:Links.Use"], declarations.Where(d => d.GetProperty("usedBy").GetArrayLength() > 0).Select(d =>
            d.GetProperty("target").GetProperty("name").GetString() + ":" + string.Join(',', d.GetProperty("usedBy").EnumerateArray().Select(n => n.GetString()))));
        Assert.All(declarations, d => { Assert.Empty(d.GetProperty("calls").EnumerateArray()); Assert.Empty(d.GetProperty("calledBy").EnumerateArray()); });
        Assert.Equal("**Imports:** [Links.Library](Links.Library.md), [Links.Unused](Links.Unused.md)",
            File.ReadAllLines(Path.Combine(output, "Links.Use.md")).Single(line => line.StartsWith("**Imports:**", StringComparison.Ordinal)));
    }

    /// <summary>A file system that ignores case has one file for <c>Glossary.md</c> and <c>GLOSSARY.md</c>.</summary>
    [Theory]
    [InlineData("GLOSSARY")]
    [InlineData("Glossary")]
    public void AModuleNamedAsTheGlossary_KeepsItsPage(string name)
    {
        var (input, output) = WorkspaceWith("""{ "docs": { "formats": ["markdown", "html"] } }""",
            $"module {name}\nshape Thing {{ V: Integer\nexample One {{ V: 1 }} }}");

        Assert.Equal(0, Build(input));

        Assert.Equal(["GLOSSARY-VIEW.md", $"{name}.md", "README.md", "index.html"],
            Directory.GetFiles(output).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal));
        Assert.StartsWith($"# Module: {name}\n", File.ReadAllText(Path.Combine(output, $"{name}.md")), StringComparison.Ordinal);
        Assert.Contains($"[Thing]({name}.md#", File.ReadAllText(Path.Combine(output, "GLOSSARY-VIEW.md")), StringComparison.Ordinal);
        Assert.Contains("- [Glossary](GLOSSARY-VIEW.md)\n", File.ReadAllText(Path.Combine(output, "README.md")), StringComparison.Ordinal);
        var html = File.ReadAllText(Path.Combine(output, "index.html"));
        Assert.Contains($"<a href=\"#m-{name}/declarations/shape/", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"#glossary\">", html, StringComparison.Ordinal);
    }

    [Fact]
    public void AmbiguousTypes_RefreshFailedDocs_RenderValidModules_AndMarkInvalidUnavailable()
    {
        var (input, output) = WorkspaceWith("""{ "docs": { "formats": ["markdown", "json", "html"] } }""",
            "module Links.Left\nshape Item { V: Integer }",
            "module Links.Right\nshape Item { V: String }",
            "module Links.Use\nimport Links.Left\nimport Links.Right\nshape Box { Value: Item }");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "docs.json"), "existing docs");
        File.WriteAllText(Path.Combine(output, "Links.Use.md"), "stale page");

        Assert.Equal(1, Build(input));

        var files = Directory.GetFiles(output).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["GLOSSARY.md", "Links.Left.md", "Links.Right.md", "README.md", "docs.json", "index.html"], files);

        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "docs.json")));
        var build = json.RootElement.GetProperty("build");
        Assert.Equal("failed", build.GetProperty("outcome").GetString());
        Assert.Equal(["Links.Use"], build.GetProperty("unavailableModules").EnumerateArray().Select(m => m.GetProperty("name").GetString()!).ToArray());
        Assert.Equal("invalid", build.GetProperty("unavailableModules")[0].GetProperty("kind").GetString());
        Assert.Contains(build.GetProperty("diagnostics").EnumerateArray(), d => d.GetProperty("code").GetString() == "TRULIC2082");
        Assert.Equal(["Links.Left", "Links.Right"], json.RootElement.GetProperty("modules").EnumerateArray().Select(m => m.GetProperty("name").GetString()!).ToArray());

        var readme = File.ReadAllText(Path.Combine(output, "README.md"));
        Assert.Contains("Build failed", readme, StringComparison.Ordinal);
        Assert.Contains("Links.Use", readme, StringComparison.Ordinal);
        Assert.Contains("TRULIC2082", readme, StringComparison.Ordinal);
        Assert.Contains("Links.Left.md", readme, StringComparison.Ordinal);
        Assert.Contains("Links.Right.md", readme, StringComparison.Ordinal);

        var html = File.ReadAllText(Path.Combine(output, "index.html"));
        Assert.Contains("Build failed", html, StringComparison.Ordinal);
        Assert.Contains("Links.Use", html, StringComparison.Ordinal);
        Assert.Contains("TRULIC2082", html, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryLinkInTheReadme_ResolvesToAFileTheSameRunWrote()
    {
        // The index and the writer each spell the module page's file name
        // independently; this is the only place they are checked against each
        // other, and a disagreement here is a page of dead links.
        var (input, output) = Workspace(AlphaModule, BetaModule);
        Assert.Equal(0, Build(input));

        var readme = File.ReadAllText(Path.Combine(output, "README.md"));
        var targets = Regex.Matches(readme, @"\]\(([^)]+)\)").Select(m => m.Groups[1].Value).ToList();

        // Two-sided: every link resolves to a file the run wrote, and every
        // page the run wrote is linked. The second direction catches a page
        // emitted and left unreachable, which the first cannot see.
        //
        // It does NOT catch the `module README` collision. The index is
        // excluded by name below because it cannot link itself, and that is
        // exactly the file the collision destroys, so both directions pass
        // while the module page is gone. Separating them needs the artifact
        // count the run REPORTS against the files on disk — it reports two
        // and writes one — and the collision is unfixed by owner ruling.
        var pages = Directory.GetFiles(output, "*.md")
            .Select(Path.GetFileName)
            .Where(f => f is not null)
            .Select(f => f!)
            .ToHashSet(StringComparer.Ordinal);

        // Two module pages, GLOSSARY.md, GOVERNANCE.md, and the index itself.
        Assert.Equal(5, pages.Count);
        Assert.Equal(4, targets.Count);

        foreach (var target in targets)
            Assert.True(File.Exists(Path.Combine(output, target)), $"Index links '{target}', which no file matches.");

        foreach (var page in pages.Where(f => !string.Equals(f, "README.md", StringComparison.Ordinal)))
            Assert.True(targets.Contains(page), $"The run wrote '{page}', which the index does not link.");
    }

    [Fact]
    public void ByDefault_TheStatusColumnCarriesTheModulesWorstOutcome()
    {
        var (input, output) = Workspace(AlphaModule, RefusedModule);
        Assert.Equal(0, Build(input));

        // The refused claim dominates the passing verify row on the same
        // module: presenting this entry as `verified` is exactly the rendering
        // #407 closed one altitude down. Alpha's summary is the first
        // sentence of its rationale only.
        var actual = File.ReadAllText(Path.Combine(output, "README.md"));
        var lines = actual.Split('\n');
        var revisionLine = Assert.Single(lines, l => l.StartsWith("_Revision: source `", StringComparison.Ordinal));
        var normalized = actual.Replace(revisionLine + "\n\n", "", StringComparison.Ordinal);

        Assert.Equal(
            """
            # Modules

            Auto-generated by `trulic compile`. Each build replaces this folder whole, so do not edit or add files here.

            _Numeric model: `exact-rational-v1` (language reference §4.8)._

            ## Weakest evidence

            The build checked these rules least. Start with the first.

            | Rule | What is weak | Next step |
            | --- | --- | --- |
            | [`Test.Index.Refused.Half`](Test.Index.Refused.md#/declarations/function/48616c66) | The claim at 10:3 has no answer | Simplify the claim, or add rows for its cases |

            ## Verification work

            - Results from 1 of 2 modules.
            - Recorded claims 1, unanswered 1, missing independent checks 0.
            - No exploration results.

            ## `Test.Index`

            - [`Alpha`](Test.Index.Alpha.md) _[verified]_ — Alpha's stated reason.
            - [`Refused`](Test.Index.Refused.md) _[refused]_

            ## Derived views

            - [Glossary](GLOSSARY.md)

            ## System evidence

            **Evidence:** no branch outcomes to cover · CC 2; mutation: 5 changes · 5 caught by examples

            """.ReplaceLineEndings("\n"),
            normalized);
    }

    private static string EntryOf(string output, string module) =>
        Assert.Single(
            File.ReadAllText(Path.Combine(output, "README.md")).Split('\n'),
            l => l.Contains($"]({module}.md)", StringComparison.Ordinal));

    [Fact]
    public void TheStatusColumn_SeesAClaimOwnedByADeclarationRatherThanAFunction()
    {
        // The unit fixtures for this hand-build their result rows. This one
        // takes them from the driver, so the rollup is measured against what
        // verification actually files rather than against my reading of it.
        var (input, output) = Workspace(TransitionModule);
        // The claim fails, so the build exits 1, after rendering (#939).
        Assert.Equal(1, Build(input));

        // Neither `no claims` nor `verified`: the module makes exactly one
        // claim and it did not hold.
        Assert.Equal(
            "- [`Test.Index.Transition`](Test.Index.Transition.md) _[failed]_",
            EntryOf(output, "Test.Index.Transition"));
    }

    [Fact]
    public void AModuleWithAnAnsweredAndAnUnansweredClaim_DoesNotReadVerified()
    {
        // The badge summarizes every claim the module declares. With the fold
        // running over the answered ones only, this row read `verified` while
        // an unanswered claim sat on the module — a summary saying more than
        // the run established.
        var (input, output) = Workspace(MixedModule);
        Assert.Equal(0, Build(input));

        Assert.Equal(
            "- [`Test.Index.Mixed`](Test.Index.Mixed.md) _[unverified]_",
            EntryOf(output, "Test.Index.Mixed"));
    }

    [Fact]
    public void AStatusTheIndexShows_IsCarriedByThePageAndTheArtifact()
    {
        // Every other property this PR states about the index reads
        // README.md's own text, so a verdict the index shows and no other
        // surface carries satisfies all of them. This one crosses the
        // artifacts: the index summarizes, the page is where a reader goes
        // next, and docs.json is what a tool reads. A claim the summary
        // condemns has to be findable in both.
        var (input, output) = WorkspaceWith("""{ "docs": { "formats": ["markdown", "json"] } }""", TransitionModule);
        // The claim fails, so the build exits 1, after rendering (#939).
        Assert.Equal(1, Build(input));

        Assert.Contains("_[failed]_", EntryOf(output, "Test.Index.Transition"), StringComparison.Ordinal);

        var page = File.ReadAllText(Path.Combine(output, "Test.Index.Transition.md"));
        Assert.Contains("- **lifecycle** _[failed]_", page, StringComparison.Ordinal);

        using var artifact = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(output, "docs.json")));
        var verification = artifact.RootElement
            .GetProperty("modules")[0]
            .GetProperty("shapes")[0]
            .GetProperty("transitionGraph")
            .GetProperty("verifications")[0];
        Assert.Equal("failed", verification.GetProperty("result").GetProperty("kind").GetString());
    }

    [Fact]
    public void WithoutClaims_RendersNoBadge()
    {
        var (input, output) = Workspace(AlphaModule, RefusedModule);
        using (CompileCommand.WithoutClaims())
            Assert.Equal(0, Build(input));

        Assert.Equal(
            "- [`Alpha`](Test.Index.Alpha.md) — Alpha's stated reason.",
            EntryOf(output, "Test.Index.Alpha"));
        Assert.Equal(
            "- [`Refused`](Test.Index.Refused.md)",
            EntryOf(output, "Test.Index.Refused"));
    }

    [Fact]
    public void WithoutClaims_QualifiesTheVerdictAndSkipsMutation()
    {
        var (input, _) = Workspace(AlphaModule, RefusedModule);
        File.WriteAllText(Path.Combine(input, "mutation-baseline.json"), "unreadable baseline");

        using (CompileCommand.WithoutClaims())
        {
            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");
            Assert.Equal(0, exit);
            Assert.Equal("Build passed (claims not run; mutation not run).",
                output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n')[^1]);
            Assert.False(File.Exists(Path.Combine(input, ".trulic", "mutation-results.json")));
        }
    }
}
