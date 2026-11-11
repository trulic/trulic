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
/// command. These cases check the analysis and documentation consumers.
/// </summary>
public class WholeRecordCommandTests
{
    private static IReadOnlyList<Diagnostic> AnalysisErrors(string source) =>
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

    [Fact]
    public void TheFixture_AnalysesClean()
    {
        Assert.Equal([], AnalysisErrors(Profile()).Select(d => $"{d.Code} {d.Message}"));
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
        var markdown = DocRender.Markdown(analysis.Modules[0], config: null, out _);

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
        var json = DocRender.Json(analysis.Modules, analysis);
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

    /// <summary>A command's parameter carries its tags in docs.json, each
    /// argument bound to a redacting field read as the placeholder (#1381
    /// review): <c>Mark</c>'s <c>Key</c> carries <c>@Secret</c>.</summary>
    [Fact]
    public void DocsJson_CarriesACommandParamsTags_Redacted()
    {
        var module = TrulicParser.Parse("""
            module Test.Tagged

            tag Secret propagates blocks [Logging]

            tag Mark {
              @Secret
              Key: String
            }

            shape Profile {
              Name: String

              transitions {
                init { Name: "" }

                Rename(name: @Mark(Key: "s3cr3t") String) {
                  _ => with { Name: name }
                }
              }
            }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var json = DocRender.Json(analysis.Modules, analysis);
        Trulic.Compiler.Tests.CodeGen.DocArtifactSchemaTests.AssertConformsToSchema(json);

        Assert.DoesNotContain("s3cr3t", json, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t", DocRender.Markdown(module), StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(json);
        var param = Assert.Single(doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0]
            .GetProperty("transitionGraph").GetProperty("commands")[0].GetProperty("params").EnumerateArray());
        var tag = Assert.Single(param.GetProperty("tags").EnumerateArray());
        Assert.Equal(("Mark", "@Mark(Key: [redacted])"), (tag.GetProperty("name").GetString(), tag.GetProperty("text").GetString()));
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
