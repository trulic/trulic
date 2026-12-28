using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The evidence summary at the start of each module page (#1047, ADR-0076): the build verdict apart from each
/// claim's result, and each count reconciled with the results the build recorded in Markdown, HTML and JSON.
/// </summary>
public sealed class ModuleEvidenceSummaryTests : IDisposable
{
    private const string RushFee = """
        module Shipping.Rates

        pure Fee(rush: Boolean): Integer {
          return rush ? 12 : 5

          verify "standard" {
            (false) == 5
          }
        }
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-summary-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void RushFee_ShowsTheUnvisitedOutcome_UntilTheRowIsAdded()
    {
        Write("Rates.trulic", RushFee);
        Assert.Equal(1, Compile());
        Assert.Equal(new[]
        {
            "- **Build:** failed in this module (`TRULIC3005`)",
            "- **Examples:** 1 passed ([Fee] 1)",
            "- **Claims about all inputs:** none",
            "- **Outcomes:** 1 of 2 with passing evidence (1 by examples: [Fee] 1) · 1 reached by no example: [Fee] line 4",
            "- **Would we notice a change?** [1 change] · 1 detected",
            "- **Assumptions and limits:** none listed in the trust report",
        }, Summary("Shipping.Rates"));
        AssertReconciles("Shipping.Rates", "examples verified 1; outcomes ByExample 1, None 1");

        Write("Rates.trulic", RushFee.Replace("(false) == 5", "(false) == 5\n    (true) == 12", StringComparison.Ordinal));
        Assert.Equal(0, Compile());
        Assert.Equal(new[]
        {
            "- **Build:** passed",
            "- **Examples:** 2 passed ([Fee] 2)",
            "- **Claims about all inputs:** none",
            "- **Outcomes:** 2 of 2 with passing evidence (2 by examples: [Fee] 2)",
            "- **Would we notice a change?** [1 change] · 1 detected",
            "- **Assumptions and limits:** none listed in the trust report",
        }, Summary("Shipping.Rates"));
        AssertReconciles("Shipping.Rates", "examples verified 2; outcomes ByExample 2");
        Assert.Equal("- **Outcomes:** 2 of 2 with passing evidence (2 by examples: [Fee](Shipping.Rates.md#/declarations/function/466565) 2)",
            Assert.Single(Page("Shipping.Rates").Split('\n'), line => line.StartsWith("- **Outcomes:**", StringComparison.Ordinal)));
    }

    /// <summary>An example that reached an arm and failed is not a visit that left the arm without a row (#1875).
    /// Before the fix the rule credited the failed row as the evidence of the arm.</summary>
    [Fact]
    public void AFailedExample_IsKeptApartFromAnUnvisitedOutcome()
    {
        Write("Rates.trulic", """
            module Dx.Rates

            pure Band(n: Integer): Boolean {
              return match n {
                < 0 => true
                _ => false
              }

              verify "boundary" {
                (-1) == false
                (0) == false
              }
            }
            """);
        Assert.Equal(1, Compile());
        Assert.Equal(new[]
        {
            "- **Build:** failed in this module (`TRULIC3005`; `verify.failOn` rejects 1 failed example [Band “boundary”, row 1])",
            "- **Examples:** 1 passed ([Band] 1) · 1 failed: [Band “boundary”, row 1]",
            "- **Claims about all inputs:** none",
            "- **Outcomes:** 1 of 2 with passing evidence (1 by examples: [Band] 1) · 1 reached only by a failed example: [Band “boundary”, row 1]",
            "- **Would we notice a change?** not measured: [Band]",
            "- **Assumptions and limits:** none listed in the trust report",
        }, Summary("Dx.Rates"));
        AssertReconciles("Dx.Rates", "examples failed 1, verified 1; outcomes ByExample 1, UnverifiedOnly 1");
        Assert.Equal("| `< 0` | `true` | [\"boundary\", row 1](Dx.Rates.md#/functions/Band/verify/1/row/1) (failed) |",
            Assert.Single(Page("Dx.Rates").Split('\n'), line => line.StartsWith("| `< 0` |", StringComparison.Ordinal)));

        var arm = Module("Dx.Rates")["evidence"]!["outcomes"]!.AsArray().Single(o => o!["id"]!["ordinal"]!.GetValue<int>() == 0)!;
        Assert.Equal("ByExample", arm["evidence"]!.GetValue<string>());
        Assert.Equal("UnverifiedOnly", arm["obligation"]!.GetValue<string>());
        Assert.Equal("Band_boundary_Case1", Assert.Single(arm["failedBy"]!.AsArray())!["entry"]!.GetValue<string>());
        Assert.Single(Regex.Matches(Generated("index.html"), Regex.Escape("<p class=\"gap uncovered\">One outcome lacks verified evidence.</p>")));
    }

    /// <summary>A failed row in a transition block reached its arrow but is not its evidence, as in the rule table.</summary>
    [Fact]
    public void AFailedTransitionRow_IsMarkedInTheStateTable()
    {
        Write("Door.trulic", """
            module Dx.Door

            union Door {
              Closed
              Locked

              transitions {
                Lock(turns: Integer) {
                  Closed => Locked when turns > 1
                  Closed => unchanged
                }

                verify "locking" {
                  Lock(Closed, 2) == Door.Closed
                  Lock(Closed, 1) == Door.Closed
                }
              }
            }
            """);
        Assert.Equal(1, Compile());
        Assert.Equal("| `Closed` | → `Locked` when `turns > 1` \\[[\"locking\", row 1](Dx.Door.md#/unions/Door/verify/1/row/1) (failed)\\]; "
            + "keeps `Closed` (plain arrow; no row owed) \\[[\"locking\", row 2](Dx.Door.md#/unions/Door/verify/1/row/2)\\] |",
            Assert.Single(Page("Dx.Door").Split('\n'), line => line.StartsWith("| `Closed` |", StringComparison.Ordinal)));
        Assert.Equal("- **Outcomes:** 2 of 4 with passing evidence (2 by examples: [Door] 2) · 2 reached only by a failed example: [Door “locking”, row 1]",
            Assert.Single(Summary("Dx.Door"), line => line.StartsWith("- **Outcomes:**", StringComparison.Ordinal)));
        AssertReconciles("Dx.Door", "examples failed 1, verified 1; outcomes ByExample 2, UnverifiedOnly 2");
    }

    /// <summary>An outcome that Z3 proves unreachable links to its declaration and line, as a gap does.</summary>
    [Fact]
    public void AProvedUnreachableOutcome_LinksToItsLine()
    {
        Write("Rates.trulic", """
            module Shipping.Rates

            pure Fee(kg: Integer): Integer {
              if (kg > 20) {
                return 12
              }
              if (kg > 30) {
                return 20
              }
              return 5

              verify "rates" {
                (10) == 5
                (25) == 12
              }
            }
            """);
        Assert.Equal(1, Compile());
        Assert.Equal("- **Outcomes:** 3 of 4 with passing evidence (3 by examples: [Fee](Shipping.Rates.md#/declarations/function/466565) 3) · "
            + "1 proved unreachable: [Fee](Shipping.Rates.md#/declarations/function/466565) line 7",
            Assert.Single(Page("Shipping.Rates").Split('\n'), line => line.StartsWith("- **Outcomes:**", StringComparison.Ordinal)));
        AssertReconciles("Shipping.Rates", "examples verified 2; outcomes ByExample 3, Dead 1");
    }

    /// <summary>A refactor that turns a proof into samples shows the sample count and scope (#1886).</summary>
    [Fact]
    public void APriceLaw_ThatFallsFromProofToSamples_SaysSo()
    {
        const string rates = """
            module Shipping.Rates

            pure Fee(kg: Integer): Integer {
              return kg > 20 ? 12 : 5

              verify "rates" {
                (10) == 5
                (20) == 5
                (30) == 12
              }
              verify "price" forall (kg) {
                (kg) == (kg <= 20 ? 5 : 12)
              }
            }
            """;
        Write("Rates.trulic", rates);
        Assert.Equal(0, Compile());
        Assert.Equal("- **Claims about all inputs:** 1 proven: [Fee “price”] `forall (kg)`", Summary("Shipping.Rates")[2]);
        Assert.Equal("- **Assumptions and limits:** none listed in the trust report", Summary("Shipping.Rates")[5]);

        Write("Rates.trulic", rates.Replace("module Shipping.Rates\n", "module Shipping.Rates\n\nimport Shipping.Limits\n", StringComparison.Ordinal)
            .Replace("kg > 20", "kg > Limit()", StringComparison.Ordinal));
        Write("Limits.trulic", """
            module Shipping.Limits

            pure Limit(): Integer {
              return 20

              verify "shipping limit" {
                () == 20
              }
            }
            """);
        Assert.Equal(0, Compile());
        Assert.Equal(new[]
        {
            "- **Build:** passed",
            "- **Examples:** 3 passed ([Fee] 3)",
            "- **Claims about all inputs:** 1 sampled: [Fee “price”] `forall (kg)` on 200 cases",
            "- **Outcomes:** 2 of 2 with passing evidence (2 by examples: [Fee] 2)",
            "- **Would we notice a change?** [1 change] · 1 detected",
            "- **Assumptions and limits:** [1 sampled]",
        }, Summary("Shipping.Rates"));
        AssertReconciles("Shipping.Rates", "examples verified 3; forall sampled 1; outcomes ByExample 2");
    }

    [Fact]
    public void AModuleWithoutClaims_SaysItHasNone_AndAModuleTheBuildDidNotVerify_SaysItsClaimsDidNotRun()
    {
        Write("Plain.trulic", """
            module Demo.Plain

            shape Address {
              Street: String
            }
            """);
        Assert.Equal(0, Compile());
        Assert.Equal(new[]
        {
            "- **Build:** passed",
            "- **Examples:** none",
            "- **Claims about all inputs:** none",
            "- **Outcomes:** no branch outcomes to cover",
            "- **Would we notice a change?** no changes tested",
            "- **Assumptions and limits:** none listed in the trust report",
        }, Summary("Demo.Plain"));
        AssertReconciles("Demo.Plain", "");

        Write("Broken.trulic", """
            module Demo.Broken
            import Demo.Plain
            shape Holder { Value: Missing }
            """);
        Assert.Equal(1, Compile());
        Assert.Equal(new[]
        {
            "- **Build:** failed in another part of this build ([Modules])",
            "- **Claims:** not run in this build",
        }, Summary("Demo.Plain"));
        Assert.Null(Module("Demo.Plain")["summary"]);
    }

    /// <summary>In a workspace, each member's page keeps its project, its file and its own verdict.</summary>
    [Fact]
    public void AFailedWorkspaceMember_KeepsItsIdentity_AndItsNeighbourSaysTheFailureIsElsewhere()
    {
        Write("trulic.json", """{"projects":["good","bad"],"docs":{"source":"links","formats":["markdown","json","html"]}}""");
        Write("good/trulic.json", "{}");
        Write("bad/trulic.json", "{}");
        Write("good/Plain.trulic", """
            module Demo.Plain

            pure Id(n: Integer): Integer {
              return n

              verify "same" {
                (1) == 1
              }
            }
            """);
        Write("bad/Rates.trulic", RushFee);
        Assert.Equal(1, CliCommandHarness.RunIn<CompileCommand>(_root, "compile").ExitCode);

        var bad = Page("Shipping.Rates");
        Assert.Contains("[Source file](../../bad/Rates.trulic)", bad, StringComparison.Ordinal);
        Assert.Contains("_Project: `bad`_", bad, StringComparison.Ordinal);
        Assert.Equal("- **Build:** failed in this module (`TRULIC3005`)", Summary("Shipping.Rates")[0]);
        Assert.Equal("bad", Module("Shipping.Rates")["project"]!.GetValue<string>());
        Assert.Contains("_Project: `good`_", Page("Demo.Plain"), StringComparison.Ordinal);
        Assert.Equal("- **Build:** failed in another part of this build ([Modules])", Summary("Demo.Plain")[0]);
        AssertReconciles("Shipping.Rates", "examples verified 1; outcomes ByExample 1, None 1");
        AssertReconciles("Demo.Plain", "examples verified 1");

        // Both pages name the one build that produced them.
        var source = Docs()["revision"]!["sourceDigest"]!.GetValue<string>()[..12];
        Assert.All(new[] { bad, Page("Demo.Plain") },
            page => Assert.Contains($"**Evidence in this build** · source `{source}`", page, StringComparison.Ordinal));
    }

    private const string PriceLaw = """
        module Shipping.Rates

        import Shipping.Limits

        pure Fee(kg: Integer): Integer {
          return kg > Limit() ? 12 : 5

          verify "rates" {
            (10) == 5
            (20) == 5
            (30) == 12
          }
          verify "price" forall (kg) {
            (kg) == (kg <= 20 ? 5 : 12)
          }
        }
        """;

    private const string Limits = """
        module Shipping.Limits

        pure Limit(): Integer {
          return 20

          verify "shipping limit" {
            () == 20
          }
        }
        """;

    /// <summary>A claim that <c>verify.failOn</c> rejects fails the build in the module that holds it, and only there
    /// (#1949). The claim keeps its own result, and a permissive set passes the build from the same cached results.</summary>
    [Theory]
    [InlineData("sampled")]
    [InlineData("refused")]
    public void AClaimThatFailOnRejects_FailsTheBuildInItsOwnModuleOnly(string state)
    {
        var sampled = state == "sampled";
        var (owner, other) = sampled ? ("Shipping.Rates", "Shipping.Limits") : ("Test.Verify.Refused", "Test.Verify.Other");
        if (sampled)
        {
            Write("Rates.trulic", PriceLaw);
            Write("Limits.trulic", Limits);
        }
        else
        {
            Write("Half.trulic", CompileCommandTests.RefusedModule);
            Write("Other.trulic", """
                module Test.Verify.Other

                pure Id(n: Integer): Integer {
                  return n

                  verify "same" {
                    (1) == 1
                  }
                }
                """);
        }
        var claim = sampled ? "[Fee “price”]" : "[Half “refused: neither tier answers”]";
        var forallLine = sampled
            ? "- **Claims about all inputs:** 1 sampled: [Fee “price”] `forall (kg)` on 200 cases"
            : "- **Claims about all inputs:** 1 refused: [Half “refused: neither tier answers”] `forall (n, note, scope: SampleScope) where scope.Values == scope.Values`";
        void Strict(string failOn) =>
            Write("trulic.json", """{"verify":{"failOn":[""" + failOn + """]},"docs":{"formats":["markdown","json","html"]}}""");

        foreach (var (failOn, exit) in new[] { ($"\"failed\",\"unverified\",\"{state}\"", 1), ("\"failed\",\"unverified\"", 0), ($"\"failed\",\"unverified\",\"{state}\"", 1) })
        {
            Strict(failOn);
            Assert.Equal(exit, Compile());
            Assert.Equal(forallLine, Summary(owner)[2]);
            var build = Docs()["build"]!;
            if (exit == 0)
            {
                Assert.Equal("passed", build["outcome"]!.GetValue<string>());
                Assert.Null(build["rejectedClaims"]);
                Assert.Equal("- **Build:** passed", Summary(owner)[0]);
                Assert.Equal("- **Build:** passed", Summary(other)[0]);
                Assert.DoesNotContain("**Build failed:**", Page(owner), StringComparison.Ordinal);
                continue;
            }

            var rejected = Assert.Single(build["rejectedClaims"]!.AsArray())!;
            Assert.Equal(sampled
                    ? """{"module":"Shipping.Rates","target":"Shipping.Rates.Fee","entry":"forall_Fee_price","state":"sampled","rule":"failOn"}"""
                    : """{"module":"Test.Verify.Refused","target":"Test.Verify.Refused.Half","entry":"forall_Half_refused__neither_tier_answers","state":"refused","rule":"failOn"}""",
                rejected.ToJsonString());
            Assert.Equal($"- **Build:** failed in this module (`verify.failOn` rejects 1 {state} claim {claim})", Summary(owner)[0]);
            Assert.Equal(new[]
            {
                "> **Build failed:** This module fails this `trulic compile` attempt and does not authorize release.",
                ">",
                $"> - `verify.failOn` rejects 1 {state} claim {claim}",
            }, Page(owner).Split('\n').Where(line => line.StartsWith('>')).Select(line => Regex.Replace(line, @"\]\([^)]*\)", "]")));
            Assert.Equal("- **Build:** failed in another part of this build ([Modules])", Summary(other)[0]);
            Assert.Contains("> **Build failed:** Another part of this `trulic compile` attempt failed", Page(other), StringComparison.Ordinal);

            var readme = Generated("README.md").Split('\n');
            Assert.EndsWith("(**build failed**: 1 rejected result)", Assert.Single(readme, line => line.Contains($"]({owner}.md)", StringComparison.Ordinal)), StringComparison.Ordinal);
            Assert.DoesNotContain("build failed", Assert.Single(readme, line => line.Contains($"]({other}.md)", StringComparison.Ordinal)), StringComparison.Ordinal);

            var html = Generated("index.html");
            var section = html[html.IndexOf($"<section id=\"m-{owner}\"", StringComparison.Ordinal)..];
            Assert.Contains($"verify.failOn</code> rejects 1 {state} claim <a href=\"#m-{owner}/functions/", section[..section.IndexOf("evidence-summary", StringComparison.Ordinal)], StringComparison.Ordinal);
            AssertReconciles(owner, sampled ? "examples verified 3; forall sampled 1; outcomes ByExample 2" : "examples verified 1; forall refused 1");
        }
    }

    /// <summary>A failed example fails the build even when <c>verify.failOn</c> is empty, because its declaration skips
    /// mutation analysis. The module that holds it owns the failure.</summary>
    [Fact]
    public void AFailedExample_UnderAnEmptyFailOn_FailsItsOwnModule()
    {
        Write("trulic.json", """{"verify":{"failOn":[]},"docs":{"formats":["markdown","json","html"]}}""");
        Write("Bad.trulic", """
            module Test.Verify.Fail

            pure Double(n: Rational): Rational {
              return n * 2

              verify "wrong expectation" {
                (3) == 7
              }
            }
            """);
        Write("Other.trulic", """
            module Test.Verify.Other

            pure Id(n: Integer): Integer {
              return n

              verify "same" {
                (1) == 1
              }
            }
            """);
        Assert.Equal(1, Compile());
        Assert.Equal("- **Build:** failed in this module (1 failed example skips mutation analysis [Double “wrong expectation”, row 1])",
            Summary("Test.Verify.Fail")[0]);
        Assert.Equal("- **Build:** failed in another part of this build ([Modules])", Summary("Test.Verify.Other")[0]);
        Assert.Equal("""{"module":"Test.Verify.Fail","target":"Test.Verify.Fail.Double","entry":"Double_wrong_expectation","state":"failed","rule":"greenBaseline"}""",
            Assert.Single(Docs()["build"]!["rejectedClaims"]!.AsArray())!.ToJsonString());
        AssertReconciles("Test.Verify.Fail", "examples failed 1");
    }

    /// <summary>A transition that breaks an invariant fails a verification condition that the summary does not list.
    /// The page names the declaration that holds it, not the internal entry of the condition.</summary>
    [Fact]
    public void ARejectedVerificationCondition_NamesItsDeclaration()
    {
        Write("trulic.json", """{"docs":{"formats":["markdown","json"]}}""");
        Write("Account.trulic", """
            module Test.InvEdit

            union S { Pending, Active }

            shape Account {
              Balance: Integer
              Status: S

              transitions on Status {
                Deposit(amount: Integer) {
                  Active => Active
                    with { Balance: Balance - amount }
                }
              }

              check Balance >= 0 rejects Bad("neg")
            }
            """);
        Assert.Equal(1, Compile());
        var rejected = Assert.Single(Docs()["build"]!["rejectedClaims"]!.AsArray())!;
        Assert.Equal(("Test.InvEdit", "failed", "failOn"),
            ((string)rejected["module"]!, (string)rejected["state"]!, (string)rejected["rule"]!));
        Assert.Equal("- **Build:** failed in this module (`TRULIC3005`, `TRULIC3020`; `verify.failOn` rejects 1 failed verification condition of `Account.Deposit`)",
            Summary("Test.InvEdit")[0]);
        Assert.Contains("- [`Test.InvEdit`](Test.InvEdit.md) _[no claims]_ (**build failed**: 4 errors, 1 rejected result)", Generated("README.md").Split('\n'));
    }

    /// <summary>In a workspace, a member whose claim <c>verify.failOn</c> rejects owns the failure, and its
    /// neighbour does not.</summary>
    [Fact]
    public void AWorkspaceMember_ThatFailOnRejects_OwnsTheFailure()
    {
        Write("trulic.json", """{"projects":["good","strict"],"docs":{"formats":["markdown","json","html"]}}""");
        Write("good/trulic.json", "{}");
        Write("strict/trulic.json", """{"verify":{"failOn":["failed","unverified","sampled"]}}""");
        Write("good/Plain.trulic", """
            module Demo.Plain

            pure Id(n: Integer): Integer {
              return n

              verify "same" {
                (1) == 1
              }
            }
            """);
        Write("strict/Limits.trulic", Limits);
        Write("strict/Rates.trulic", PriceLaw);
        Assert.Equal(1, Compile());
        Assert.Equal("- **Build:** failed in this module (`verify.failOn` rejects 1 sampled claim [Fee “price”])", Summary("Shipping.Rates")[0]);
        Assert.Equal("- **Build:** failed in another part of this build ([Modules])", Summary("Shipping.Limits")[0]);
        Assert.Equal("- **Build:** failed in another part of this build ([Modules])", Summary("Demo.Plain")[0]);
        Assert.Equal("Shipping.Rates", Assert.Single(Docs()["build"]!["rejectedClaims"]!.AsArray())!["module"]!.GetValue<string>());
    }

    private void Write(string name, string text)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(Path.Combine(_root, "trulic.json")) && name != "trulic.json")
            File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["markdown","json","html"]}}""");
        File.WriteAllText(path, text);
    }

    private int Compile() => CliCommandHarness.RunIn<CompileCommand>(_root, "compile").ExitCode;

    private string Generated(string name) => File.ReadAllText(Path.Combine(_root, "docs", "generated", name));

    private string Page(string module) => Generated(module + ".md");

    private JsonNode Docs() => JsonNode.Parse(Generated("docs.json"))!;

    private JsonNode Module(string name) => Docs()["modules"]!.AsArray().Single(m => m!["name"]!.GetValue<string>() == name)!;

    /// <summary>The summary's lines, each link reduced to its text.</summary>
    private string[] Summary(string module) => SummaryLines(Page(module))
        .Select(line => Regex.Replace(line, @"\]\([^)]*\)", "]")).ToArray();

    private static IEnumerable<string> SummaryLines(string page) => page.Split('\n')
        .SkipWhile(line => !line.StartsWith("**Evidence in this build**", StringComparison.Ordinal))
        .Skip(2).TakeWhile(line => line.Length > 0);

    /// <summary>The counts by result, from the results the module's JSON records wherever they sit, agree with
    /// the expected counts and with the summary's lists. The HTML guide's summary reads as the Markdown one, and
    /// each summary link reaches one anchor on the page.</summary>
    private void AssertReconciles(string name, string expected)
    {
        var module = Module(name);
        var tree = module.AsObject().Where(p => p.Key != "summary").Select(p => p.Value).OfType<JsonNode>().ToList();
        var nodes = tree.SelectMany(Descendants).ToList();
        string Tally(string label, IEnumerable<string> kinds)
        {
            var groups = kinds.GroupBy(kind => kind, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => $"{g.Key} {g.Count()}").ToList();
            return groups.Count == 0 ? "" : label + " " + string.Join(", ", groups);
        }
        string Join(params string[] parts) => string.Join("; ", parts.Where(part => part.Length > 0));

        var examples = nodes.OfType<JsonObject>().Where(o => o["example"] is JsonObject)
            .Select(o => o["example"]!["result"]!["kind"]!.GetValue<string>());
        var forall = nodes.OfType<JsonObject>().Where(o => o["forallClaims"] is JsonArray)
            .SelectMany(o => o["forallClaims"]!.AsArray()).Select(c => c!["result"]!["kind"]!.GetValue<string>());
        var outcomes = module["evidence"]?["outcomes"]?.AsArray().Select(o => o!["obligation"]!.GetValue<string>()) ?? [];
        Assert.Equal(expected, Join(Tally("examples", examples), Tally("forall", forall), Tally("outcomes", outcomes)));

        var summary = module["summary"]!;
        Assert.Equal(Join(Tally("examples", summary["examples"]!.AsArray().Select(e => e!["result"]!["kind"]!.GetValue<string>())),
                Tally("forall", summary["forallClaims"]!.AsArray().Select(e => e!["result"]!["kind"]!.GetValue<string>()))),
            Join(Tally("examples", examples), Tally("forall", forall)));

        var page = Page(name);
        foreach (var fragment in Regex.Matches(string.Join("\n", SummaryLines(page)), Regex.Escape(name + ".md#") + "([^)]+)\\)").Select(m => m.Groups[1].Value))
            Assert.Equal(1, Regex.Count(page, Regex.Escape($"<a id=\"{fragment}\"></a>")));

        var html = Generated("index.html");
        var section = html[html.IndexOf($"<section id=\"m-{name}\"", StringComparison.Ordinal)..];
        var block = section[section.IndexOf("<section class=\"evidence-summary\">", StringComparison.Ordinal)..];
        block = block[..block.IndexOf("</section>", StringComparison.Ordinal)];
        var header = page.Split('\n').Single(line => line.StartsWith("**Evidence in this build**", StringComparison.Ordinal));
        Assert.Equal(Text(Regex.Replace(header + " " + string.Join(" ", SummaryLines(page)), @"\]\([^)]*\)", "]")
                .Replace("**", "").Replace("`", "").Replace("[", "").Replace("]", "").Replace("- ", "")),
            Text(WebUtility.HtmlDecode(Regex.Replace(block, "<[^>]+>", ""))));
    }

    private static string Text(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    private static IEnumerable<JsonNode> Descendants(JsonNode node)
    {
        yield return node;
        var children = node switch
        {
            JsonObject o => o.Select(p => p.Value),
            JsonArray a => a,
            _ => [],
        };
        foreach (var child in children.OfType<JsonNode>())
            foreach (var descendant in Descendants(child))
                yield return descendant;
    }
}
