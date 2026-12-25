using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>Rename, Find references and Move over module constants.</summary>
public class ConstantRenameTests
{
    private const string LimitsUri = "file:///limits.trulic";
    private const string AppUri = "file:///app.trulic";

    // `Limit` and `Standard` name nothing but the two constants.
    private const string Limits = """
        module Rn.Limits

        shape Band {
          High: Integer
        }

        const Limit: Integer = 10
        const Standard: Band = Band { High: Limit }
        const Double: Integer = Twice(Limit)

        pure Twice(n: Integer): Integer
        {
          return n * 2

          verify "twice" {
            (Limit) == 2 * Limit
          }
        }

        shape Basket {
          Count: Integer

          check Count <= Limit rejects "too many"
        }

        pure Above(w: Integer): Boolean
        {
          return w > Limit && w > Standard.High

          verify "above" {
            (Limit) == false
            (11) == true
          }
        }

        pure Rate(w: Integer): String
        {
          return match w {
            < Limit => "low"
            >= Limit => "high"
          }

          verify "band" {
            (9) == "low"
            (Limit) == "high"
          }
        }

        pure Fill(n: Integer): Band
        {
          return Band { High: n }

          verify "fill" {
            (3) is { High: < Limit }
          }
        }
        """;

    private const string App = """
        module Rn.App

        import Rn.Limits as L { Limit, Standard }

        pure Over(w: Integer): Boolean
        {
          return w > Limit || w > L.Limit || w > L.Standard.High || w > Standard.High

          verify "over" {
            (Limit) == false
            (L.Limit + 1) == true
          }
        }

        pure Rate(w: Integer): String
        {
          return match w {
            < Limit => "low"
            >= L.Limit => "high"
          }

          verify "rate" {
            (9) == "low"
            (L.Limit) == "high"
          }
        }
        """;

    private static TrulicWorkspace Workspace(string limits = Limits, string app = App)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(LimitsUri, limits);
        workspace.OpenDocument(AppUri, app);
        return workspace;
    }

    private static IEnumerable<(string Uri, int Line, int Column)> Places(string name) =>
        from document in new[] { (Uri: LimitsUri, Text: Limits), (Uri: AppUri, Text: App) }
        from line in document.Text.ReplaceLineEndings("\n").Split('\n').Select((text, index) => (Text: text, Number: index + 1))
        from Match match in Regex.Matches(line.Text, $@"\b{name}\b")
        select (document.Uri, line.Number, match.Index + 1);

    [Theory]
    [InlineData("Limit", 20)]
    [InlineData("Standard", 5)]
    public void RenameAndReferences_CoverEveryPlaceThatNamesTheConstant(string name, int count)
    {
        var workspace = Workspace();
        var places = Places(name).ToList();
        Assert.Equal(count, places.Count);
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(Limits), TrulicParser.Parse(App)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

        foreach (var (uri, line, column) in places)
        {
            Assert.Null(RenameEngine.PrepareRename(workspace, uri, line, column).Refusal);
            var outcome = RenameEngine.Rename(workspace, uri, line, column, "Cap");
            Assert.Null(outcome.Refusal);
            Assert.Equal(places.Order(), outcome.Edits!.Select(e => (e.Uri, e.Line, e.Column)).Order());
            Assert.All(outcome.Edits!, e => Assert.Equal((name.Length, "Cap"), (e.Length, e.NewText)));

            Assert.Equal(places.Order(), ReferencesResolver.Resolve(workspace, uri, line, column, includeDeclaration: true)
                .Select(r => (r.Uri, r.Line, r.Column)).Order());
        }
    }

    /// <summary>The value of a constant reads types, functions and fields, so a rename of one of them changes the value too.</summary>
    [Theory]
    [InlineData("Twice", "= Twice(Limit)")]
    [InlineData("Band", "const Standard: Band = Band {")]
    [InlineData("High", "Band { High: Limit }")]
    public void RenameOfADeclarationThatAConstantUses_RewritesTheConstant(string name, string use)
    {
        const string source = """
            module Rn.Uses

            shape Band {
              High: Integer
            }

            pure Twice(n: Integer): Integer
            {
              return n * 2
            }

            const Limit: Integer = 10
            const Standard: Band = Band { High: Limit }
            const Double: Integer = Twice(Limit)
            """;
        var workspace = Workspace(source, "module Rn.App");
        var line = Array.FindIndex(source.ReplaceLineEndings("\n").Split('\n'), text => text.Contains(use, StringComparison.Ordinal)) + 1;
        var definition = source.ReplaceLineEndings("\n").Split('\n').Index().First(l => l.Item.Contains(name, StringComparison.Ordinal));

        var outcome = RenameEngine.Rename(workspace, LimitsUri, definition.Index + 1,
            definition.Item.IndexOf(name, StringComparison.Ordinal) + 1, "Renamed");

        Assert.Null(outcome.Refusal);
        Assert.Equal(Regex.Count(use, name), outcome.Edits!.Count(e => e.Line == line));
    }

    /// <summary>The path of the module can spell the constant too.</summary>
    [Fact]
    public void Rename_OfAConstantThatIsNamedAsItsModule_RewritesTheImportList()
    {
        const string source = "module Rn.Limit\n\nconst Limit: Integer = 10\n";
        const string reader = "module Rn.App\n\nimport Rn.Limit { Limit }\n\npure Top(): Integer\n{\n  return Limit\n}\n";

        var outcome = RenameEngine.Rename(Workspace(source, reader), LimitsUri, 3, 8, "Cap");

        Assert.Null(outcome.Refusal);
        Assert.Equal([(AppUri, 3, 19), (AppUri, 7, 10), (LimitsUri, 3, 7)], outcome.Edits!.Select(e => (e.Uri, e.Line, e.Column)).Order());
    }

    private const string Clashes = """
        module Rn.Limits

        union Door { Open, Shut }
        type Status: Door

        const Limit: Integer = 10
        const Start: Door = Open
        const Later: Status = Open

        shape Third {
          Label: String
        }

        shape Basket {
          Count: Integer
          Label: String

          check Count <= Limit rejects "too many"
        }

        shape Other {
          Size: Integer
          Floor: Integer
        }

        pure Fill(n: Integer): Other
        {
          return Other { Size: n, Floor: 20 }

          verify "fill" { (3) is { Size: < Limit } }
        }

        pure IsStart(d: Door): Boolean
        {
          return d == Start
        }

        private pure Initial(): Door
        {
          return Later
        }

        type Level: Other

        pure Lift(n: Integer): Level
        {
          return Other { Size: n, Floor: 20 }

          verify "lift" { (3) is { Size: < Upper } }
        }

        const Upper: Integer = 30
        """;

    /// <summary>A field in scope and a variant of the expected type win over a constant, so the rename would change what
    /// a name means without an error.</summary>
    [Theory]
    [InlineData("Limit", "Count", "Cannot rename 'Limit' to 'Count': 'Count' on line 18 of 'limits.trulic' would then name the field of 'Basket'.")]
    [InlineData("Limit", "Floor", "Cannot rename 'Limit' to 'Floor': 'Floor' on line 30 of 'limits.trulic' would then name the field of 'Other'.")]
    [InlineData("Start", "Shut", "Cannot rename 'Start' to 'Shut': 'Shut' on line 35 of 'limits.trulic' would then name the variant of 'Door'.")]
    [InlineData("Later", "Shut", "Cannot rename 'Later' to 'Shut': 'Shut' on line 40 of 'limits.trulic' would then name the variant of 'Door'.")]
    [InlineData("Count", "Limit", "Cannot rename 'Count' to 'Limit': 'Limit' on line 18 of 'limits.trulic' would then name the field of 'Basket'.")]
    [InlineData("Shut", "Start", "Cannot rename 'Shut' to 'Start': 'Start' on line 35 of 'limits.trulic' would then name the variant of 'Door'.")]
    [InlineData("Upper", "Floor", "Cannot rename 'Upper' to 'Floor': 'Floor' on line 49 of 'limits.trulic' would then name the field of 'Other'.")]
    [InlineData("Label", "Limit", null)]
    [InlineData("Limit", "Start", "Cannot rename 'Limit' to 'Start': 'Start' is already declared in module 'Rn.Limits' at line 7.")]
    [InlineData("Limit", "limit", "Cannot rename 'Limit': 'limit' is not a valid constant name (must start with an uppercase letter and contain only letters, digits, and underscores).")]
    [InlineData("Start", "Count", null)]
    [InlineData("Limit", "Shut", "Cannot rename 'Limit' to 'Shut': line 18 of 'limits.trulic' would have an error. TRULIC2126: `<=` requires scalar operands. `Integer` and `Door` are not a scalar pair.")]
    public void Rename_RefusesANameThatChangesWhatAReadMeans(string name, string newName, string? refusal)
    {
        var definition = Clashes.ReplaceLineEndings("\n").Split('\n').Index()
            .First(l => Regex.IsMatch(l.Item, $@"(const |^  |, ){name}\b"));

        var outcome = RenameEngine.Rename(Workspace(Clashes, "module Rn.App"), LimitsUri, definition.Index + 1,
            Regex.Match(definition.Item, $@"\b{name}\b").Index + 1, newName);

        Assert.Equal(refusal, outcome.Refusal?.Message);
        Assert.Equal(refusal is null, outcome.Edits is { Count: > 0 });
    }

    [Theory]
    [InlineData("import Rn.Limits { Limit }", "import Rn.Target { Limit }", "Limit")]
    [InlineData("import Rn.Limits as L { Limit }", "import Rn.Target as L { Limit }", "L.Limit")]
    public void Move_OfAConstant_RepointsItsReaders(string import, string moved, string read)
    {
        const string source = """
            module Rn.Limits

            const Limit: Integer = 10
            """;
        var reader = $$"""
            module Rn.App

            {{import}}

            pure Over(w: Integer): Boolean
            {
              return w > {{read}}
            }
            """;
        var workspace = Workspace(source, reader);
        workspace.OpenDocument("file:///target.trulic", "module Rn.Target\n\ntype Unrelated: Integer\n");

        var outcome = MoveEngine.Move(workspace, LimitsUri, 3, 8, "Rn.Target");

        Assert.Null(outcome.Refusal);
        Assert.Equal(reader.Replace(import, moved, StringComparison.Ordinal),
            ExtractEngineTests.ApplyEdits(reader, [.. outcome.Edits!.Where(e => e.Uri == AppUri)]));
    }
}
