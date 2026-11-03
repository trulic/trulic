using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A whole record's commands and facts (#744) start from <c>_</c> and enter
/// no state, so their arrows have no source variant and no target (Codex P1
/// and P2 on #1269 at bb4dab77). What read a command through the graph's
/// sources and targets dropped them: the docs listed no whole-record
/// command, and a guarded one owed no row. Each case below reads one such
/// consumer on a whole record.
/// </summary>
public class WholeRecordCommandTests
{
    private static IReadOnlyList<Diagnostic> OwedRows(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    private const string Rows = """
              Rename(Profile { Name: "a", Renames: 0 }, "b") is { Name: "b", Renames: 1 }
              Rename(Profile { Name: "a", Renames: 0 }, "") == Profile { Name: "a", Renames: 0 }
              Rename(Profile { Name: "a", Renames: 0 }, "admin") rejects ProfileError.Taken
              Reset(Profile { Name: "a", Renames: 1 }) is { Name: "" }
              [Ev.Seen(2)] is { Renames: 2 }
              [Ev.Seen(0)] is { Renames: 0 }
        """;

    private static string Profile(string rows = Rows) => $$"""
        module Test.Profile

        error ProfileError {
          Taken
        }

        union Ev {
          Seen(N: Integer)
        }

        shape Profile {
          Name: String
          Renames: Integer

          transitions {
            init { Name: "", Renames: 0 }
            /// Gives the profile a name.
            Rename(name: String) {
              _ => with { Name: name, Renames: Renames + 1 } when name != ""
                check name != "admin" rejects ProfileError.Taken
              _ => unchanged
            }
            Reset: _ => with { Name: "" }
            Ev {
              Seen evt {
                _ => with { Renames: Renames + evt.N } when evt.N > 0
                _ => with { Renames: 0 }
              }
            }

            verify "profile" {
        {{rows}}
            }
          }
        }
        """;

    private static string Without(params string[] rows) =>
        Profile(rows.Aggregate(Rows.ReplaceLineEndings("\n") + "\n", (source, row) => source.ReplaceOnce(row + "\n", "")).TrimEnd('\n'));

    [Fact]
    public void TheFixture_AnalysesClean()
    {
        Assert.Equal([], OwedRows(Profile()).Select(d => $"{d.Code} {d.Message}"));
    }

    /// <summary>
    /// Each arrow of a guarded whole-record command owes a successful row
    /// that checks the record it ends in (TRULIC3001), as each arrow with a
    /// distinct target of a graph block's guarded command does. A row's
    /// arrow is the guards' business, so the rows are counted, and the
    /// arrows past the count owe one each. A <c>rejects</c> row is no
    /// success.
    /// </summary>
    [Fact]
    public void AGuardedWholeRecordCommand_OwesASuccessfulRowPerArrow()
    {
        var one = Assert.Single(OwedRows(Without("      Rename(Profile { Name: \"a\", Renames: 0 }, \"\") == Profile { Name: \"a\", Renames: 0 }")));
        Assert.Equal(DiagnosticCodes.MissingHappyPathVerification, one.Code);
        Assert.Equal(
            "Transition 'Profile.Rename' has 2 arrows and 1 successful row that check the record it ends in: " +
                "a guarded transition on a whole record owes such a row for each arrow",
            one.Message);
        Assert.Equal(21, one.Location.Line);

        var both = OwedRows(Without(
            "      Rename(Profile { Name: \"a\", Renames: 0 }, \"b\") is { Name: \"b\", Renames: 1 }",
            "      Rename(Profile { Name: \"a\", Renames: 0 }, \"\") == Profile { Name: \"a\", Renames: 0 }"));
        Assert.Equal([19, 21], both.Select(d => d.Location.Line));
        Assert.All(both, d => Assert.Equal(DiagnosticCodes.MissingHappyPathVerification, d.Code));
    }

    /// <summary>The coordinator's case: one guarded arrow closed by
    /// <c>otherwise</c>, and no success row, owes one.</summary>
    [Fact]
    public void AGuardedWholeRecordCommandClosedByOtherwise_OwesItsSuccessRow()
    {
        var source = """
            module Test.Rename

            error ProfileError {
              Blank
            }

            shape Profile {
              Name: String

              transitions {
                init { Name: "" }
                Rename(name: String) {
                  _ => with { Name: name } when name != ""
                  otherwise rejects ProfileError.Blank
                }

                verify "rename" {
                  Rename(Profile { Name: "a" }, "") rejects ProfileError.Blank
                ROW
                }
              }
            }
            """;

        var owed = Assert.Single(OwedRows(source.Replace("ROW", "", StringComparison.Ordinal)));
        Assert.Equal(DiagnosticCodes.MissingHappyPathVerification, owed.Code);
        Assert.Equal(13, owed.Location.Line);
        Assert.Empty(OwedRows(source.Replace("ROW", "  Rename(Profile { Name: \"a\" }, \"b\") is { Name: \"b\" }", StringComparison.Ordinal)));
    }

    /// <summary>A whole record's fact has no target to tell its arms apart
    /// either: each arm that sets fields owes a row that takes the fact.</summary>
    [Fact]
    public void AWholeRecordFactsArms_EachOweARowThatTakesTheFact()
    {
        var owed = Assert.Single(OwedRows(Without("      [Ev.Seen(0)] is { Renames: 0 }")));
        Assert.Equal(DiagnosticCodes.MissingHappyPathVerification, owed.Code);
        Assert.Equal(
            "Fact 'Profile.Seen' has 2 arms that set fields and 1 row of facts that take it: on a whole record each arm owes a row",
            owed.Message);
        Assert.Equal(27, owed.Location.Line);
    }

    /// <summary>
    /// A row that a fact's check rejects stops at that fact, whose update
    /// never runs, so it credits no arm that sets fields (Codex 4403268745):
    /// on a whole record only a successful row that checks the record takes
    /// an arm, as only such a row credits a guarded command's arrow. One
    /// rejected row of a one-arm fact, and of a two-arm fact beside one
    /// successful row, leaves an arm owed.
    /// </summary>
    [Fact]
    public void AWholeRecordFactsRejectedRow_CreditsNoArm()
    {
        const string wallet = """
            module Test.Wallet

            error WalletError {
              NonPositive
              TooMuch
            }

            union Pay {
              Paid(N: Integer)
              Tipped(N: Integer)
            }

            shape Wallet {
              Balance: Integer

              transitions {
                init { Balance: 0 }
                Pay {
                  Paid p: _ => with { Balance: Balance + p.N }
                    check p.N > 0 rejects WalletError.NonPositive
                  Tipped t {
                    _ => with { Balance: Balance + t.N } when t.N > 10
                      check t.N < 100 rejects WalletError.TooMuch
                    _ => with { Balance: Balance + 1 }
                  }
                }

                verify "wallet" {
                  [Pay.Paid(0)] rejects WalletError.NonPositive
                  [Pay.Tipped(200)] rejects WalletError.TooMuch
                  [Pay.Tipped(20)] is { Balance: 20 }
                ROWS
                }
              }
            }
            """;

        var owed = OwedRows(wallet.Replace("ROWS", "", StringComparison.Ordinal));
        Assert.Equal(
            [
                (19, "Fact 'Wallet.Paid' moves the state, but no row of facts takes it: a fact arrow that moves the state owes a sequence"),
                (24, "Fact 'Wallet.Tipped' has 2 arms that set fields and 1 row of facts that take it: on a whole record each arm owes a row"),
            ],
            owed.Select(d => (d.Location.Line, d.Message)).Order());
        Assert.All(owed, d => Assert.Equal(DiagnosticCodes.MissingHappyPathVerification, d.Code));
        Assert.Empty(OwedRows(wallet.Replace("ROWS",
            "  [Pay.Paid(2)] is { Balance: 2 }\n      [Pay.Tipped(5)] is { Balance: 1 }", StringComparison.Ordinal)));
    }

    /// <summary>
    /// The Markdown page lists a whole record's commands, which it has no
    /// coverage matrix or diagram to show: each arrow as written, with its
    /// parameters, guard and checks (Codex P1). The HTML page embeds it.
    /// </summary>
    [Fact]
    public void TheMarkdownPage_ListsAWholeRecordsCommands()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Profile())]);
        var markdown = DocumentationMarkdownEmitter.Emit(analysis.Modules[0], config: null, externTaint: null, out _);

        Assert.Contains(
            "| Command | Arrow |\n" +
            "|---------|-------|\n" +
            "| `Rename(name: String)` | `_ => with { Name: name, Renames: Renames + 1 } when name != \"\"` `check name != \"admin\" rejects ProfileError.Taken` |\n" +
            "| `Rename(name: String)` | `_ => unchanged` |\n" +
            "| `Reset` | `_ => with { Name: \"\" }` |\n",
            markdown, StringComparison.Ordinal);
    }

    /// <summary>docs.json carries the same commands under the transition
    /// graph's <c>commands</c>, as the fact <c>members</c> are carried: no
    /// <c>transitions</c> edge names them (Codex P1).</summary>
    [Fact]
    public void DocsJson_CarriesAWholeRecordsCommands()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Profile())]);
        var json = DocumentationJsonEmitter.Emit(analysis.Modules, analysis);
        Trulic.Compiler.Tests.CodeGen.DocArtifactSchemaTests.AssertConformsToSchema(json);

        using var doc = JsonDocument.Parse(json);
        var graph = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0].GetProperty("transitionGraph");
        Assert.Equal(0, graph.GetProperty("transitions").GetArrayLength());
        var commands = graph.GetProperty("commands");
        Assert.Equal(["Rename", "Reset"], commands.EnumerateArray().Select(c => c.GetProperty("name").GetString()));

        var rename = commands[0];
        Assert.Equal("Gives the profile a name.", rename.GetProperty("docs").GetString());
        var param = Assert.Single(rename.GetProperty("params").EnumerateArray());
        Assert.Equal(("name", "String"), (param.GetProperty("name").GetString(), param.GetProperty("type").GetString()));
        var arrows = rename.GetProperty("arrows");
        Assert.Equal(2, arrows.GetArrayLength());
        Assert.Equal(["_"], arrows[0].GetProperty("from").EnumerateArray().Select(s => s.GetString()));
        Assert.True(arrows[0].GetProperty("any").GetBoolean());
        Assert.Equal(
            [("Name", "name"), ("Renames", "Renames + 1")],
            arrows[0].GetProperty("with").EnumerateArray().Select(u => (u.GetProperty("path").GetString(), u.GetProperty("value").GetString())));
        Assert.Equal("name != \"\"", arrows[0].GetProperty("when").GetString());
        Assert.Equal("name != \"admin\"", Assert.Single(arrows[0].GetProperty("checks").EnumerateArray()).GetProperty("condition").GetString());
        Assert.True(arrows[1].GetProperty("unchanged").GetBoolean());
        Assert.False(rename.TryGetProperty("otherwise", out _));
    }

    /// <summary>A requirement an arrow fulfills names the arrow on the page
    /// and in the traceability view: a whole record's arrow from <c>_</c>
    /// with its updates, a kept state as <c>unchanged</c>, a creation arrow
    /// from <c>init</c>. They read as an empty source and <c>Unknown</c>.</summary>
    [Fact]
    public void ARequirementsArrow_IsNamedAsWritten()
    {
        var module = TrulicParser.Parse("""
            module Test.Arrows

            union Phase {
              Draft
              Paid

              transitions {
                Open: init => Draft
                Pay {
                  Draft => Paid
                  Paid => unchanged
                }
              }
            }

            shape Profile {
              Name: String

              transitions {
                Rename(name: String): _ => with { Name: name }
              }
            }
            """);
        var phase = module.Declarations.OfType<UnionDecl>().Single().Transitions!;
        var profile = module.Declarations.OfType<ShapeDecl>().Single().Transitions!;

        Assert.Equal("init -> Draft", GovernanceViews.FormatArrow(phase.Entries[0].Arrows[0]));
        Assert.Equal("Paid -> unchanged", GovernanceViews.FormatArrow(phase.Entries[1].Arrows[1]));
        Assert.Equal("_ -> with { Name: name }", GovernanceViews.FormatArrow(profile.Entries[0].Arrows[0]));
    }

    /// <summary>A mutation report names an arrow as written: a whole
    /// record's arrow by its updates, not as <c>unchanged</c>, which named
    /// both of Rename's arrows alike.</summary>
    [Fact]
    public void AMutationReport_NamesAWholeRecordsArrowByItsUpdates()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Profile())]);
        var variants = Trulic.Compiler.Analysis.Mutation.MutationVariantGenerator.Generate(analysis.Modules[0], analysis.Modules);

        Assert.Contains(variants, v => v.Op == Trulic.Compiler.Analysis.Mutation.MutationOp.ArrowReorder
            && v.Original == "_ => with { Name: name, Renames: Renames + 1 } when name != \"\"; _ => unchanged");
        Assert.Contains(variants, v => v.Op == Trulic.Compiler.Analysis.Mutation.MutationOp.ArrowGuardEdit
            && v.Original == "_ => with { Renames: Renames + evt.N } when evt.N > 0");
    }
}
