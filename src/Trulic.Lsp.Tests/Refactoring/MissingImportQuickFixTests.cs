using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Handlers;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// "Add import" (#1365): an undefined name one other module declares carries
/// that module in its published data, and the quick fix makes the edit
/// <c>trulic compile fix</c> makes. A name several modules declare carries
/// none, so no action is offered.
/// </summary>
public class MissingImportQuickFixTests
{
    private const string LibUri = "file:///c.trulic";
    private const string AppUri = "file:///e.trulic";
    private const string Lib = "module R.C\n\nshape Line {\n  Price: Decimal\n}\n\nshape Other {\n  N: Integer\n}\n";

    private static async Task<(CommandOrCodeActionContainer? Actions, IReadOnlyList<LspDiagnostic> Published)> ActionsForAsync(
        string app, params string[] more)
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(LibUri, Lib);
        workspace.OpenDocument(AppUri, app);
        for (var i = 0; i < more.Length; i++)
            workspace.OpenDocument($"file:///more{i}.trulic", more[i]);
        var analysis = SemanticAnalyzer.Analyze([.. new[] { Lib, app }.Concat(more).Select(TrulicParser.Parse)]);
        var published = DiagnosticsPublisher.ConvertDiagnostics(
            [.. analysis.ModuleDiagnostics.Where(d => d.ModuleName == "R.E").Select(d => d.Diagnostic)]);
        var handler = new TrulicCodeActionHandler(workspace);
        var actions = await handler.Handle(new CodeActionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(AppUri) },
            Range = published[0].Range,
            Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(published) },
        }, CancellationToken.None);
        return (actions, published);
    }

    [Fact]
    public async Task AnUnimportedType_OffersTheImport_OnceForEveryUse()
    {
        const string app = "module R.E\n\npure Uses(l: Line): Decimal {\n  let m: Line = l;\n  return m.Price;\n}\n";

        var (actions, published) = await ActionsForAsync(app);

        Assert.Equal(2, published.Count(d => DiagnosticsPublisher.MissingImportOf(d) == new Trulic.Compiler.Diagnostics.MissingImport("R.C", "Line")));
        var action = Assert.Single(actions!, item => item.IsCodeAction
            && item.CodeAction!.Title.Contains("import", StringComparison.Ordinal)).CodeAction!;
        Assert.Equal("Add `import R.C { Line }`", action.Title);
        Assert.Equal(2, action.Diagnostics!.Count());
        var edit = Assert.Single(Assert.Single(action.Edit!.DocumentEdits()).Value);
        Assert.Equal((0, 10), ((int)edit.Range.Start.Line, (int)edit.Range.Start.Character));
        Assert.Equal(edit.Range.Start, edit.Range.End);
        Assert.Equal("\n\nimport R.C { Line }", edit.NewText);
    }

    [Fact]
    public async Task ASelectiveImport_TakesTheNameIntoItsList()
    {
        const string app = "module R.E\n\nimport R.C { Other }\n\npure Uses(l: Line): Decimal {\n  return l.Price;\n}\n";

        var (actions, _) = await ActionsForAsync(app);

        var action = Assert.Single(actions!, item => item.IsCodeAction
            && item.CodeAction!.Title.Contains("import", StringComparison.Ordinal)).CodeAction!;
        Assert.Equal("Add `Line` to the import of `R.C`", action.Title);
        var edit = Assert.Single(Assert.Single(action.Edit!.DocumentEdits()).Value);
        Assert.Equal((2, 18, ", Line"), ((int)edit.Range.Start.Line, (int)edit.Range.Start.Character, edit.NewText));
    }

    [Fact]
    public async Task ANameSeveralModulesDeclare_OffersNoImport()
    {
        const string app = "module R.E\n\npure Uses(l: Line): Decimal {\n  return l.Price;\n}\n";

        var (actions, published) = await ActionsForAsync(app, "module R.D\n\nshape Line {\n  Price: Decimal\n}\n");

        Assert.All(published, d => Assert.Null(DiagnosticsPublisher.MissingImportOf(d)));
        Assert.DoesNotContain(actions ?? [], item => item.IsCodeAction
            && item.CodeAction!.Title.Contains("import", StringComparison.Ordinal));
    }
}
