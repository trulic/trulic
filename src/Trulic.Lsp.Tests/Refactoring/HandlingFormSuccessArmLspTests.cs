using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// An arm of the handling form that is not a kind of the callee's error union
/// matches the success value (language reference §4.2), so a case it names is
/// the success type's variant: definition, references and rename reach it in
/// the bare spelling as in the qualified one, and never a namesake.
/// </summary>
public class HandlingFormSuccessArmLspTests
{
    private const string LibUri = "file:///lib.trulic";
    private const string AppUri = "file:///app.trulic";

    private const string Lib = """
        module Gq.Lib

        /// A status.
        union Status {
          Full(N: String)
          Empty
        }

        /// Makes a status.
        pure Make(s: String): Status
        {
          if (s == "") {
            return Status.Empty
          }
          return Status.Full(s)

          verify "makes" {
            ("a") == Status.Full("a")
            ("") == Status.Empty
          }
        }
        """;

    /// <summary>The handling form's success arm on line 27, column 5, its
    /// error arm on line 29 and an ordinary match of the success type on
    /// line 43. <c>Shade</c> declares a namesake of the success case and the
    /// error union declares none.</summary>
    private static string App(string successArm) => $$"""
        module Gq.App

        import Gq.Lib as L { Status, Make }

        /// A local fault.
        error L {
          Bad
        }

        /// Risky.
        pure Risky(s: String): Status
          rejects L
          check s != "x" rejects L.Bad
        {
          return Make(s)

          verify "r" {
            ("a") == Make("a")
            ("x") rejects L.Bad
          }
        }

        /// The host.
        pure Host(s: String): String
        {
          return match Risky(s) {
            {{successArm}} => "-"
            v => "other"
            L.Bad => "bad"
          }

          verify "v" {
            ("a") == "other"
            ("") == "-"
            ("x") == "bad"
          }
        }

        /// Plain.
        pure Plain(s: String): String
        {
          return match Make(s) {
            Empty => "-"
            _ => "other"
          }

          verify "p" {
            ("") == "-"
            ("a") == "other"
          }
        }

        /// A namesake.
        union Shade {
          Empty
        }
        """;

    private static TrulicWorkspace Open(string successArm)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(LibUri, Lib);
        workspace.OpenDocument(AppUri, App(successArm));
        return workspace;
    }

    public static TheoryData<string, int> SuccessArms() => new()
    {
        { "Empty", 5 },
        { "Status.Empty", 12 },
    };

    private static (string, int, int)[] Sorted(IEnumerable<(string Uri, int Line, int Column)> spans) =>
        spans.OrderBy(s => s.Uri, StringComparer.Ordinal).ThenBy(s => s.Line).ThenBy(s => s.Column).ToArray();

    [Theory]
    [MemberData(nameof(SuccessArms))]
    public void Definition_OfTheSuccessArm_IsTheSuccessTypesCase(string arm, int column)
    {
        var definition = DefinitionResolver.Resolve(Open(arm), AppUri, 27, column);

        Assert.NotNull(definition);
        Assert.Equal((LibUri, 6, 3), (definition.Uri, definition.Line, definition.Column));
    }

    [Theory]
    [MemberData(nameof(SuccessArms))]
    public void References_OfTheSuccessCase_ListTheArmOnce_FromEitherEnd(string arm, int column)
    {
        var workspace = Open(arm);
        var expected = new[] { (AppUri, 27, column), (AppUri, 43, 5), (LibUri, 13, 19), (LibUri, 19, 20) };

        foreach (var (uri, line, col) in new[] { (AppUri, 27, column), (LibUri, 6, 3) })
        {
            var references = ReferencesResolver.Resolve(workspace, uri, line, col, includeDeclaration: false);
            Assert.Equal(expected, Sorted(references.Select(r => (r.Uri, r.Line, r.Column))));
        }
    }

    [Theory]
    [MemberData(nameof(SuccessArms))]
    public void Rename_OfTheSuccessArm_EditsTheDeclarationAndEveryUse_AndLeavesTheErrorKind(string arm, int column)
    {
        var workspace = Open(arm);

        var outcome = RenameEngine.Rename(workspace, AppUri, 27, column, "Void");

        Assert.Null(outcome.Refusal);
        Assert.Equal(
            new[] { (AppUri, 27, column), (AppUri, 43, 5), (LibUri, 6, 3), (LibUri, 13, 19), (LibUri, 19, 20) },
            Sorted(outcome.Edits!.Select(e => (e.Uri, e.Line, e.Column))));
        Assert.All(outcome.Edits!, e => Assert.Equal(("Void", 5), (e.NewText, e.Length)));
    }

    [Fact]
    public void Definition_OfASuccessArmWithAPayload_IsTheSuccessTypesCase()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(LibUri, Lib);
        workspace.OpenDocument(AppUri, App("Empty").Replace("v => \"other\"", "Full(m) => \"other\"", StringComparison.Ordinal));

        var definition = DefinitionResolver.Resolve(workspace, AppUri, 28, 5);

        Assert.NotNull(definition);
        Assert.Equal((LibUri, 5, 3), (definition.Uri, definition.Line, definition.Column));
    }

    [Theory]
    [MemberData(nameof(SuccessArms))]
    public void References_OfTheErrorKindAndTheNamesake_StayTheirOwn(string arm, int column)
    {
        _ = column;
        var workspace = Open(arm);

        var bad = ReferencesResolver.Resolve(workspace, AppUri, 7, 3, includeDeclaration: false);
        Assert.Equal(
            new[] { (AppUri, 13, 28), (AppUri, 19, 21), (AppUri, 29, 7) },
            Sorted(bad.Select(r => (r.Uri, r.Line, r.Column))));

        var shade = ReferencesResolver.Resolve(workspace, AppUri, 55, 3, includeDeclaration: true);
        Assert.Equal(new[] { (AppUri, 55, 3) }, Sorted(shade.Select(r => (r.Uri, r.Line, r.Column))));
    }
}
