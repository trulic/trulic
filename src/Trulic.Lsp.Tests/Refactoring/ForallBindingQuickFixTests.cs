using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Compiler.Diagnostics;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests.Refactoring;

public class ForallBindingQuickFixTests
{
    private const string Uri = "file:///claim.trulic";
    private const string Source = """
        module Test.Claim
        pure Same(z: Integer, b: Integer, a: Integer): Integer
        {
          return b

          verify "scope" forall (b) where a >= 0 { (z, b, a) == b }
        }
        """;

    [Fact]
    public async Task QuickFix_AppendsEveryMissingNameInParameterOrder()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, Source);
        var handler = new TrulicCodeActionHandler(workspace);
        var read = Source.IndexOf("a >=", StringComparison.Ordinal);
        var before = Source[..read];
        var diagnostic = new LspDiagnostic
        {
            Code = DiagnosticCodes.ForallParameterNotBound,
            Message = "Parameter 'a' is not bound by forall claim 'scope'",
            Range = new LspRange(
                new Position(before.Count(c => c == '\n'), read - before.LastIndexOf('\n') - 1),
                new Position(before.Count(c => c == '\n'), read - before.LastIndexOf('\n'))),
        };

        var result = await handler.Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
                Range = diagnostic.Range,
                Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(diagnostic) },
            },
            CancellationToken.None);

        var action = Assert.Single(result!, item => item.IsCodeAction).CodeAction!;
        Assert.Equal("Add missing parameters to the forall bindings", action.Title);
        var edit = Assert.Single(Assert.Single(action.Edit!.DocumentEdits()).Value);
        Assert.Equal(", z, a", edit.NewText);
        Assert.Equal(edit.Range.Start, edit.Range.End);
        Assert.Contains("forall (b, z, a) where", Apply(Source, edit), StringComparison.Ordinal);
    }

    [Fact]
    public async Task QuickFix_IsNotOfferedWithoutTheForallDiagnostic()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, Source);
        var handler = new TrulicCodeActionHandler(workspace);
        var diagnostic = new LspDiagnostic
        {
            Code = DiagnosticCodes.UndefinedSymbol,
            Message = "Value 'a' is not defined",
            Range = new LspRange(new Position(2, 36), new Position(2, 37)),
        };

        var result = await handler.Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
                Range = diagnostic.Range,
                Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(diagnostic) },
            },
            CancellationToken.None);

        Assert.DoesNotContain(result ?? [], item => item.IsCodeAction
            && item.CodeAction!.Title.Contains("forall", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task QuickFix_UsesImportedPredicateFieldsWhenPlanningBindings()
    {
        const string libUri = "file:///lib.trulic";
        const string appUri = "file:///app.trulic";
        const string app = """
            module App
            import Lib { Holder }
            pure Keep(V: Integer, omitted: Integer, h: Holder): Holder
            {
              return h

              verify "scope" forall (h) {
                (V: 0, omitted: 0, h: h) is { V >= omitted }
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(libUri, "module Lib\nshape Holder { V: Integer }");
        workspace.OpenDocument(appUri, app);
        var handler = new TrulicCodeActionHandler(workspace);
        var read = app.LastIndexOf("omitted", StringComparison.Ordinal);
        var before = app[..read];
        var diagnostic = new LspDiagnostic
        {
            Code = DiagnosticCodes.ForallParameterNotBound,
            Message = "Parameter 'omitted' is not bound",
            Range = new LspRange(
                new Position(before.Count(c => c == '\n'), read - before.LastIndexOf('\n') - 1),
                new Position(before.Count(c => c == '\n'), read - before.LastIndexOf('\n'))),
        };

        var result = await handler.Handle(new CodeActionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(appUri) },
            Range = diagnostic.Range,
            Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(diagnostic) },
        }, CancellationToken.None);

        var action = Assert.Single(result!, item => item.IsCodeAction).CodeAction!;
        var edit = Assert.Single(Assert.Single(action.Edit!.DocumentEdits()).Value);
        Assert.Equal(", omitted", edit.NewText);
    }

    [Fact]
    public async Task QuickFix_AppendsAParameterReadAsAMapKey()
    {
        const string source = """
            module Test.MapKey
            pure Use(omitted: Integer, listed: Integer): Boolean
            {
              return true

              verify "scope" forall (listed) {
                (omitted: 0, listed: listed) == Map<Integer, Integer> { omitted: listed }
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        var handler = new TrulicCodeActionHandler(workspace);
        var read = source.LastIndexOf("omitted", StringComparison.Ordinal);
        var before = source[..read];
        var diagnostic = new LspDiagnostic
        {
            Code = DiagnosticCodes.ForallParameterNotBound,
            Message = "Parameter 'omitted' is not bound",
            Range = new LspRange(
                new Position(before.Count(c => c == '\n'), read - before.LastIndexOf('\n') - 1),
                new Position(before.Count(c => c == '\n'), read - before.LastIndexOf('\n'))),
        };

        var result = await handler.Handle(new CodeActionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(Uri) },
            Range = diagnostic.Range,
            Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(diagnostic) },
        }, CancellationToken.None);

        var action = Assert.Single(result!, item => item.IsCodeAction).CodeAction!;
        var edit = Assert.Single(Assert.Single(action.Edit!.DocumentEdits()).Value);
        Assert.Equal(", omitted", edit.NewText);
    }

    private static string Apply(string source, TextEdit edit)
    {
        var lines = source.Split('\n').ToList();
        var line = (int)edit.Range.Start.Line;
        var character = (int)edit.Range.Start.Character;
        lines[line] = lines[line].Insert(character, edit.NewText);
        return string.Join("\n", lines);
    }
}
