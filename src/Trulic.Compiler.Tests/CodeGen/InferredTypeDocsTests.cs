using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The generated docs show the inferred type where they render a verify row
/// or an example (#1241, D5): the JSON artifact carries a type for every
/// value, and the Markdown page names the type of each value whose text
/// does not.
/// </summary>
public class InferredTypeDocsTests
{
    private const string Source = """
        module Test.Inferred

        shape Money {
          Amount: Decimal
          Currency: String
        }

        shape Cart {
          Items: List<Money>
          Note: Option<String>
          example Empty {
            Items: []
            Note: None
          }
        }

        union Status {
          Pending
          Done
        }

        pure Rank(items: List<Money>, s: Status, m: Money): Integer
          verify "ranks" {
            ([], Pending, { Amount: 1.0, Currency: "SEK" }) == 0
            ([Money { Amount: 1.0, Currency: "SEK" }], Status.Done, Money { Amount: 2.0, Currency: "SEK" }) == 1
          }
        {
          return match s {
            Pending => 0
            Done => 1
          };
        }
        """;

    private static readonly string ExamplesDir = Path.Combine(AppContext.BaseDirectory, "examples");
    private static readonly string StdlibDir = Path.Combine(AppContext.BaseDirectory, "stdlib");

    [Fact]
    public void Json_GivesEveryRowValueAndExampleValueItsInferredType()
    {
        var (modules, result) = Analyze(Source);

        using var doc = JsonDocument.Parse(DocRender.Json(modules, result));
        var module = doc.RootElement.GetProperty("modules")[0];
        var rows = module.GetProperty("functions")[0].GetProperty("verifications")[0].GetProperty("assertions");
        Assert.Equal(["List<Money>", "Status", "Money"], Strings(rows[0].GetProperty("inputTypes")));
        Assert.Equal("Integer", rows[0].GetProperty("expected").GetProperty("value").GetProperty("type").GetString());
        Assert.Equal(["List<Money>", "Status", "Money"], Strings(rows[1].GetProperty("inputTypes")));
        var cart = module.GetProperty("shapes").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "Cart");
        var assignments = cart.GetProperty("examples")[0].GetProperty("assignments");
        Assert.Equal(["List<Money>", "Option<String>"],
            assignments.EnumerateArray().Select(a => a.GetProperty("value").GetProperty("type").GetString()!).ToList());
    }

    [Fact]
    public void Markdown_NamesTheTypeOfEachValueWhoseTextDoesNot()
    {
        var (modules, result) = Analyze(Source);

        var page = DocRender.Markdown(
            modules[0], null, out _, inferred: DocInferredTypes.From(result));

        Assert.Contains(
            "  - `([], Pending, { Amount: 1.0, Currency: \"SEK\" })` == 0 — inferred: `[]: List<Money>`, `Pending: Status`, "
            + "`{ Amount: 1.0, Currency: \"SEK\" }: Money`\n", page, StringComparison.Ordinal);
        Assert.Contains("Items: []  // List<Money>\nNote: None  // Option<String>\n", page, StringComparison.Ordinal);
    }

    /// <summary>A value whose text names its type gets no note, and a page
    /// rendered without an analysis shows none.</summary>
    [Fact]
    public void Markdown_RepeatsNoTypeTheTextNames()
    {
        var (modules, result) = Analyze(Source);

        var page = DocRender.Markdown(
            modules[0], null, out _, inferred: DocInferredTypes.From(result));
        var bare = DocRender.Markdown(modules[0]);

        Assert.Contains(
            "  - `([Money { Amount: 1.0, Currency: \"SEK\" }], Status.Done, Money { Amount: 2.0, Currency: \"SEK\" })` == 1"
            + "\n", page, StringComparison.Ordinal);
        Assert.DoesNotContain("inferred:", bare, StringComparison.Ordinal);
        Assert.DoesNotContain("  // ", bare, StringComparison.Ordinal);
    }

    /// <summary>A transition row's call does not name its result type, so the
    /// row keeps it, though the entity's heading names the type (#1383); a
    /// value the row writes with its type gets none, and <c>docs.json</c>
    /// keeps each input's type.</summary>
    [Fact]
    public void ATransitionCall_KeepsItsResultTypeBesideTheRow()
    {
        var (modules, result) = Analyze("""
            module Test.Inferred.Calls

            union Phase {
              Open
              Shut
            }

            entity Door {
              Id: Uuid
              Phase: Phase

              transitions on Phase {
                Close: Open => Shut

                verify "closing" {
                  Close(Door.Ajar) is { Phase: Phase.Shut }
                }
              }

              example Ajar {
                Id: "11111111-1111-1111-1111-111111111111"
                Phase: Phase.Open
              }
            }
            """);

        var page = DocRender.Markdown(modules[0], null, out _, inferred: DocInferredTypes.From(result));

        Assert.Equal(new[] { "  - `Close(Door.Ajar)` is { Phase: Phase.Shut } — inferred: `Close(Door.Ajar): Door`" },
            page.Split('\n').Where(line => line.StartsWith("  - ", StringComparison.Ordinal)));
        Assert.Contains("### `Door`\n", page, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(DocRender.Json(modules, result));
        var row = doc.RootElement.GetProperty("modules")[0].GetProperty("entities")[0]
            .GetProperty("transitionGraph").GetProperty("verifications")[0].GetProperty("assertions")[0];
        Assert.Equal(["Door"], Strings(row.GetProperty("inputTypes")));
    }

    /// <summary>
    /// The property over the corpus: every verify row and every example value
    /// of the examples and the standard library carries its type, one for
    /// each input, and the artifact still validates against the schema.
    /// </summary>
    [Theory]
    [InlineData("examples")]
    [InlineData("stdlib")]
    public void EveryRowAndExampleOfTheCorpus_CarriesItsInferredType(string corpus)
    {
        var directory = corpus == "examples" ? ExamplesDir : StdlibDir;
        var modules = Directory.EnumerateFiles(directory, "*.trulic", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => TrulicParser.Parse(File.ReadAllText(p)))
            .ToList();
        var result = SemanticAnalyzer.Analyze(modules);
        var json = DocRender.Json(modules, result);

        var rows = 0;
        var values = 0;
        var gaps = new List<string>();
        using var doc = JsonDocument.Parse(json);
        foreach (var node in Objects(doc.RootElement))
        {
            if (node.TryGetProperty("inputs", out var inputs) && node.TryGetProperty("expected", out var expected))
            {
                rows++;
                if (!node.TryGetProperty("inputTypes", out var types) || types.GetArrayLength() != inputs.GetArrayLength())
                    gaps.Add("row " + inputs.GetRawText());
                if (expected.GetProperty("kind").GetString() is "compares" or "rejects"
                    && expected.GetProperty("value") is var value
                    && value.GetProperty("kind").GetString() == "shown" && !value.TryGetProperty("type", out _))
                    gaps.Add("expected " + expected.GetRawText());
            }
            if (node.TryGetProperty("examples", out var examples) && examples.ValueKind == JsonValueKind.Array)
                foreach (var assignment in examples.EnumerateArray()
                             .Where(example => example.TryGetProperty("assignments", out _))
                             .SelectMany(example => example.GetProperty("assignments").EnumerateArray())
                             .Where(assignment => assignment.GetProperty("value").GetProperty("kind").GetString() == "shown"))
                {
                    values++;
                    if (!assignment.GetProperty("value").TryGetProperty("type", out _))
                        gaps.Add("value " + assignment.GetRawText());
                }
        }

        Assert.True(rows + values > 0);
        Assert.True(gaps.Count == 0, string.Join("\n", gaps.Select(g => g.Replace("\n", " ").Replace("  ", ""))));
        DocArtifactSchemaTests.AssertConformsToSchema(json);
    }

    private static IEnumerable<JsonElement> Objects(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            yield return element;
            foreach (var property in element.EnumerateObject())
                foreach (var nested in Objects(property.Value))
                    yield return nested;
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                foreach (var nested in Objects(item))
                    yield return nested;
        }
    }

    private static List<string> Strings(JsonElement array) =>
        array.EnumerateArray().Select(e => e.GetString()!).ToList();

    private static (List<Ast.ModuleDecl> Modules, AnalysisResult Result) Analyze(string source)
    {
        var modules = new List<Ast.ModuleDecl> { TrulicParser.Parse(source) };
        var result = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return (modules, result);
    }
}
