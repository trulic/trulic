using System.IO;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Verification;
using Trulic.Verification;

namespace Trulic.Lsp.Tests;

public class LspHandlerCleanupTests
{
    [Fact]
    public void TrulicWorkspace_PreservesNonLegacyLexDiagnostics_AcrossReanalysis()
    {
        var workspace = new TrulicWorkspace();
        // Invalid escape sequence (`\q`) is a lex diagnostic outside the legacy 4-code filter.
        const string source = """
            module Test.LexPreserve

            pure S(): String {
                return "\q";
            }
            """;
        workspace.OpenDocument("file:///a.trulic", source);
        workspace.OpenDocument("file:///b.trulic", "module Test.Other\ntype X: Integer");

        var diags = workspace.GetDiagnostics("file:///a.trulic");
        Assert.Contains(diags, d => d.Message.Contains("escape", StringComparison.OrdinalIgnoreCase)
            || d.Code is not (DiagnosticCodes.UnexpectedToken
                or DiagnosticCodes.UnterminatedString
                or DiagnosticCodes.InvalidLiteral
                or DiagnosticCodes.ExpectedDeclaration));
    }

    [Fact]
    public void WatchedFilesHandler_PathChecks_FollowPlatformCaseSensitivity()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "trulic-watch-test");
        var upperConfig = Path.Combine(tempRoot, "TRULIC.JSON");
        var upperResults = Path.Combine(tempRoot, ".TRULIC", "MUTATION-RESULTS.JSON");
        var upperProgress = Path.Combine(tempRoot, ".TRULIC", "MUTATION-PROGRESS.JSON");

        var expectCaseInsensitive = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        Assert.Equal(expectCaseInsensitive, TrulicWatchedFilesHandler.IsConfigFilePath(upperConfig));
        Assert.Equal(expectCaseInsensitive, TrulicWatchedFilesHandler.IsMutationResultsPath(upperResults, tempRoot));
        Assert.Equal(expectCaseInsensitive, TrulicWatchedFilesHandler.IsMutationProgressPath(upperProgress, tempRoot));

        var exactConfig = Path.Combine(tempRoot, TrulicProjectConfigLoader.FileName);
        var exactResults = Path.Combine(tempRoot, Trulic.Verification.Mutation.MutationResults.RelativePath);
        var exactProgress = Path.Combine(tempRoot, Trulic.Verification.Mutation.MutationProgressFile.RelativePath);
        Assert.True(TrulicWatchedFilesHandler.IsConfigFilePath(exactConfig));
        Assert.True(TrulicWatchedFilesHandler.IsMutationResultsPath(exactResults, tempRoot));
        Assert.True(TrulicWatchedFilesHandler.IsMutationProgressPath(exactProgress, tempRoot));
    }

    [Fact]
    public void CodeActionHandler_RejectionQuickFix_PreservesInlineCommentInClause()
    {
        const string uri = "file:///rejects.trulic";
        const string source = """
            module Test.RejectComment

            error Err {
                Unused
                Used
            }

            pure F(x: Integer): Integer
                rejects Err.Unused | /* keep */ Err.Used
                check x >= 0 rejects Err.Used
            {
                return x;
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source, version: 1);
        var diagnostics = Trulic.Lsp.Handlers.DiagnosticsPublisher.ConvertDiagnostics(workspace.GetDiagnostics(uri));
        var dead = diagnostics.Single(d => d.Code?.String == DiagnosticCodes.DeadContractMember);

        var actions = new TrulicCodeActionHandler(workspace)
            .RejectionActions(uri, new OmniSharp.Extensions.LanguageServer.Protocol.Models.Container<OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic>(dead))
            .ToList();

        Assert.Single(actions);
        var edits = actions[0].CodeAction!.Edit!.DocumentChanges!
            .SelectMany(dc => dc.TextDocumentEdit!.Edits)
            .ToList();
        Assert.NotEmpty(edits);
        var commentCol = source.Split('\n')[8].IndexOf("/* keep */", StringComparison.Ordinal);
        Assert.DoesNotContain(edits, edit =>
            edit.Range.Start.Line == 8
            && edit.Range.Start.Character <= commentCol
            && edit.Range.End.Character > commentCol);
    }

    [Fact]
    public async Task VerificationScheduler_PublishesBatchedResults_OffDriverLock()
    {
        var driver = new BatchTestDriver();
        var batchCount = 0;
        var resultsReceived = 0;
        var publishEntered = new SemaphoreSlim(0);
        var publishRelease = new SemaphoreSlim(0);

        using var scheduler = VerificationScheduler.Create(
            driver,
            publishResults: results =>
            {
                Interlocked.Increment(ref batchCount);
                Interlocked.Add(ref resultsReceived, results.Count);
                publishEntered.Release();
                publishRelease.Wait(TimeSpan.FromSeconds(5));
            });

        // ApplyEditAsync triggers an async cycle with 2 Fast-tier entries.
        var module = new ModuleDecl("M", Array.Empty<ImportDecl>(), Array.Empty<AstNode>(), null, new SourceLocation(1, 1));
        await scheduler.ApplyEditAsync("a.trulic", module);

        Assert.True(await publishEntered.WaitAsync(TimeSpan.FromSeconds(5)), "Async batch never entered publish.");

        // While publishResults is blocked, another edit on a different file must not stall on _driverLock!
        var secondModule = new ModuleDecl("N", Array.Empty<ImportDecl>(), Array.Empty<AstNode>(), null, new SourceLocation(1, 1));
        var secondEdit = scheduler.ApplyEditAsync("b.trulic", secondModule);
        var completed = await Task.WhenAny(secondEdit, Task.Delay(TimeSpan.FromSeconds(3)));
        publishRelease.Release();

        Assert.True(completed == secondEdit, "Second edit stalled while publishResults was running — _driverLock was still held.");
        await secondEdit;
        await scheduler.WorkIdle.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, batchCount);
        Assert.Equal(2, resultsReceived);
    }

    private sealed class BatchTestDriver : IIncrementalDriver
    {
        private readonly List<EntryDescriptor> _entries =
        [
            new("E1", "a.trulic", 1, 1, "M.F1", EntryKind.Forall, VcTier.Fast, 1UL),
            new("E2", "a.trulic", 2, 1, "M.F2", EntryKind.Forall, VcTier.Fast, 2UL),
        ];

        public void ApplyEdit(string filePath, ModuleDecl newModule) { }
        public void RemoveModule(string filePath) { }
        public IReadOnlyList<EntryDescriptor> ListEntries() => _entries;
        public IReadOnlyDictionary<string, ulong> CurrentTargetHashes() =>
            new Dictionary<string, ulong>(StringComparer.Ordinal) { ["M.F1"] = 1UL, ["M.F2"] = 2UL };

        public DriverRun ExecuteEntries(IEnumerable<EntryDescriptor> requested, CancellationToken cancellationToken = default) =>
            new(Array.Empty<Diagnostic>(),
                requested.Select(e => new VerificationResult(e.Name, e.SourceFile, e.Line, e.Column,
                    VerificationState.Verified, TargetFunction: e.TargetFunction)).ToList());

        public void Dispose() { }
    }
}
