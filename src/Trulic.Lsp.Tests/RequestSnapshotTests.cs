using System.IO;
using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests;

/// <summary>
/// A request reads one version of its document: the editor can change the document while the request runs, and
/// every step of the request (find, plan, convert ranges) reads the version it started with. These tests change the
/// document after the first read of a request, so a request that reads the workspace twice reads two versions.
/// </summary>
public sealed class RequestSnapshotTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-lsp-snapshot-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The version a test opens a document at; <see cref="ChangeAfterFirstRead"/> makes the next one.</summary>
    private const int Read = 1;

    /// <summary>Changes the document to <paramref name="next"/>, at the version after <see cref="Read"/>, once, after the
    /// first read of the workspace, as an edit that arrives while a request runs.</summary>
    private static void ChangeAfterFirstRead(TrulicWorkspace workspace, string uri, string next) =>
        workspace.AfterRead = _ =>
        {
            workspace.AfterRead = null;
            workspace.UpdateDocument(uri, next, Read + 1);
        };

    private static string Apply(string source, IEnumerable<TextEdit> edits)
    {
        foreach (var edit in edits
            .Select((edit, order) => (Edit: edit, Order: order))
            .OrderByDescending(e => e.Edit.Range.Start.Line)
            .ThenByDescending(e => e.Edit.Range.Start.Character)
            .ThenByDescending(e => e.Order)
            .Select(e => e.Edit))
        {
            var lines = source.Split('\n');
            int Offset(Position p) => lines.Take(p.Line).Sum(l => l.Length + 1) + p.Character;
            source = source[..Offset(edit.Range.Start)] + edit.NewText + source[Offset(edit.Range.End)..];
        }
        return source;
    }

    private static async Task<List<CodeAction>> QuickFixesAsync(TrulicWorkspace workspace, string uri, LspDiagnostic[] diagnostics)
    {
        var result = await new TrulicCodeActionHandler(workspace).Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(uri) },
                Range = diagnostics[0].Range,
                Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(diagnostics) },
            },
            CancellationToken.None);
        return [.. (result ?? new CommandOrCodeActionContainer())
            .Where(i => i.IsCodeAction && i.CodeAction!.Kind == CodeActionKind.QuickFix)
            .Select(i => i.CodeAction!)];
    }

    private const string LampUri = "file:///lamp.trulic";

    private const string Lamp = """
        module Test.Lamp

        union PowerEvent {
          Surge
          Restored
        }

        union Lamp {
          Off
          On
          Broken

          transitions {
            init Off
            Toggle {
              Off => On
              On => Off
            }
            PowerEvent {
              Surge: _ => Broken
            }
          }
        }
        """;

    private static LspDiagnostic[] ProjectionDiagnostics(TrulicWorkspace workspace) =>
        [.. workspace.GetDiagnostics(LampUri)
            .Where(d => d.Code == DiagnosticCodes.NonExhaustiveProjection)
            .Select(d => new LspDiagnostic
            {
                Code = d.Code,
                Message = d.Message,
                Range = new LspRange(
                    new Position(d.Location.Line - 1, d.Location.Column - 1),
                    new Position(d.Location.Line - 1, d.Location.Column - 1 + d.Length)),
            })];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TakeFact_WhileTheDocumentChanges_InsertsWhereTheVersionItReadPutsIt(bool readsBlankLines)
    {
        var blank = Lamp.Replace("Surge: _ => Broken\n", "Surge: _ => Broken\n\n\n\n", StringComparison.Ordinal);
        var (read, next) = readsBlankLines ? (blank, Lamp) : (Lamp, blank);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(LampUri, read, Read);
        var diagnostics = ProjectionDiagnostics(workspace);
        Assert.NotEmpty(diagnostics);
        var expected = await QuickFixesAsync(workspace, LampUri, diagnostics);
        ChangeAfterFirstRead(workspace, LampUri, next);

        var actual = await QuickFixesAsync(workspace, LampUri, diagnostics);

        var fix = Assert.Single(expected);
        Assert.Equal(
            read.Replace("    }\n  }\n}", "      Restored: _ => unchanged\n    }\n  }\n}", StringComparison.Ordinal),
            Apply(read, Assert.Single(fix.Edit!.DocumentEdits()).Value));
        // The edit names the version it was planned against, so a client that holds the next version refuses it.
        Assert.Equal(Read, Assert.Single(Assert.Single(actual).Edit!.DocumentVersions()).Value);
        Assert.Equal(expected.Select(Describe), actual.Select(Describe));
    }

    /// <summary>A client applies a code action's edit without checking its version (#1880). While the analysis has not
    /// yet read the text the client sent last, the server offers no action, since its edits would land on that text at
    /// the places of the older one.</summary>
    [Fact]
    public async Task TakeFact_BeforeTheAnalysisReadsTheClientsNewestText_OffersNoEdit()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(LampUri, Lamp, Read);
        var diagnostics = ProjectionDiagnostics(workspace);
        Assert.NotEmpty(diagnostics);
        workspace.ReceiveText(LampUri, Lamp.Replace("Surge: _ => Broken\n", "Surge: _ => Broken\n\n\n\n", StringComparison.Ordinal), Read + 1);

        Assert.Empty(await QuickFixesAsync(workspace, LampUri, diagnostics));
    }

    private const string ChecksUri = "file:///checks.trulic";

    private const string Withdraw =
        "module Ex.Checks\n\npure Withdraw(n: Integer, balance: Integer): Integer\n  check n > 0 rejects ValidationError.Bad\n{\n  return balance - n\n}\n";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExtractType_WhileTheDocumentChanges_ExtractsTheCheckOfTheVersionItRead(bool readsBlankLines)
    {
        var blank = Withdraw.Replace("  check n > 0", "\n\n  check n > 0", StringComparison.Ordinal);
        var (read, next, line) = readsBlankLines ? (blank, Withdraw, 6) : (Withdraw, blank, 4);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(ChecksUri, read, Read);
        var expected = ExtractEngine.ExtractType(workspace, ChecksUri, line, 3, "PositiveCount");
        Assert.Null(expected.Refusal);
        Assert.NotNull(expected.Edits);
        ChangeAfterFirstRead(workspace, ChecksUri, next);

        var actual = ExtractEngine.ExtractType(workspace, ChecksUri, line, 3, "PositiveCount");

        Assert.Null(actual.Refusal);
        Assert.All(actual.Edits!, edit => Assert.Equal(Read, edit.Version));
        Assert.Equal(expected.Edits, actual.Edits);
    }

    private static ExecuteCommandParams Command(string name, string arguments) =>
        new() { Command = name, Arguments = Newtonsoft.Json.Linq.JArray.Parse(arguments) };

    [Theory]
    [InlineData("10", "\n")]
    [InlineData("Renewal", "\r\n")]
    public async Task ExtractOneUnsavedQuestionFromAMixedGroup(string name, string newline)
    {
        const string uri = "file:///Orders.trulic";
        const string question = "\"Which \\\"rate\\\"?\"";
        var source = ("module Orders\nconst Fee: Integer = 2 [#9, #" + question + ", #Rate] // keep\n"
            + "[#9]: \"When?\"\n[#Rate]: \"Which rate?\"\n// last").ReplaceLineEndings(newline);
        var workspace = new TrulicWorkspace();
        workspace.LoadDiskDocument(uri, "module Orders");
        workspace.OpenDocument(uri, source, Read);
        var pos = new Position(1, source.Split('\n')[1].IndexOf("Which", StringComparison.Ordinal));
        var actions = await new TrulicCodeActionHandler(workspace).Handle(new CodeActionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(uri) },
            Range = new LspRange(pos, pos),
            Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>() },
        }, CancellationToken.None);
        var action = Assert.Single(actions!.Where(a => a.CodeAction?.Title == "Extract to decision record")).CodeAction!;
        Assert.Equal("trulic.extractDecision.prompt", action.Command!.Name);
        var args = action.Command.Arguments!;
        Assert.Equal(new Newtonsoft.Json.Linq.JArray(uri, 1, pos.Character, Read, "10").ToString(), args.ToString());
        args[4] = name;
        var command = new ExecuteCommandParams { Command = "trulic.extractDecision", Arguments = args };
        var plan = TrulicRefactorCommandHandler.Plan(workspace, false, command);
        Assert.NotNull(plan);
        Assert.Null(plan.Error);
        Assert.Equal(Read, Assert.Single(plan.Edit!.DocumentVersions()).Value);
        var updated = Apply(source, Assert.Single(plan.Edit!.DocumentEdits()).Value);
        Assert.Equal(source.Replace(question, name, StringComparison.Ordinal) + newline + newline + $"[#{name}]: {question}" + newline,
            updated);
        workspace.UpdateDocument(uri, updated, Read + 1);
        Assert.Empty(workspace.GetDiagnostics(uri).Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));
        workspace.UpdateDocument(uri, source.Replace("rate", "time", StringComparison.Ordinal), Read + 2);
        Assert.Null(TrulicRefactorCommandHandler.Plan(workspace, false, command));
    }

    [Fact]
    public void TheExtractTypeCommand_WithTheArgumentsAClientSends_ExtractsTheCheck()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(ChecksUri, Withdraw, Read);

        var plan = TrulicRefactorCommandHandler.Plan(workspace, fileCreateSupported: false,
            Command(TrulicRefactorCommandHandler.ExtractTypeCommand, """["file:///checks.trulic", 3, 2, "PositiveCount"]"""));

        Assert.NotNull(plan);
        Assert.Null(plan.Error);
        Assert.Equal("Extract type PositiveCount", plan.Label);
        Assert.Equal(Read, Assert.Single(plan.Edit!.DocumentVersions()).Value);
        Assert.Equal(
            "module Ex.Checks\n\ntype PositiveCount: Integer\n  check value > 0 rejects ValidationError.Bad\n\n"
            + "pure Withdraw(n: PositiveCount, balance: Integer): Integer\n{\n  return balance - n\n}\n",
            Apply(Withdraw, Assert.Single(plan.Edit!.DocumentEdits()).Value));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheExtractTypeCommand_WhileTheDocumentChanges_NamesTheVersionItsEditsWerePlannedAgainst(bool readsBlankLines)
    {
        var blank = Withdraw.Replace("  check n > 0", "\n\n  check n > 0", StringComparison.Ordinal);
        var (read, next, line) = readsBlankLines ? (blank, Withdraw, 5) : (Withdraw, blank, 3);
        var command = Command(TrulicRefactorCommandHandler.ExtractTypeCommand, $"""["{ChecksUri}", {line}, 2, "PositiveCount"]""");
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(ChecksUri, read, Read);
        var expected = TrulicRefactorCommandHandler.Plan(workspace, fileCreateSupported: false, command);
        ChangeAfterFirstRead(workspace, ChecksUri, next);

        var actual = TrulicRefactorCommandHandler.Plan(workspace, fileCreateSupported: false, command);

        Assert.NotNull(actual?.Edit);
        Assert.Equal(Read, Assert.Single(actual.Edit.DocumentVersions()).Value);
        Assert.Equal(
            Describe(Assert.Single(expected!.Edit!.DocumentEdits()).Value),
            Describe(Assert.Single(actual.Edit.DocumentEdits()).Value));
        Assert.Contains("type PositiveCount: Integer", Apply(read, Assert.Single(actual.Edit.DocumentEdits()).Value), StringComparison.Ordinal);
    }

    private const string MoveSource = "module Mv.Source\n\nshape Standalone {\n  Id: String\n}\n";

    private const string MoveTarget = "module Mv.Target\n\nshape Other {\n  Id: String\n}\n";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Move_WhileTheSourceChanges_NamesTheVersionOfEachDocumentItsEditsWerePlannedAgainst(bool readsBlankLines)
    {
        var (read, next, line) = readsBlankLines ? ("\n\n" + MoveSource, MoveSource, 5) : (MoveSource, "\n\n" + MoveSource, 3);
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///source.trulic", read, Read);
        workspace.OpenDocument("file:///target.trulic", MoveTarget, 7);
        var expected = MoveEngine.Move(workspace, "file:///source.trulic", line, 8, "Mv.Target");
        Assert.NotNull(expected.Edits);
        ChangeAfterFirstRead(workspace, "file:///source.trulic", next);

        var actual = MoveEngine.Move(workspace, "file:///source.trulic", line, 8, "Mv.Target");

        Assert.Null(actual.Refusal);
        Assert.Equal(expected.Edits, actual.Edits);
        Assert.Equal(
            [("file:///source.trulic", (int?)Read), ("file:///target.trulic", 7)],
            actual.Edits!.Select(edit => (edit.Uri, edit.Version)).Distinct().OrderBy(pair => pair.Uri, StringComparer.Ordinal));
        var changes = TrulicRefactorCommandHandler.BuildDocumentChanges(actual.Edits!);
        Assert.Equal([(int?)Read, 7], changes.Select(change => change.TextDocumentEdit!.TextDocument.Version));
    }

    private const string LandingUri = "file:///landing.trulic";

    private const string Landing = """
        module Test.Landing

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")

        pure Bare(i: Integer): Integer
        {
          let w: WireId = i
          return w.Value

          verify "rows" {
            (1) == 1
          }
        }
        """;

    private const string Counterexample =
        "`i` may not be a valid WireId: Z3 found it can be -1, which fails `value >= 0` (WireId.OutOfRange).\n"
        + "Remedies, in order: 1) take `i` as a `WireId` parameter, so the caller lands it; "
        + "2) guard the landing with `if (i >= 0) { … }`; "
        + "3) handle it with `match WireId(i) { WireId.OutOfRange => …  w => … }`; "
        + "4) declare the rejection: `rejects WireId.OutOfRange`.";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LandingFix_WhileTheDocumentChanges_EditsTheVersionItRead(bool readsBlankLines)
    {
        var (read, next) = readsBlankLines ? ("\n\n" + Landing, Landing) : (Landing, "\n\n" + Landing);
        // The landing `i` of the version the request reads.
        var at = new Position(readsBlankLines ? 12 : 10, 18);
        LspDiagnostic[] diagnostics =
        [
            new LspDiagnostic
            {
                Code = DiagnosticCodes.UnprovenLanding,
                Message = Counterexample,
                Range = new LspRange(at, new Position(at.Line, at.Character + 1)),
            },
        ];
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(LandingUri, read, Read);
        var expected = await QuickFixesAsync(workspace, LandingUri, diagnostics);
        Assert.Equal(0, expected.Count);
        ChangeAfterFirstRead(workspace, LandingUri, next);

        var actual = await QuickFixesAsync(workspace, LandingUri, diagnostics);

        Assert.All(actual, action => Assert.Equal(Read, Assert.Single(action.Edit!.DocumentVersions()).Value));
        Assert.Equal(expected.Select(Describe), actual.Select(Describe));
    }

    private static string Describe(CodeAction action) =>
        $"{action.Title} (v{Assert.Single(action.Edit!.DocumentVersions()).Value}): "
        + Describe(Assert.Single(action.Edit!.DocumentEdits()).Value);

    private static string Describe(IEnumerable<TextEdit> edits) =>
        string.Join(" | ", edits.Select(e => $"{e.Range.Start.Line}:{e.Range.Start.Character}-{e.Range.End.Line}:{e.Range.End.Character} {e.NewText}"));

    private string Write(string relativePath, string content)
    {
        var full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    [Fact]
    public void Hover_OnAModuleTwoProjectsDeclare_ReadsTheModuleOfTheProjectTheRequestReferences()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        Write("trulic.json", """{ "projects": ["Alpha", "Beta", "Client"] }""");
        Write("Alpha/trulic.json", "{}");
        Write("Alpha/Shared.trulic", """
            module Shared

            union Status {
              Open
            }
            """);
        Write("Beta/trulic.json", "{}");
        Write("Beta/Shared.trulic", """
            module Shared

            error RetryError {
              GaveUp
            }

            union Status {
              Open
              Closed

              transitions {
                init Open
                Close(attempts: Integer) {
                  Open => Closed when attempts > 0
                  otherwise rejects RetryError.GaveUp
                }
              }
            }
            """);
        Write("Client/trulic.json", """{ "references": ["../Beta"] }""");
        var client = Write("Client/Use.trulic", """
            module Client.Use

            import Shared

            pure Keep(s: Status): Status
            {
              return s
            }
            """);
        var workspace = new TrulicWorkspace();
        TrulicLanguageServer.OpenFolder(workspace, _root);
        var uri = TrulicWorkspace.PathToUri(client);

        // `Status` in `Keep`'s parameter, 1-based.
        var hover = HoverProvider.GetHover(workspace, uri, 5, 15);

        Assert.NotNull(hover);
        Assert.Contains("- `Close(attempts: Integer): otherwise rejects RetryError.GaveUp`\n", hover.Markdown, StringComparison.Ordinal);
    }
}
