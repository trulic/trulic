using System.Text.Json.Nodes;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>The front page of the guide names the rules that the build checked least, with one next step for each (#2083).</summary>
public sealed class WeakEvidenceTests : IDisposable
{
    private const string Heading = "## Weakest evidence\n\nThe build checked these rules least. Start with the first.\n\n"
        + "| Rule | What is weak | Next step |\n| --- | --- | --- |\n";

    private readonly string _root = Directory.CreateTempSubdirectory("trulic-weak-").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private string Compile(int expected, string config, params string[] args)
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), config);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", args);
        Assert.True(exit == expected, output);
        return output.ReplaceLineEndings("\n");
    }

    private void Write(string name, string source) => File.WriteAllText(Path.Combine(_root, name + ".trulic"), source + "\n");

    private string Guide(string file) => File.ReadAllText(Path.Combine(_root, "docs", "generated", file)).ReplaceLineEndings("\n");

    /// <summary>The section without the anchors, which encode a name.</summary>
    private string Section()
    {
        var index = Guide("README.md");
        var start = index.IndexOf("## Weakest evidence", StringComparison.Ordinal);
        if (start < 0) return "";
        var end = index.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        return System.Text.RegularExpressions.Regex.Replace(index[start..end], @"\.md#[^)]+\)", ".md)");
    }

    private const string Json = """{ "docs": { "formats": ["markdown", "html", "json"] } }""";

    private const string Shop = """
        module Test.Shop

        union Signal {
          Sent(At: Integer)
        }

        union State {
          Draft
          Paid
        }

        shape Order {
          Id: Integer
          Status: State

          transitions on Status {
            Pay: Draft => Paid

            verify "pay" {
              Pay(Order { Id: 1, Status: State.Draft }) is { Status: State.Paid }
            }
          }
        }

        pure Send(n: Integer): Integer {
          emit Signal.Sent(n)
          return n

          verify "sent" { (3) == 3 }
        }

        pure Fee(weight: Integer): Integer {
          return weight > 20 ? 5 : 3

          verify "each side" {
            (1) == 3
            (30) == 5
          }
        }

        pure Echo(n: Integer): Integer {
          return n

          verify "one" { (1) == 1 }
        }

        pure Flag(on: Boolean): Integer {
          return on ? 1 : 0

          verify "both" {
            (true) == 1
            (false) == 0
          }
        }

        pure Same(n: Integer): Integer {
          return n

          verify "one" { (1) == 1 }
          verify "same" forall (n) { (n) == n }
        }
        """;

    [Fact]
    public void TheFrontPageNamesTheWeakestRulesFirst()
    {
        Write("Shop", Shop);
        var output = Compile(1, Json, "--explore-budget", "50");

        // A proof covers Same, and a full search covers Flag.
        Assert.Equal(Heading + """
            | [`Test.Shop.Order`](Test.Shop.md) | The search checked no input: no initial entry | Declare `init` |
            | [`Test.Shop.Send`](Test.Shop.md) | The search checked no input: the rule emits events | Move the calculation to a rule that emits no events, or add rows |
            | [`Test.Shop.Fee`](Test.Shop.md) | Every example and claim accepts a change to the rule · `> -> >=` | Add this row, and state the result that the rule requires · `(20) == ___` |
            | [`Test.Shop.Echo`](Test.Shop.md) | No proof. The search checked 16 inputs | Add a `forall` claim, or increase `verify.explore.budget` |

            """.ReplaceLineEndings("\n"), Section());
        Assert.Contains("questions 7, failures 0, unresolved 5, of which 2 checked no input.", Guide("README.md"), StringComparison.Ordinal);
        Assert.Contains("0 failures. 2 gap(s).\n  Test.Shop.Order: no initial entry\n  Test.Shop.Send: the rule emits events\nMutation:",
            output, StringComparison.Ordinal);

        var weak = JsonNode.Parse(Guide("docs.json"))!["weakEvidence"]!;
        Assert.Equal(0, (int)weak["protected"]!);
        Assert.Equal(["notChecked Test.Shop.Order", "notChecked Test.Shop.Send", "survivor Test.Shop.Fee", "unfinished Test.Shop.Echo"],
            weak["rules"]!.AsArray().Select(rule => $"{rule!["cause"]} {rule["rule"]}"));
        Assert.Equal(("> -> >=", "(20) == ___"), ((string?)weak["rules"]![2]!["edit"], (string?)weak["rules"]![2]!["row"]));

        var page = Guide("index.html");
        Assert.Contains("<td>Every example and claim accepts a change to the rule · <code>&gt; -&gt; &gt;=</code></td>", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--explore")]
    [InlineData("-v")]
    public void TheTerminalNamesEachGapOnce(string option)
    {
        Write("Shop", Shop);
        var output = Compile(1, Json, option);
        Assert.DoesNotContain("\n  Test.Shop.Order: ", output, StringComparison.Ordinal);
        Assert.Contains("\nExplore Test.Shop.Order: Unavailable", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ALongListNamesTheFirstRulesAndCountsTheRest()
    {
        Write("Many", "module Test.Many\n\nunion Signal {\n  Sent(At: Integer)\n}\n" + string.Concat(Enumerable.Range(10, 12).Select(i => $$"""

            pure Send{{i}}(n: Integer): Integer {
              emit Signal.Sent(n)
              return n

              verify "sent" { (3) == 3 emits [Signal.Sent(3)] }
            }

            """)));
        var output = Compile(0, Json);
        Assert.Equal(10, Section().Split("\n| [`Test.Many.Send").Length - 1);
        Assert.EndsWith("\n2 more rules in [docs.json](docs.json). The **Verification work** section of each module page gives the details.\n",
            Section(), StringComparison.Ordinal);
        Assert.Contains("12 gap(s).\n  Test.Many.Send10: the rule emits events\n  Test.Many.Send11: the rule emits events\n"
            + "  Test.Many.Send12: the rule emits events\n  9 more in the generated docs\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AProtectedRuleOnlyCounts()
    {
        Write("Hidden", """
            module Test.Hidden

            tag Secret propagates redacts

            @Secret
            private pure Threshold(n: Integer): Integer {
              return n > 4711 ? 1 : 2

              verify "each side" {
                (1) == 2
                (9999) == 1
              }
            }

            union Signal {
              Sent(At: Integer)
            }

            @Secret
            private pure Announce(n: Integer): Integer {
              emit Signal.Sent(n)
              return n

              verify "sent" { (3) == 3 emits [Signal.Sent(3)] }
            }

            pure Echo(n: Integer): Integer {
              return n

              verify "one" { (1) == 1 }
            }
            """);
        var output = Compile(1, Json);
        Assert.Contains(" 1 gap(s).\nMutation:", output, StringComparison.Ordinal);
        Assert.Equal("| [`Test.Hidden.Echo`](Test.Hidden.md)", Section().Split('\n')[6].Split(" | ")[0]);
        Assert.EndsWith("\n\nThe list leaves out 2 protected rules.\n", Section(), StringComparison.Ordinal);
        Assert.Equal(2, (int)JsonNode.Parse(Guide("docs.json"))!["weakEvidence"]!["protected"]!);
        Assert.DoesNotContain("4711", Guide("README.md") + Guide("docs.json") + Guide("index.html"), StringComparison.Ordinal);
    }

    [Fact]
    public void AGuideWithoutAWeakRuleHasNoList()
    {
        Write("Flag", """
            module Test.Flag

            pure Flag(on: Boolean): Integer {
              return on ? 1 : 0

              verify "both" {
                (true) == 1
                (false) == 0
              }
            }
            """);
        Compile(0, Json);
        Assert.Equal("", Section());
        Assert.Null(JsonNode.Parse(Guide("docs.json"))!["weakEvidence"]);
    }

    private const string Machine = """
        module Test.Machine

        union State {
          Draft
          Paid
        }

        shape Order {
          Id: Integer
          Status: State
          EXAMPLE
          transitions on Status {
            INIT
            Pay: Draft => Paid

            verify "pay" {
              Pay(Order { Id: 1, Status: State.Draft }) is { Status: State.Paid }
            }
          }
        }
        """;

    private const string Narrow = """
        module Test.Narrow

        type Code: Integer
          check value / 100 == 531.01 rejects InvalidCode("no such code")
          verify "none" { (0) rejects InvalidCode }

        pure Count(codes: List<Code>): Integer {
          return codes.Length

          verify "rows" {
            ([]) == 0
            ROW
          }
        }
        """;

    /// <summary>The next step of a rule that nothing checked must let the search check it.</summary>
    [Fact]
    public void TheNextStepClosesTheGap()
    {
        void Gap(string? expected)
        {
            var row = Section().Split('\n').FirstOrDefault(line => line.Contains("checked no input", StringComparison.Ordinal));
            Assert.Equal(expected, row?.Split(" | ", 2)[1]);
        }

        Write("Rule", Machine.Replace("EXAMPLE", "").Replace("INIT", ""));
        Compile(0, Json);
        Gap("The search checked no input: no initial entry | Declare `init` |");
        Write("Rule", Machine.Replace("EXAMPLE", "").Replace("INIT", "init Draft"));
        Compile(0, Json);
        Gap(null);

        Write("Rule", Machine.Replace("EXAMPLE", "check Id * 3 == 53103 rejects NoSuchId").Replace("INIT", "init Draft").Replace("Id: 1", "Id: 17701"));
        // No row fails the check, so this build fails too.
        Compile(1, Json);
        Gap("The search checked no input: no start value found | Add an `example` in the state that `init` names |");
        Write("Rule", Machine.Replace("EXAMPLE", "example Fresh { Id: 1, Status: State.Draft }").Replace("INIT", "init Draft"));
        Compile(0, Json);
        Gap(null);

        // No row of the type itself has a valid code, so each build fails.
        Write("Rule", Narrow.Replace("ROW", ""));
        Compile(1, Json);
        Gap("The search checked no input: no valid value found for List\\<Code\\> | Add a row with a valid value of that type |");
        Write("Rule", Narrow.Replace("ROW", "([53101]) == 1"));
        Compile(1, Json);
        Gap(null);

        Write("Rule", """
            module Test.Two

            pure One(n: Integer): Integer {
              return n

              verify "one" { (1) == 1 }
            }

            pure Two(n: Integer): Integer {
              return n

              verify "two" { (2) == 2 }
            }
            """);
        Compile(0, Json, "--explore-budget", "1");
        Gap("The search checked no input: no budget | Increase `verify.explore.budget` |");
        Compile(0, Json, "--explore-budget", "2");
        Gap(null);
    }

    [Fact]
    public void AClaimWithoutAnAnswerIsWeak()
    {
        Write("Claims", """
            module Test.Claims

            trait Named {
              Name: String
            }

            shape Item : Named {
              Name: String
            }

            pure Count(named: Named): Integer {
              return named.Name.Length

              verify "two" { (Item { Name: "ab" }) == 2 }
              verify "positive" forall (named) { (named) >= 0 }
            }

            pure Tidy(name: String): String {
              return name.replace("a", "b")

              verify "one" { ("a") == "b" }
              verify "changed" forall (name) where name == "a" { (name) != "a" }
            }

            union Choice {
              Left
              Right
            }

            pure Letter(on: Choice): String {
              return (on == Choice.Left ? "a" : "c").replace("a", "b")

              verify "both" {
                (Choice.Left) == "b"
                (Choice.Right) == "c"
              }
              verify "changed" forall (on) { (on) != "a" }
            }
            """);
        // A full search answers the claim of Letter.
        var output = Compile(1, Json, "--explore-budget", "50");
        Assert.Equal(Heading + """
            | [`Test.Claims.Count`](Test.Claims.md) | The claim at 15:3 has no answer | Simplify the claim, or add rows for its cases |
            | [`Test.Claims.Tidy`](Test.Claims.md) | No proof. The search checked 1 input | Simplify the claim so that the solver can prove it, or increase `verify.explore.budget` |

            """.ReplaceLineEndings("\n"), Section());
        Assert.Contains("\n  Test.Claims.Count: no answer to the claim at 15:3\n", output, StringComparison.Ordinal);
        Assert.DoesNotContain("\n  Test.Claims.Tidy: ", output, StringComparison.Ordinal);

        output = Compile(1, Json, "--explore-claims", "off");
        Assert.Contains("\n  Test.Claims.Tidy: no answer to the claim at 22:3\n", output, StringComparison.Ordinal);
    }

    /// <summary>The search of histories checks the claims of a machine.</summary>
    [Theory]
    [InlineData("Paid", "")]
    [InlineData("Open", "")]
    [InlineData("Paid", "Test.Rate.Status: no answer to the claim at 13:5", "--explore-claims", "off")]
    public void AHistoryAnswersForTheClaimsOfAMachine(string result, string gap, params string[] options)
    {
        Write("Rate", $$"""
            module Test.Rate

            union Status {
              Open
              Paid

              transitions {
                init Open
                Pay(n: String): Open => Paid

                verify "one" { Pay(Open, "a") == Paid }

                verify "pay" forall (n) where n.replace("a", "b") != "x" { Pay(Open, n) == {{result}} }
              }
            }
            """);
        var output = Compile(result == "Open" ? 1 : 0, Json, options);
        Assert.Equal(result == "Open", output.Contains("Violation", StringComparison.Ordinal));
        Assert.Equal(gap.Length > 0, output.Contains("no answer to the claim", StringComparison.Ordinal));
        Assert.Contains(gap, output, StringComparison.Ordinal);
        Assert.Equal(gap.Length > 0, Section().Contains("The claim at 13:5 has no answer", StringComparison.Ordinal));
    }

    /// <summary>The build already names a rule with a counterexample.</summary>
    [Fact]
    public void ACounterexampleTakesARuleOffTheList()
    {
        Write("Rate", """
            module Test.Rate

            pure Other(n: Integer): Integer {
              return n

              verify "one" { (1) == 1 }
            }

            pure Rate(n: Integer): Integer {
              return n

              verify "one" { (1) == 1 }
              verify "wrong" forall (n) { (n) != 17 }
            }
            """);
        var output = Compile(1, Json, "--explore-budget", "1");
        Assert.DoesNotContain("  Test.Rate.Rate: no budget", output, StringComparison.Ordinal);
        Assert.DoesNotContain("`Test.Rate.Rate`", Section(), StringComparison.Ordinal);
    }
}
