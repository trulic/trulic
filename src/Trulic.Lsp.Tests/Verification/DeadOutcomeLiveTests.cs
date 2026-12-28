using System.Collections.Concurrent;
using System.Threading;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Trulic.Lsp.Verification;
using Trulic.Testing;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// The dead-outcome rule in the editor (TRULIC3022, #1276): each function's
/// DeadOutcomes entry asks Z3 on the proof lane, the finding reaches the
/// merged publish payload as <c>trulic compile</c> reports it, and its quick
/// fix removes what <c>trulic compile fix</c> removes. The function here has
/// verify rows and no <c>forall</c> claim, so no other entry would have taken
/// it to Z3.
/// </summary>
public class DeadOutcomeLiveTests
{
    private const string Uri = "file:///dead.trulic";

    // `trulic compile fix`'s own fixture (CompileFixCommandTests.DeadElse).
    private const string DeadElse = """
        module M

        pure Sign(n: Integer): Integer
        {
            if (n < 0) {
                return -1
            } else {
                if (n >= 0) {
                    return 1
                } else {
                    return 0
                }
            }

            verify "signs" {
                (-3) == -1
                (4) == 1
            }
        }

        """;

    private const string Message =
        "Sign: else branch (line 10) is unreachable: the conditions on lines 5 and 8 leave no input for it. Remove it.";

    private sealed class RecordingPublisher : ILiveDecorationPublisher
    {
        public ConcurrentQueue<LiveDecorationsParams> Notifications { get; } = new();
        public void Publish(LiveDecorationsParams payload) => Notifications.Enqueue(payload);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CodeAfterChain_PublishesTheDeadSpanWithoutAQuickFix(bool shortForm)
    {
        var source = "module M\npure Pick(n: Integer): Integer\n{\n"
            + "  if (n < 0) {\n    return 1;\n  } else " + (shortForm ? "" : "{\n    ")
            + "if (n >= 0) {\n    return 2;\n  }" + (shortForm ? "" : "\n  }")
            + "\n  let x = 99;\n  return x;\n\n  verify \"rows\" { (-1) == 1\n (1) == 2 }\n}";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(Uri).Count > 0);
        var merged = TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, Uri);
        var dead = Assert.Single(merged, d => d.Code?.String == DiagnosticCodes.UnreachableOutcome);
        Assert.DoesNotContain(merged, d => d.Code?.String == "TRULIC3005");
        var lines = source.Split('\n');
        var outer = Array.FindIndex(lines, l => l.Contains("if (n < 0)", StringComparison.Ordinal)) + 1;
        var inner = Array.FindIndex(lines, l => l.Contains("if (n >= 0)", StringComparison.Ordinal)) + 1;
        var at = Array.FindIndex(lines, l => l.Trim() == "let x = 99;");
        // The fade stops after `return x;`, before the verification.
        Assert.Equal((at, 2, at + 2, 0),
            (dead.Range.Start.Line, dead.Range.Start.Character, dead.Range.End.Line, dead.Range.End.Character));
        Assert.Equal($"Pick: code after the `if` on line {outer} (line {at + 1}) is unreachable: "
            + $"the conditions on lines {outer} and {inner} leave no input for it. Make the last `if` unconditional, then remove the dead code.", dead.Message);
        Assert.Equal(OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error, dead.Severity);
        Assert.Equal(new[] { DiagnosticTag.Unnecessary }, dead.Tags);
        Assert.Empty(await DeadOutcomeActionsAsync(workspace, coordinator, Uri, dead));
    }

    [Fact]
    public async Task TerminalFallibleCondition_IsNotUnnecessary()
    {
        var source = "module M\npure Pick(n: Integer, flag: Boolean): Integer\n"
            + "{\n"
            + "if (flag) { if (n < 0) { return 1; } else if (n + 1 > 0) { return 2; } }\nreturn 0;\n"
            + "verify \"rows\" { (-1, true) == 1\n(1, true) == 2\n(0, false) == 0 }\n}";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(Uri).Count > 0);
        var dead = Assert.Single(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, Uri),
            d => d.Code?.String == DiagnosticCodes.UnreachableOutcome);
        Assert.DoesNotContain(DiagnosticTag.Unnecessary, dead.Tags ?? []);
        Assert.Equal(dead.Range.Start, dead.Range.End);
        Assert.Equal("Pick: false outcome of the `if` on line 4 is unreachable: the condition on line 4 leaves no input that makes it false. Preserve evaluation of the condition when making this branch unconditional.", dead.Message);
    }

    [Fact]
    public async Task DeadElse_ReachesTheMergedPublishWire_AsTrulicCompileReportsIt()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, DeadElse);
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(Uri).Count > 0);

        var dead = Assert.Single(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, Uri),
            d => d.Code?.String == DiagnosticCodes.UnreachableOutcome);
        Assert.Equal(
            ("TRULIC3022", Message, OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error, 9, 15),
            (dead.Code!.Value.String, dead.Message, dead.Severity, dead.Range.Start.Line, dead.Range.Start.Character));
        // The entry is no obligation: no decoration and no result names it.
        Assert.DoesNotContain(
            publisher.Notifications.SelectMany(n => n.Decorations),
            d => d.EntryName.StartsWith("dead_outcomes_", StringComparison.Ordinal));
        Assert.DoesNotContain(
            coordinator.States.SnapshotForFile(Uri),
            r => r.EntryName.StartsWith("dead_outcomes_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeadElse_LoweredInTrulicJson_IsPublishedAtTheLoweredSeverity()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, DeadElse);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(Uri).Count > 0);

        // `trulic compile` reads the same override and reports a warning
        // (CompileCommandTests.DeadOutcome_LoweredToAWarning_…).
        workspace.ProjectConfig = Lowered(Trulic.Compiler.Config.ConfigSeverityOverride.Warning);
        var dead = Assert.Single(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, Uri),
            d => d.Code?.String == DiagnosticCodes.UnreachableOutcome);
        Assert.Equal(
            ("TRULIC3022", Message, OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Warning, 9, 15),
            (dead.Code!.Value.String, dead.Message, dead.Severity, dead.Range.Start.Line, dead.Range.Start.Character));

        workspace.ProjectConfig = Lowered(Trulic.Compiler.Config.ConfigSeverityOverride.None);
        Assert.DoesNotContain(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, Uri),
            d => d.Code?.String == DiagnosticCodes.UnreachableOutcome);
    }

    /// <summary>The whole published diagnostic, on one line.</summary>
    private static string Whole(LspDiagnostic d) =>
        $"{d.Code?.String} {d.Source} {d.Severity} "
        + $"({d.Range.Start.Line},{d.Range.Start.Character})-({d.Range.End.Line},{d.Range.End.Character}) "
        + $"tags=[{string.Join(",", d.Tags ?? [])}] {d.Message}";

    [Fact]
    public async Task DeadElse_IsGreyedOverTheWholeElseBody_AtTheConfiguredSeverity()
    {
        // The editor fades dead code (Unnecessary) over the outcome itself,
        // the else body from `{` to `}`, and keeps the squiggle the
        // configured severity gives it. A code set to "none" is silenced, so
        // nothing is published for it, greyed or not.
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, DeadElse);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(Uri).Count > 0);

        string Published() => Whole(Assert.Single(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, Uri),
            d => d.Code?.String == DiagnosticCodes.UnreachableOutcome));

        Assert.Equal("TRULIC3022 trulic Error (9,15)-(11,9) tags=[Unnecessary] " + Message, Published());
        workspace.ProjectConfig = Lowered(Trulic.Compiler.Config.ConfigSeverityOverride.Warning);
        Assert.Equal("TRULIC3022 trulic Warning (9,15)-(11,9) tags=[Unnecessary] " + Message, Published());
        workspace.ProjectConfig = Lowered(Trulic.Compiler.Config.ConfigSeverityOverride.None);
        Assert.DoesNotContain(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, Uri),
            d => d.Code?.String == DiagnosticCodes.UnreachableOutcome
                || d.Tags?.Contains(DiagnosticTag.Unnecessary) == true);
    }

    private static Trulic.Compiler.Config.TrulicProjectConfig Lowered(Trulic.Compiler.Config.ConfigSeverityOverride severity) =>
        Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Diagnostics = new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>
            {
                [DiagnosticCodes.UnreachableOutcome] = severity,
            },
        };

    [Fact]
    public async Task AnEditThatMakesTheElseLive_ClearsTheFinding()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, DeadElse);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(Uri).Count > 0);

        // `n > 0` leaves 0 to the else, so it is live.
        workspace.UpdateDocument(Uri, DeadElse.Replace("if (n >= 0)", "if (n > 0)", StringComparison.Ordinal));
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(Uri).Count == 0);

        Assert.DoesNotContain(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, Uri),
            d => d.Code?.String == DiagnosticCodes.UnreachableOutcome);
    }

    private const string RowlessDeadElse = """
        module M

        private pure Sign(n: Integer): Integer {
            if (n < 0) {
                return -1
            } else {
                if (n >= 0) {
                    return 1
                } else {
                    return 0
                }
            }
        }

        """;

    [Fact]
    public async Task DeletingAFunctionWhoseOnlyEntryIsItsDeadOutcomes_RepublishesTheFileWithoutIt()
    {
        // Copilot r4441173439: deleting `Sign` left the file no entry, so the
        // reconcile pruned no result and no decoration, and nothing
        // republished. The server's publish on the edit runs before the
        // driver drops the entry, so the editor kept the TRULIC3022 the file
        // no longer holds. Each publish here is what the server sends: the
        // merged set as of that moment.
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, RowlessDeadElse);
        var published = new ConcurrentQueue<string>();
        LiveVerificationCoordinator? live = null;
        void Publish() => published.Enqueue(string.Join(",",
            TrulicLanguageServer.BuildMergedDiagnostics(workspace, live, Uri).Select(d => $"{d.Code?.String} {d.Severity}")));
        using var coordinator = new LiveVerificationCoordinator(
            new RecordingPublisher(), configuredSeverities: null, onResultsChanged: _ => Publish());
        live = coordinator;
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(Uri).Count > 0);

        workspace.UpdateDocument(Uri, "module M\n");
        Publish(); // the server's publish on the edit, before the driver hears of it
        Assert.Equal("TRULIC3022 Error", published.Last());
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);

        Assert.Equal("", published.Last());
    }

    [Fact]
    public async Task QuickFix_RemovesTheDeadElse_AsCompileFixDoes()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, DeadElse);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(Uri).Count > 0);

        var action = Assert.Single(await DeadOutcomeActionsAsync(workspace, coordinator));
        Assert.Equal("Remove else branch (line 10)", action.Title);
        var edit = Assert.Single(action.Edit!.DocumentEdits()[DocumentUri.From(Uri)]);
        Assert.Equal((7, 8, 11, 9, "return 1"),
            (edit.Range.Start.Line, edit.Range.Start.Character, edit.Range.End.Line, edit.Range.End.Character, edit.NewText));
        // The document it leaves is `trulic compile fix`'s output
        // (CompileFixCommandTests.Default_RemovesADeadOutcome_AndTheLastElseIfBecomesElse).
        Assert.Equal("""
            module M

            pure Sign(n: Integer): Integer
            {
                if (n < 0) {
                    return -1
                } else {
                    return 1
                }

                verify "signs" {
                    (-3) == -1
                    (4) == 1
                }
            }

            """, Apply(DeadElse, edit));
    }

    [Theory]
    [InlineData("match n", "> 5", "> 3", "_")]
    [InlineData("match (n, n)", "(> 5, _)", "(> 3, _)", "(_, _)")]
    public async Task DeadArmFix_OffersOnlyTheMiddleArm(string decision, string first, string middle, string fallback)
    {
        var source = $$"""
            module M

            error E {
                Small
            }

            pure Size(n: Integer): Integer
                rejects E
                check n > 10 rejects E.Small
            {
                return {{decision}} {
                    {{first}} => 2
                    {{middle}} => 1
                    {{fallback}} => 0
                }

                verify "sizes" {
                    (12) == 2
                    (10) rejects E.Small
                }
                verify "always two" forall (n) where n > 10 {
                    (n) == 2
                }
            }

            """.ReplaceLineEndings("\n");
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(Uri).Count > 0);
        var diagnostic = Assert.Single(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, Uri),
            d => d.Code?.String == DiagnosticCodes.UnreachableOutcome);
        Assert.Equal((12, 8), (diagnostic.Range.Start.Line, diagnostic.Range.Start.Character));
        var action = Assert.Single(await DeadOutcomeActionsAsync(workspace, coordinator, Uri, diagnostic));
        var edit = Assert.Single(action.Edit!.DocumentEdits()[DocumentUri.From(Uri)]);
        Assert.Equal(source.Replace($"{middle} => 1", "", StringComparison.Ordinal), Apply(source, edit));
    }

    [Fact]
    public async Task QuickFix_RemovesDeadMiddleThen_WithoutNestingTheRemainingChain()
    {
        var source = """
            module M

            pure Pick(n: Integer): Integer
            {
                if (n < 0) {
                    return 1
                } else if (n < -5) {
                    return 99
                } else if (n == 0) {
                    return 2
                }
                return 3

                verify "signs" {
                    (-1) == 1
                    (0) == 2
                    (8) == 3
                }
            }
            """.ReplaceLineEndings("\n");
        var expected = """
            module M

            pure Pick(n: Integer): Integer
            {
                if (n < 0) {
                    return 1
                } else if (n == 0) {
                    return 2
                }
                return 3

                verify "signs" {
                    (-1) == 1
                    (0) == 2
                    (8) == 3
                }
            }
            """.ReplaceLineEndings("\n");
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, source);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(Uri).Count > 0);
        var diagnostic = Assert.Single(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, Uri),
            d => d.Code?.String == DiagnosticCodes.UnreachableOutcome);
        var action = Assert.Single(await DeadOutcomeActionsAsync(workspace, coordinator, Uri, diagnostic));
        var edit = Assert.Single(action.Edit!.DocumentEdits()[DocumentUri.From(Uri)]);
        Assert.Equal(expected, Apply(source, edit));
    }

    [Fact]
    public async Task QuickFix_IsNotOffered_OnceTheFunctionChangedSinceZ3Answered()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, DeadElse);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(Uri).Count > 0);

        // The document moves on before the live run sees it: the stored
        // finding names text that is no longer there, so nothing is offered.
        workspace.UpdateDocument(Uri, DeadElse.Replace("return 0", "return 0 + 0", StringComparison.Ordinal));

        Assert.Empty(await DeadOutcomeActionsAsync(workspace, coordinator));
    }

    [Fact]
    public async Task QuickFix_IsNotOffered_OnceTheModuleDeclaresTheFunctionTwice()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, DeadElse);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(Uri).Count > 0);
        Assert.Single(await DeadOutcomeActionsAsync(workspace, coordinator));

        // A second `Sign` below the first leaves the first as Z3 answered it,
        // but the module no longer analyzes (TRULIC2003), and `trulic compile
        // fix` leaves such a system as written
        // (DeadOutcomeRemovalTests.ASystemThatDoesNotAnalyze_IsLeftAsWritten).
        var sign = DeadElse["module M\n".Length..];
        workspace.UpdateDocument(Uri, DeadElse + sign);

        Assert.Empty(await DeadOutcomeActionsAsync(workspace, coordinator));
    }

    [Fact]
    public async Task QuickFix_IsNotOffered_WhenTrulicJsonLowersTheCode()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(Uri, DeadElse);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(Uri, workspace.GetDocumentSource(Uri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(Uri).Count > 0);
        Assert.Single(await DeadOutcomeActionsAsync(workspace, coordinator));

        // A lowered TRULIC3022 keeps the outcome, as `trulic compile fix`
        // keeps it (CompileFixCommandTests.Check_OnADeadOutcomeTheProjectLowered_ExitsZero_AndDoesNotWrite).
        workspace.ProjectConfig = Lowered(Trulic.Compiler.Config.ConfigSeverityOverride.Warning);

        Assert.Empty(await DeadOutcomeActionsAsync(workspace, coordinator));
    }

    /// <summary>A member of a workspace lowers the code for its own modules.</summary>
    [Theory]
    [InlineData("""{ "diagnostics": { "TRULIC3022": "warning" } }""", 0)]
    [InlineData("{}", 1)]
    public async Task QuickFix_FollowsTheSettingsOfTheProjectThatHoldsTheFile(string settings, int offered)
    {
        var root = Directory.CreateTempSubdirectory("trulic-lsp-member-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, ".git"));
            Directory.CreateDirectory(Path.Combine(root, "Member"));
            File.WriteAllText(Path.Combine(root, "trulic.json"), """{ "projects": ["Member"] }""");
            File.WriteAllText(Path.Combine(root, "Member", "trulic.json"), settings);
            var file = Path.Combine(root, "Member", "M.trulic");
            File.WriteAllText(file, DeadElse);
            var workspace = new TrulicWorkspace();
            TrulicLanguageServer.OpenFolder(workspace, root);
            var uri = TrulicWorkspace.PathToUri(file);
            workspace.OpenDocument(uri, DeadElse);
            using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
            await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentSource(uri)!);
            await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(uri).Count > 0);
            var dead = Assert.Single(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, uri),
                d => d.Code?.String == DiagnosticCodes.UnreachableOutcome);

            Assert.Equal(offered, (await DeadOutcomeActionsAsync(workspace, coordinator, uri, dead)).Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private const string LibUri = "file:///lib.trulic";
    private const string AppUri = "file:///app.trulic";

    // `Quantity`'s check makes App's then side dead; App reads it from Lib.
    private const string Lib = """
        module Lib

        error E {
          NotPositive
        }

        type Quantity: Integer
          check value > 0 rejects E.NotPositive

        """;

    private const string App = """
        module App

        import Lib { Quantity }

        pure Label(q: Quantity): Integer
        {
          if (q <= 0) {
            return 0
          }
          return 1

          verify "labels" {
            (3) == 1
          }
        }

        """;

    private static async Task<(TrulicWorkspace, LiveVerificationCoordinator, LspDiagnostic)> AppWithItsDeadThenAsync()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(LibUri, Lib);
        workspace.OpenDocument(AppUri, App);
        var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync(LibUri, workspace.GetDocumentSource(LibUri)!);
        await coordinator.OnDocumentChangedAsync(AppUri, workspace.GetDocumentSource(AppUri)!);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile(AppUri).Count > 0);
        var dead = Assert.Single(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, AppUri),
            d => d.Code?.String == DiagnosticCodes.UnreachableOutcome);
        Assert.Equal(
            "Label: then branch (line 7) is unreachable: the condition on line 7 and the checks of `Quantity` leave no input for it. Remove it.",
            dead.Message);
        return (workspace, coordinator, dead);
    }

    [Fact]
    public async Task QuickFix_IsOffered_OnAnOutcomeAnotherFilesAliasCheckMakesDead()
    {
        var (workspace, coordinator, dead) = await AppWithItsDeadThenAsync();
        using var owned = coordinator;

        var action = Assert.Single(await DeadOutcomeActionsAsync(workspace, coordinator, AppUri, dead));
        Assert.Equal("Remove then branch (line 7)", action.Title);
    }

    [Fact]
    public async Task QuickFix_IsNotOffered_OnceAnotherFilesAliasCheckChangedSinceZ3Answered()
    {
        // Copilot r4439292398: the quick fix checked only the function's own
        // fingerprint, so once Lib's check admitted the then side (in the
        // workspace, before the live run saw it) it still removed it.
        var (workspace, coordinator, dead) = await AppWithItsDeadThenAsync();
        using var owned = coordinator;

        workspace.UpdateDocument(LibUri, Lib.Replace("check value > 0", "check value > -5", StringComparison.Ordinal));

        Assert.Empty(await DeadOutcomeActionsAsync(workspace, coordinator, AppUri, dead));
    }

    private static Task<List<CodeAction>> DeadOutcomeActionsAsync(
        TrulicWorkspace workspace, LiveVerificationCoordinator coordinator)
    {
        var at = new Position(9, 15);
        return DeadOutcomeActionsAsync(workspace, coordinator, Uri, new LspDiagnostic
        {
            Code = DiagnosticCodes.UnreachableOutcome,
            Message = Message,
            Range = new LspRange(at, new Position(at.Line, at.Character + 1)),
        });
    }

    private static async Task<List<CodeAction>> DeadOutcomeActionsAsync(
        TrulicWorkspace workspace, LiveVerificationCoordinator coordinator, string uri, LspDiagnostic diagnostic)
    {
        var at = diagnostic.Range.Start;
        var handler = new TrulicCodeActionHandler(workspace, () => coordinator);
        var result = await handler.Handle(
            new CodeActionParams
            {
                TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(uri) },
                Range = new LspRange(at, at),
                Context = new CodeActionContext { Diagnostics = new Container<LspDiagnostic>(diagnostic) },
            },
            CancellationToken.None);
        return [.. (result ?? new CommandOrCodeActionContainer())
            .Where(i => i.IsCodeAction && i.CodeAction!.Diagnostics?.Any(d => d.Code?.String == DiagnosticCodes.UnreachableOutcome) == true)
            .Select(i => i.CodeAction!)];
    }

    private static string Apply(string source, TextEdit edit)
    {
        int Offset(Position at)
        {
            var offset = 0;
            for (var line = 0; line < at.Line; line++)
                offset = source.IndexOf('\n', offset) + 1;
            return offset + at.Character;
        }
        var start = Offset(edit.Range.Start);
        var end = Offset(edit.Range.End);
        return source[..start] + edit.NewText + source[end..];
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = System.DateTime.UtcNow + HangGuard.Bound;
        while (!condition() && System.DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.True(condition(), "Timed out waiting for the dead-outcome entry.");
    }
}
