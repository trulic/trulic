using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Verification;
using Trulic.Testing;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// The editor judges a function's outcome obligation (TRULIC3005) only when
/// the rows of every function that calls it ran against the current text
/// (#1278 D, review N3): a caller's row credits the callee. Each case reads
/// the callee file's whole TRULIC3005 list, which always holds the outcome
/// of <c>Other</c> that no row takes, so an empty answer for <c>Clamp</c>
/// cannot pass for a list that was never computed.
/// <list type="bullet">
/// <item>An open caller credits: Clamp owes only `n &gt; 100`.</item>
/// <item>A caller whose tab closed keeps its report while the workspace
/// text is the text it ran (review r4438957998): Clamp is still judged.</item>
/// <item>A closed caller whose report went stale runs its rows again over
/// the workspace text (review N15), and Clamp is judged with them: the
/// caller's text changed on disk, or Clamp's did.</item>
/// <item>An edit of the caller's row refreshes the callee's file
/// (review r4438958005), whose list then moves.</item>
/// </list>
/// </summary>
public class CallerRowGatingTests
{
    [Fact]
    public async Task OutcomeLoss_FollowsItsEntryAcrossEdits()
    {
        const string source = """
            module LossProbe
            error NotFine { Coarse }
            type Fine: Rational
              check value rounded Floor to 2000 == value rejects NotFine.Coarse
              verify "fine" {
                (1) == 1
                (1 / 3) rejects NotFine.Coarse
              }
            pure G(x: Integer): Integer
            {
              return x

              verify "g" { (1) == 1 }
            }
            """;
        var module = Parse(source);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module.Module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        coordinator.Initialize([("loss.trulic", module)]);
        await coordinator.OnDocumentChangedAsync("loss.trulic", module);
        await WaitUntilAsync(() => coordinator.States.SnapshotForFile("loss.trulic")
            .Any(row => row.Claim == Trulic.Verification.ModuleVcClaim.OutcomeReachability));
        var before = Assert.Single(coordinator.States.SnapshotForFile("loss.trulic"),
            row => row.Claim == Trulic.Verification.ModuleVcClaim.OutcomeReachability);
        Assert.Equal("check:LossProbe.Fine", before.TargetFunction);
        Assert.Equal(Trulic.Verification.VerificationState.Unverified, before.State);
        var decoration = Assert.Single(publisher.Notifications.Last().Decorations,
            row => row.EntryName == before.EntryName);
        Assert.Equal(LiveDecorationState.Unverified, decoration.State);

        var edited = source.Replace("verify \"g\" { (1) == 1 }", "verify \"g\" { (2) == 2 }", System.StringComparison.Ordinal);
        await coordinator.OnDocumentChangedAsync("loss.trulic", Parse(edited));
        Assert.Equal(before, Assert.Single(coordinator.States.SnapshotForFile("loss.trulic"),
            row => row.Claim == Trulic.Verification.ModuleVcClaim.OutcomeReachability));
        Assert.Equal(decoration, Assert.Single(publisher.Notifications.Last().Decorations,
            row => row.EntryName == before.EntryName));

        await coordinator.OnDocumentChangedAsync("loss.trulic", Parse(edited.Replace("to 2000", "to 2", System.StringComparison.Ordinal)));
        Assert.DoesNotContain(coordinator.States.SnapshotForFile("loss.trulic"),
            row => row.Claim == Trulic.Verification.ModuleVcClaim.OutcomeReachability);
        Assert.DoesNotContain(publisher.Notifications.Last().Decorations,
            row => row.EntryName == before.EntryName);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(2000)]
    public void SuggestionResourceLoss_IsExplicitAndNeverMemoizedAsANegativeAnswer(int precision)
    {
        var module = Parse($$"""
            module SuggestionLoss
            pure F(x: Rational, flag: Boolean): Rational
            {
              if (flag) { return x rounded Floor to {{precision}} } return 0

              verify "zero" { (1, false) == 0 }
            }
            """);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module.Module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var function = Assert.Single(module.Module.Declarations.OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>());
        var branch = Assert.Single(function.Body!.Statements.OfType<Trulic.Compiler.Syntax.Views.IfStatementSyntax>());
        var location = branch.Location;
        var key = new Trulic.Verification.Coverage.OutcomeKey(location.Line, location.Column,
            Trulic.Compiler.Lowering.BranchSiteKind.If, 1);
        var asked = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.IReadOnlyList<Trulic.Verification.Coverage.OutcomeKey>> { ["SuggestionLoss.F"] = new[] { key } };
        var hashes = new System.Collections.Generic.Dictionary<string, ulong> { ["SuggestionLoss.F"] = 1 };
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        var method = typeof(LiveVerificationCoordinator).GetMethod("SuggestedRows", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var result = Assert.IsType<Trulic.Verification.RowSuggestion.RowBatch>(method.Invoke(coordinator, [new System.Collections.Generic.List<ParsedModule> { module.Module }, asked, hashes]));
            Assert.Equal(precision == 2000 ? 1 : 0, result.OperationalLosses.Count);
            Assert.Equal(precision == 2000 ? 0 : 1, result.Count);
        }
        Assert.Equal(precision == 2000 ? 2 : 1, coordinator.SuggestionSolves);
    }

    [Fact]
    public async Task ADelegatedUnionEdit_RefreshesTheDecoratorsDeadEntryDomain()
    {
        const string state = """
            module Gate.DelegatedState
            error Fault { Bad }
            union Status {
              Open
              Paid
              transitions {
                Go(n: Integer) { Open => Paid when n > 0
                  otherwise rejects Fault.Bad }
                verify "union" { Go(Open, 2) == Paid
                  Go(Open, 0) rejects Fault.Bad }
              }
            }
            """;
        const string owner = """
            module Gate.DelegatedOwner
            import Gate.DelegatedState { Status, Fault }
            shape Item {
              State: Status
              transitions on State {
                Go check n > 0 rejects Fault.Bad
                verify "row" { Go(Item { State: Status.Open }, 2) is { State: Status.Paid } }
              }
            }
            """;
        var stateModule = Parse(state);
        var ownerModule = Parse(owner);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([stateModule.Module, ownerModule.Module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        coordinator.Initialize([("state.trulic", stateModule), ("owner.trulic", ownerModule)]);
        await coordinator.OnDocumentChangedAsync("state.trulic", stateModule);
        await coordinator.OnDocumentChangedAsync("owner.trulic", ownerModule);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile("owner.trulic").Count
            + coordinator.ExtraDiagnosticsForFile("owner.trulic").Count > 0);
        Assert.Equal(new[] { "TRULIC3022: Item.Go: check leaf (line 6) is never false: the condition on line 6 leaves no input that makes it false. Remove it." },
            coordinator.DeadOutcomeDiagnosticsForFile("owner.trulic").Select(d => d.Code + ": " + d.Message));
        Assert.Empty(coordinator.ExtraDiagnosticsForFile("owner.trulic"));

        var edited = Parse(state.Replace("when n > 0", "when n >= 0", System.StringComparison.Ordinal)
            .Replace("Go(Open, 0)", "Go(Open, -1)", System.StringComparison.Ordinal));
        await coordinator.OnDocumentChangedAsync("state.trulic", edited);
        await WaitUntilAsync(() => coordinator.ExtraDiagnosticsForFile("owner.trulic").Count > 0);
        Assert.Empty(coordinator.DeadOutcomeDiagnosticsForFile("owner.trulic"));
        Assert.Equal(new[] { "TRULIC3005: Gate.DelegatedOwner.Item.Go: Check outcome 0 is reached by no verify row. "
            + "The verifier could not name inputs a row can write that reach it, so no row is suggested" },
            coordinator.ExtraDiagnosticsForFile("owner.trulic").Select(d => d.Code + ": " + d.Message));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransitionDeadCheck_EditMakesItLiveAndMovesItsSource(bool fact)
    {
        var entry = fact ? "Ev { A evt: _ => Paid\n check true rejects Fault.Bad }"
            : "Go(n: Integer): Open => Paid\n check true rejects Fault.Bad";
        var row = fact ? "[Ev.A(1)] from Open == Paid" : "Go(Open, 1) == Paid";
        var source = $$"""
            module Gate.DeadOwner
            error Fault { Bad }
            union Ev { A(N: Integer) }
            union Status {
              Open
              Paid
              transitions {
                init Open
                {{entry}}
                verify "row" { {{row}} }
              }
            }
            """;
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        var module = Parse(source);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module.Module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        coordinator.Initialize([("dead.trulic", module)]);
        await coordinator.OnDocumentChangedAsync("dead.trulic", module);
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile("dead.trulic").Count > 0);
        var dead = Assert.Single(coordinator.DeadOutcomeDiagnosticsForFile("dead.trulic"));
        var name = fact ? "Status.handles:Ev" : "Status.Go";
        Assert.Equal("TRULIC3022", dead.Code);
        Assert.Equal(name + ": check leaf (line 10) is never false: the condition on line 10 leaves no input that makes it false. Remove it.", dead.Message);
        Assert.Empty(coordinator.ExtraDiagnosticsForFile("dead.trulic"));
        Assert.Null(Trulic.Verification.DeadOutcomeRemoval.Plan(Trulic.Compiler.Syntax.Tree.SyntaxTree.Parse(source),
            Assert.Single(coordinator.DeadOutcomeFindingsForFile("dead.trulic"))));

        await coordinator.OnDocumentChangedAsync("dead.trulic", Parse("\n" + source));
        await WaitUntilAsync(() => coordinator.DeadOutcomeDiagnosticsForFile("dead.trulic").SingleOrDefault()?.Location.Line == 11);
        Assert.Equal(dead.Message.Replace("line 10", "line 11", System.StringComparison.Ordinal),
            Assert.Single(coordinator.DeadOutcomeDiagnosticsForFile("dead.trulic")).Message);

        var edited = source.Replace("check true", "check " + (fact ? "evt.N" : "n") + " > 0", System.StringComparison.Ordinal);
        await coordinator.OnDocumentChangedAsync("dead.trulic", Parse(edited));
        await WaitUntilAsync(() => coordinator.ExtraDiagnosticsForFile("dead.trulic").Count > 0);
        Assert.Empty(coordinator.DeadOutcomeDiagnosticsForFile("dead.trulic"));
        Assert.Equal(new[] { "Gate.DeadOwner." + name + ": Check outcome 0 is reached by no verify row. "
            + "The verifier could not name inputs a row can write that reach it, so no row is suggested" },
            coordinator.ExtraDiagnosticsForFile("dead.trulic").Select(d => d.Message));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransitionProof_DomainEditRefreshesNestedGuardAndCheckCredit(bool check)
    {
        const string condition = "n > 0 ? n > 1 : true";
        var arrow = check ? "Open => Paid\n check " + condition + " rejects Fault.Bad"
            : "Open => Paid when " + condition + "\n Open => Open";
        var source = $$"""
            module Gate.ProofDomain
            error Fault { Bad }
            union Status {
              Open
              Paid
              transitions {
                Pay(n: Integer) { {{arrow}} }
                verify "domain" forall (state, n) where n <= 0 {
                  Pay(state, n) == Paid
                }
              }
            }
            """;
        var module = Parse(source);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module.Module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        coordinator.Initialize([("proof.trulic", module)]);
        string[] Errors() => [.. coordinator.ExtraDiagnosticsForFile("proof.trulic")
            .Where(d => d.Code == "TRULIC3005").Select(d => d.Code + ": " + d.Message).OrderBy(s => s, System.StringComparer.Ordinal)];
        const string suffix = " is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested";
        string[] Expected(int side) => [
            "TRULIC3005: Gate.ProofDomain.Status.Pay: " + (check ? "Check" : "Guard") + " outcome 0" + suffix,
            "TRULIC3005: Gate.ProofDomain.Status.Pay: If outcome " + side + suffix,
        ];
        await coordinator.OnDocumentChangedAsync("proof.trulic", module);
        await WaitUntilAsync(() => Errors().Length > 0);
        Assert.Equal(Expected(1), Errors());
        await coordinator.OnDocumentChangedAsync("proof.trulic", Parse(source.Replace("where n <= 0", "where n > 1", System.StringComparison.Ordinal)));
        await WaitUntilAsync(() => Errors().Any(error => error.Contains("If outcome 0", System.StringComparison.Ordinal)));
        Assert.Equal(Expected(0), Errors());
        Assert.Empty(coordinator.DeadOutcomeDiagnosticsForFile("proof.trulic"));
    }

    [Fact]
    public async Task TransitionOwners_PublishAndClearUntakenArrows()
    {
        const string source = """
            module Gate.Transitions
            error Fault { Bad }
            union Status {
              Open
              Paid
              transitions {
                Pay(n: Integer) {
                  Open => Paid when n >= 10
                  Open => Paid when n > 0
                  otherwise rejects Fault.Bad
                }
                verify "rows" {
                  Pay(Open, 10) == Paid
                  Pay(Open, -1) rejects Fault.Bad
                }
              }
            }
            """;
        var module = Parse(source);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module.Module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        coordinator.Initialize([("transitions.trulic", module)]);
        await coordinator.OnDocumentChangedAsync("transitions.trulic", module);
        string[] Errors() => [.. coordinator.ExtraDiagnosticsForFile("transitions.trulic")
            .Where(d => d.Code == "TRULIC3005").Select(d => d.Message)];
        await WaitUntilAsync(() => Errors().Length == 2);
        const string suffix = " is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested";
        Assert.Equal(new[] {
            "Gate.Transitions.Status.Pay: Arrow outcome 0" + suffix,
            "Gate.Transitions.Status.Pay: Guard outcome 1" + suffix,
        }, Errors());
        var edited = Parse(source.Replace("Pay(Open, 10) == Paid", "Pay(Open, 10) == Paid\n      Pay(Open, 1) == Paid", System.StringComparison.Ordinal));
        await coordinator.OnDocumentChangedAsync("transitions.trulic", edited);
        await WaitUntilAsync(() => Errors().Length == 0);
        Assert.Empty(Errors());
    }

    [Theory]
    [InlineData("type Item: Integer check value > 0 rejects Bad", 1)]
    [InlineData("type Item: Integer check value > 0 rejects Bad", 2)]
    [InlineData("type Item: Integer check value > 0 rejects Bad", 3)]
    [InlineData("shape Item { N: Integer\n check N > 0 rejects Bad }", 1)]
    [InlineData("shape Item { N: Integer\n check N > 0 rejects Bad }", 2)]
    [InlineData("shape Item { N: Integer\n check N > 0 rejects Bad }", 3)]
    [InlineData("entity Item { Id: Integer\n check Id > 0 rejects Bad }", 1)]
    [InlineData("entity Item { Id: Integer\n check Id > 0 rejects Bad }", 2)]
    [InlineData("entity Item { Id: Integer\n check Id > 0 rejects Bad }", 3)]
    public async Task DuplicateCheckedEdit_PublishesDiagnostics(string declaration, int count)
    {
        const string uri = "file:///owners.trulic";
        var workspace = new TrulicWorkspace();
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        string Source(int copies) => "module Edit.Owners\nerror Fault { Bad }\n"
            + string.Join("\n", Enumerable.Repeat(declaration.Replace("rejects Bad", "rejects Fault.Bad", System.StringComparison.Ordinal), copies))
            + "\npure F(): Integer {\n  return 1\n\n  verify \"ok\" { () == 1 }\n}\n";
        workspace.OpenDocument(uri, Source(1));
        await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentSource(uri)!);
        workspace.UpdateDocument(uri, Source(count));
        await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentSource(uri)!);
        var diagnostics = TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, uri);
        var duplicates = diagnostics.Where(d => d.Code?.String == DiagnosticCodes.DuplicateDeclaration).ToArray();
        var width = declaration.Count(character => character == '\n') + 1;
        Assert.Equal(Enumerable.Range(1, count - 1).Select(index =>
                ("TRULIC2003", 2 + width * index, 0, "Duplicate type declaration 'Item'", OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error)),
            duplicates.Select(d => (d.Code!.Value.String!, d.Range.Start.Line, d.Range.Start.Character, d.Message, d.Severity!.Value)));
        Assert.NotEmpty(publisher.Notifications);
        workspace.UpdateDocument(uri, Source(1));
        await coordinator.OnDocumentChangedAsync(uri, workspace.GetDocumentSource(uri)!);
        Assert.DoesNotContain(TrulicLanguageServer.BuildMergedDiagnostics(workspace, coordinator, uri),
            d => d.Code?.String == DiagnosticCodes.DuplicateDeclaration);
    }

    [Fact]
    public async Task ACallerEdit_RefreshesCheckOwnerEvidence()
    {
        const string libSource = """
            module Gate.CheckLib
            error Fault { Bad }
            type Item: Integer
              check value > 0 && value < 10 rejects Fault.Bad
            pure Other(flag: Boolean): Integer
            {
              if (flag) { return 1 }
              return 0

              verify "other" { (false) == 0 }
            }
            """;
        const string appSource = """
            module Gate.CheckApp
            import Gate.CheckLib { Item, Fault }
            pure Caller(n: Integer): Integer rejects Fault
            {
              let item = Item(n); return n

              verify "all leaves" {
                (0) rejects Fault.Bad
                (1) == 1
                (10) rejects Fault.Bad
              }
            }
            """;
        const string sentinel = "TRULIC3005: Other: then branch of `if (flag)` (line 7) is reached by no verify row. "
            + "The inputs (flag = true) reach it: `trulic compile fix` adds the row `(true) == ___`, and the expected value is yours to state";
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        var lib = Parse(libSource);
        var app = Parse(appSource);
        coordinator.Initialize([("lib.trulic", lib), ("app.trulic", app)]);
        await coordinator.OnDocumentChangedAsync("lib.trulic", lib);
        await coordinator.OnDocumentChangedAsync("app.trulic", app);
        string[] Errors() => [.. coordinator.ExtraDiagnosticsForFile("lib.trulic")
            .Where(d => d.Code == "TRULIC3005").Select(d => $"{d.Code}: {d.Message}")];
        await WaitUntilAsync(() => Errors().Length == 1);
        Assert.Equal(new[] { sentinel }, Errors());
        var edited = Parse(appSource.Replace("(10) rejects Fault.Bad", "", System.StringComparison.Ordinal));
        await coordinator.OnDocumentChangedAsync("app.trulic", edited);
        await WaitUntilAsync(() => Errors().Length == 2);
        var actual = Errors();
        Assert.Equal(2, actual.Length);
        AssertIntegerSuggestion(actual[0],
            "TRULIC3005: Item: the false side of check `value < 10` (line 4) is reached by no verify row. Previously reached through Gate.CheckApp.Caller: Caller \"all leaves\" row at 10:5. ",
            "value", value => value >= 10);
        Assert.Equal(sentinel, actual[1]);
    }

    private sealed class RecordingPublisher : ILiveDecorationPublisher
    {
        public ConcurrentQueue<LiveDecorationsParams> Notifications { get; } = new();
        public void Publish(LiveDecorationsParams payload) => Notifications.Enqueue(payload);
    }

    // Clamp's own row takes neither then; Price's row takes `n < 0`; no row
    // takes `n > 100`. Other has no caller, and no row takes its then.
    private const string Lib = """
        module Gate.Lib

        pure Clamp(n: Integer): Integer
        {
          if (n < 0) {
            return 0
          }
          if (n > 100) {
            return 100
          }
          return n

          verify "clamp" {
            (5) == 5
          }
        }

        pure Other(n: Integer): Integer
        {
          if (n > 9) {
            return 9
          }
          return n

          verify "other" {
            (1) == 1
          }
        }
        """;

    private const string App = """
        module Gate.App

        import Gate.Lib { Clamp }

        pure Price(n: Integer): Integer
        {
          return Clamp(n)

          verify "price" {
            (-3) == 0
          }
        }
        """;

    private static void AssertHighOwed(string[] actual)
    {
        Assert.Equal(2, actual.Length);
        AssertIntegerSuggestion(actual[0],
            "TRULIC3005 (8,16): Clamp: then branch of `if (n > 100)` (line 8) is reached by no verify row. ",
            "n", n => n > 100);
        AssertOtherOwed(actual[1]);
    }

    private static (string Clamp, string Other) AssertLowOwed(string[] actual, string previousCaller)
    {
        Assert.Equal(2, actual.Length);
        var clamp = AssertIntegerSuggestion(actual[0],
            $"TRULIC3005 (5,14): Clamp: then branch of `if (n < 0)` (line 5) is reached by no verify row. Previously reached through {previousCaller}. ",
            "n", n => n < 0);
        return (clamp, AssertOtherOwed(actual[1]));
    }

    private static string AssertOtherOwed(string actual) => AssertIntegerSuggestion(actual,
        "TRULIC3005 (20,14): Other: then branch of `if (n > 9)` (line 20) is reached by no verify row. ",
        "n", n => n > 9);

    private static string AssertIntegerSuggestion(string actual, string diagnostic, string parameter, Func<long, bool> reachesOutcome)
    {
        var prefix = Regex.Escape($"{diagnostic}The inputs ({parameter} = ");
        var match = Regex.Match(actual,
            $@"\A{prefix}(-?[0-9]+)\) reach it: `trulic compile fix` adds the row `\(\1\) == ___`, and the expected value is yours to state\z");
        Assert.True(match.Success, $"Unexpected diagnostic:\n{actual}");
        var input = match.Groups[1].Value;
        Assert.True(reachesOutcome(long.Parse(input, CultureInfo.InvariantCulture)), $"Suggested input does not reach the outcome:\n{actual}");
        return $"({input}) == ___";
    }

    private static string[] Owed(LiveVerificationCoordinator coordinator, System.Func<System.Collections.Generic.IReadOnlyList<SourceModule>>? closure = null) =>
    [
        .. coordinator.ExtraDiagnosticsForFile("lib.trulic", closure)
            .Where(d => d.Code == "TRULIC3005")
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}): {d.Message}"),
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialCallbacks_KeepClosedWorkspaceHistory(bool closeCallee) =>
        await PartialCallbacksAsync(closeCallee, rejectRecheck: false);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialCallbacks_AcceptedSentinelSnapshotSurvivesAStaleRecheck(bool closeCallee) =>
        await PartialCallbacksAsync(closeCallee, rejectRecheck: true);

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public async Task PartialCallbacks_FinalSnapshotsRetryGenerationRejection(bool closeCallee, int finalRace) =>
        await PartialCallbacksAsync(closeCallee, rejectRecheck: true, finalRace);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task PartialCallbacks_FinalCalleeWaitRejectsMissingOrChangedPopulation(int wrongPopulation) =>
        await PartialCallbacksAsync(false, rejectRecheck: true, wrongPopulation: wrongPopulation);

    private static async Task PartialCallbacksAsync(bool closeCallee, bool rejectRecheck, int finalRace = 0, int wrongPopulation = 0)
    {
        const string dependency = "module Gate.Dependency\npure Normalize(n: Integer): Integer {\n  return n\n\n  verify \"own\" { (5) == 5 }\n}";
        const string sentinelSource = "module Gate.Sentinel\npure Sentinel(flag: Boolean): Integer {\n  if (flag) { return 1 } return 0\n\n  verify \"own\" { (false) == 0 }\n}";
        const string sentinelOwed = "TRULIC3005 (3,13): Sentinel: then branch of `if (flag)` (line 3) is reached by no verify row. The inputs (flag = true) reach it: `trulic compile fix` adds the row `(true) == ___`, and the expected value is yours to state";
        var lib = Parse(Lib.Replace("module Gate.Lib", "module Gate.Lib\nimport Gate.Dependency { Normalize }", System.StringComparison.Ordinal)
            .Replace("return n", "return Normalize(n)", System.StringComparison.Ordinal));
        var app = Parse(App);
        var dep = Parse(dependency);
        var sentinel = Parse(sentinelSource);
        System.Collections.Generic.IReadOnlyList<SourceModule> Workspace() => [lib, app, dep, sentinel];
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([.. Workspace().Select(m => m.Module)]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        coordinator.Initialize([("lib.trulic", lib), ("app.trulic", app), ("dep.trulic", dep), ("sentinel.trulic", sentinel)]);
        foreach (var (path, module) in new[] { ("lib.trulic", lib), ("app.trulic", app), ("dep.trulic", dep), ("sentinel.trulic", sentinel) })
            await coordinator.OnDocumentChangedAsync(path, module);
        string[] observed = [];
        await WaitUntilAsync(() => (observed = Owed(coordinator, Workspace)).Length == 2);
        const string other = "TRULIC3005 (21,14): Other: then branch of `if (n > 9)` (line 21) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested";
        Assert.True(new[] { "TRULIC3005 (9,16): Clamp: then branch of `if (n > 100)` (line 9) is reached by no verify row. The verifier could not name inputs a row can write that reach it, so no row is suggested", other }.SequenceEqual(observed), string.Join("\n", observed));
        app = Parse(App.Replace("(-3) == 0", "(500) == 100", System.StringComparison.Ordinal));
        await coordinator.OnDocumentChangedAsync("app.trulic", app);
        await WaitUntilAsync(() => (observed = Owed(coordinator, Workspace)).Any(s => s.Contains("if (n < 0)", System.StringComparison.Ordinal)));
        var expected = new[] { "TRULIC3005 (6,14): Clamp: then branch of `if (n < 0)` (line 6) is reached by no verify row. Previously reached through Gate.App.Price: Price \"price\" row at 10:5. The verifier could not name inputs a row can write that reach it, so no row is suggested", other };
        Assert.True(expected.SequenceEqual(observed), string.Join("\n", observed));
        await coordinator.OnDocumentClosedAsync("dep.trulic");
        if (closeCallee) await coordinator.OnDocumentClosedAsync("lib.trulic");
        sentinel = Parse(sentinelSource + "\n");
        await coordinator.OnDocumentChangedAsync("sentinel.trulic", sentinel);
        string[] Sentinel() => [.. coordinator.ExtraDiagnosticsForFile("sentinel.trulic", Workspace)
            .Where(d => d.Code == "TRULIC3005").Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}): {d.Message}")];
        string[] sentinelObserved = [];
        await WaitUntilAsync(() => (sentinelObserved = Sentinel()).Length == 1);
        Assert.Equal(new[] { sentinelOwed }, sentinelObserved);
        await coordinator.OnDocumentChangedAsync("dep.trulic", dep);
        if (closeCallee) await coordinator.OnDocumentChangedAsync("lib.trulic", lib);

        await WaitUntilAsync(() => (observed = Owed(coordinator, Workspace)).Length == 2);
        Assert.True(expected.SequenceEqual(observed), string.Join("\n", observed));
        await coordinator.WorkIdle.WaitAsync(System.TimeSpan.FromSeconds(30));
        var accepted = false;
        var readsAfterAcceptance = 0;
        var admissions = 0;
        var readingThread = 0;
        string[] ReadSentinel()
        {
            if (accepted) readsAfterAcceptance++;
            readingThread = System.Environment.CurrentManagedThreadId;
            try { return Sentinel(); }
            finally { readingThread = 0; }
        }
        if (rejectRecheck)
            coordinator.BeforeCallerContextCommit = () =>
            {
                if (!accepted || readingThread != System.Environment.CurrentManagedThreadId) return;
                coordinator.BeforeCallerContextCommit = null;
                typeof(LiveVerificationCoordinator).GetMethod("OnCoverage",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(coordinator, [new Trulic.Verification.DriverRun([], [])]);
                admissions++;
            };
        try
        {
            await WaitUntilAsync(() =>
            {
                sentinelObserved = ReadSentinel();
                if (sentinelObserved.Length == 1) accepted = true;
                return sentinelObserved.Length == 1;
            });
            Assert.Equal(new[] { sentinelOwed }, sentinelObserved);
            if (rejectRecheck)
            {
                Assert.Equal(0, readsAfterAcceptance);
                Assert.Empty(ReadSentinel());
                Assert.Equal(1, readsAfterAcceptance);
                Assert.Equal(1, admissions);
                var finalAdmissions = 0;
                var finalReadingThread = 0;
                string[] ReadFinal(System.Func<string[]> read)
                {
                    finalReadingThread = System.Environment.CurrentManagedThreadId;
                    try { return read(); }
                    finally { finalReadingThread = 0; }
                }
                void AdmitDuringNextRead()
                {
                    coordinator.BeforeCallerContextCommit = () =>
                    {
                        if (System.Environment.CurrentManagedThreadId != finalReadingThread) return;
                        coordinator.BeforeCallerContextCommit = null;
                        typeof(LiveVerificationCoordinator).GetMethod("OnCoverage",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                            .Invoke(coordinator, [new Trulic.Verification.DriverRun([], [])]);
                        finalAdmissions++;
                    };
                }
                if (finalRace == 1) AdmitDuringNextRead();
                await WaitUntilAsync(() => (sentinelObserved = ReadFinal(Sentinel)).SequenceEqual(new[] { sentinelOwed }));
                Assert.Equal(new[] { sentinelOwed }, sentinelObserved);
                if (finalRace == 2) AdmitDuringNextRead();
                bool FinalCalleeMatches()
                {
                    observed = ReadFinal(() => Owed(coordinator, Workspace));
                    if (wrongPopulation == 1) observed = observed.Take(1).ToArray();
                    if (wrongPopulation == 2 && observed.Length > 0) observed[0] += " changed";
                    return observed.SequenceEqual(expected);
                }
                if (wrongPopulation == 0)
                {
                    await WaitUntilAsync(FinalCalleeMatches);
                    Assert.Equal(expected, observed);
                }
                else
                {
                    var bound = System.TimeSpan.FromMilliseconds(200);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var error = await Assert.ThrowsAsync<Xunit.Sdk.TrueException>(() => WaitUntilAsync(FinalCalleeMatches, bound));
                    Assert.Equal("Timed out waiting for the condition.", error.Message);
                    Assert.True(clock.Elapsed >= bound);
                }
                Assert.Equal(finalRace == 0 ? 0 : 1, finalAdmissions);
            }
        }
        finally { coordinator.BeforeCallerContextCommit = null; }
    }

    private sealed class HistoryGate : System.IDisposable
    {
        private int _remaining = 1;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly System.Threading.ManualResetEventSlim _release = new();
        public void HoldOnce()
        {
            if (System.Threading.Interlocked.Exchange(ref _remaining, 0) == 0) return;
            Entered.TrySetResult();
            Assert.True(_release.Wait(HangGuard.GateBound), "History gate was not released");
        }
        public void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }

    [Fact]
    public async Task OlderDiagnostic_CannotReplaceTheLatestVerifiedCaller()
    {
        var lib = Parse(Lib);
        var app = Parse(App);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        coordinator.Initialize([("lib.trulic", lib), ("app.trulic", app)]);
        await coordinator.OnDocumentChangedAsync("lib.trulic", lib);
        await coordinator.OnDocumentChangedAsync("app.trulic", app);
        await WaitUntilAsync(() => Owed(coordinator).Length == 2);
        AssertHighOwed(Owed(coordinator));
        using var gate = new HistoryGate();
        coordinator.BeforeCallerContextCommit = gate.HoldOnce;
        var older = Task.Run(() => Owed(coordinator));
        try
        {
            await gate.Entered.Task.WaitAsync(HangGuard.Bound);
            var fresh = App.Replace("Price", "Checkout", System.StringComparison.Ordinal);
            await coordinator.OnDocumentChangedAsync("app.trulic", Parse(fresh));
            await WaitUntilAsync(() => Owed(coordinator).Length == 2);
            AssertHighOwed(Owed(coordinator));
            await coordinator.OnDocumentChangedAsync("app.trulic", Parse(fresh.Replace("(-3) == 0", "(500) == 100", System.StringComparison.Ordinal)));
            await WaitUntilAsync(() => Owed(coordinator).Any(s => s.Contains("if (n < 0)", System.StringComparison.Ordinal)));
            gate.Release();
            await older.WaitAsync(HangGuard.Bound);
            AssertLowOwed(Owed(coordinator), "Gate.App.Checkout: Checkout \"price\" row at 10:5");
        }
        finally
        {
            gate.Release();
            await older.WaitAsync(HangGuard.Bound);
            coordinator.BeforeCallerContextCommit = null;
        }
    }

    [Fact]
    public async Task AnOpenCaller_Credits_AClosedOneKeepsItsReport_AndAStaleOneRunsAgain()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        var lib = Parse(Lib);
        var app = Parse(App);
        coordinator.Initialize([("lib.trulic", lib), ("app.trulic", app)]);
        await coordinator.OnDocumentChangedAsync("lib.trulic", lib);
        await coordinator.OnDocumentChangedAsync("app.trulic", app);

        // Open: Price's row takes `n < 0`.
        await WaitUntilAsync(() => Owed(coordinator).Length == 2);
        AssertHighOwed(Owed(coordinator));

        // Closed, with the workspace still holding the text Price's row ran.
        await coordinator.OnDocumentClosedAsync("app.trulic");
        System.Collections.Generic.IReadOnlyList<SourceModule> Workspace() => [lib, app];
        await WaitUntilAsync(() => Owed(coordinator, Workspace).Length == 2);
        AssertHighOwed(Owed(coordinator, Workspace));

        // The workspace's Price changed on disk since its report ran: its
        // rows run again over that text, and `(500) == 100` takes `n > 100`.
        var edited = Parse(App.Replace("(-3) == 0", "(500) == 100", System.StringComparison.Ordinal));
        System.Collections.Generic.IReadOnlyList<SourceModule> Edited() => [lib, edited];
        await WaitUntilAsync(() => Owed(coordinator, Edited).Length == 2);
        AssertLowOwed(Owed(coordinator, Edited), "Gate.App.Price: Price \"price\" row at 10:5");
    }

    /// <summary>
    /// An edit of the callee retires the closed caller's report, whose hash
    /// covers what Price calls (review N15): Price's rows run again over the
    /// workspace text, and Clamp is judged with them. The driver never ran a
    /// closed file's entries, so Clamp stayed unjudged for the rest of the
    /// session and its `n &gt; 100` was never named.
    /// </summary>
    [Fact]
    public async Task AnEditOfTheCallee_AfterTheCallerClosed_RunsTheCallersRowsAgain()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        var lib = Parse(Lib);
        var app = Parse(App);
        coordinator.Initialize([("lib.trulic", lib), ("app.trulic", app)]);
        await coordinator.OnDocumentChangedAsync("lib.trulic", lib);
        await coordinator.OnDocumentChangedAsync("app.trulic", app);
        await WaitUntilAsync(() => Owed(coordinator).Length == 2);
        await coordinator.OnDocumentClosedAsync("app.trulic");

        var originalText = Lib.ReplaceLineEndings("\n");
        var editedText = originalText.Replace("return n\n\n  verify \"clamp\"", "return n + 0\n\n  verify \"clamp\"", System.StringComparison.Ordinal);
        Assert.NotEqual(originalText, editedText);
        var edited = Parse(editedText);
        await coordinator.OnDocumentChangedAsync("lib.trulic", edited);
        System.Collections.Generic.IReadOnlyList<SourceModule> Workspace() => [edited, app];

        await WaitUntilAsync(() => Owed(coordinator, Workspace).Length == 2);
        AssertHighOwed(Owed(coordinator, Workspace));
    }

    [Fact]
    public async Task AnEditOfTheCallersRow_RefreshesTheCalleesFile()
    {
        var publisher = new RecordingPublisher();
        var refreshed = new ConcurrentQueue<string>();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null, onResultsChanged: refreshed.Enqueue);
        var lib = Parse(Lib);
        var app = Parse(App);
        coordinator.Initialize([("lib.trulic", lib), ("app.trulic", app)]);
        await coordinator.OnDocumentChangedAsync("lib.trulic", lib);
        await coordinator.OnDocumentChangedAsync("app.trulic", app);
        await WaitUntilAsync(() => Owed(coordinator).Length == 2);
        // The first runs refresh lib.trulic too: let each finish before the edit is watched.
        await SettledAsync(coordinator);

        // Price's row now takes `n > 100` instead of `n < 0`.
        refreshed.Clear();
        await coordinator.OnDocumentChangedAsync(
            "app.trulic", Parse(App.Replace("(-3) == 0", "(500) == 100", System.StringComparison.Ordinal)));

        await SettledAsync(coordinator);
        Assert.Contains("lib.trulic", refreshed);
        var owed = Owed(coordinator);
        var rows = AssertLowOwed(owed, "Gate.App.Price: Price \"price\" row at 10:5");
        Assert.Equal(owed, Owed(coordinator));
        var suggested = coordinator.ExtraDiagnosticsForFile("lib.trulic").Where(d => d.Code == "TRULIC3005").Select(d => (d.SuggestedRow!.Function, d.SuggestedRow.Row)).ToArray();
        Assert.Equal(new[] { ("Clamp", rows.Clamp), ("Other", rows.Other) }, suggested);
    }

    /// <summary>
    /// The rows each TRULIC3005 names are asked of Z3 once per text (review
    /// N4): every diagnostics publish judges the obligation again, and a
    /// publish over the same reports reads the rows it already has.
    /// </summary>
    [Fact]
    public async Task ThePublishesOverTheSameText_AskZ3ForTheRowsOnce()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        var lib = Parse(Lib);
        var app = Parse(App);
        coordinator.Initialize([("lib.trulic", lib), ("app.trulic", app)]);
        await coordinator.OnDocumentChangedAsync("lib.trulic", lib);
        await coordinator.OnDocumentChangedAsync("app.trulic", app);
        await WaitUntilAsync(() => Owed(coordinator).Length == 2);

        var solves = coordinator.SuggestionSolves;
        var owed = Owed(coordinator);
        AssertHighOwed(owed);
        Assert.Equal(owed, Owed(coordinator));
        Assert.Equal(solves, coordinator.SuggestionSolves);
    }

    // Door's rows run Ok through Lock's guard: `(Closed, 2)` takes `n > 1`,
    // which Ok's own row leaves. No row takes `n < -5`.
    private const string Guarded = """
        module Gate.Door

        pure Ok(n: Integer): Boolean
        {
          if (n > 1) {
            return true
          }
          if (n < -5) {
            return true
          }
          return false

          verify "ok" {
            (0) == false
          }
        }

        union Door {
          Closed
          Locked

          transitions {
            Lock(turns: Integer) {
              Closed => Locked when Ok(turns)
              Closed => unchanged
            }

            verify "locking" {
              Lock(Closed, 0) == Door.Closed
              Lock(Closed, 2) == Door.Locked
            }
          }
        }
        """;

    /// <summary>
    /// A transition's row credits the helper its guard calls in the editor,
    /// as <c>trulic compile</c> credits it
    /// (OutcomeObligationTests.ATransitionRowsGuardCall_CreditsTheHelper,
    /// Codex r4441000755): Ok owes only `n &lt; -5`. Dead-outcome reports, whose
    /// rows the editor's obligation reads, existed only for functions, so
    /// Door's rows reached no report, and Ok owed `n &gt; 1` too.
    /// </summary>
    [Fact]
    public async Task ATransitionsRow_CreditsTheHelperItsGuardCalls()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        var door = Parse(Guarded);
        coordinator.Initialize([("lib.trulic", door)]);
        await coordinator.OnDocumentChangedAsync("lib.trulic", door);

        await WaitUntilAsync(() => Owed(coordinator).Length > 0);
        AssertIntegerSuggestion(Assert.Single(Owed(coordinator)),
            "TRULIC3005 (8,15): Ok: then branch of `if (n < -5)` (line 8) is reached by no verify row. ",
            "n", n => n < -5);
        await coordinator.OnDocumentChangedAsync("lib.trulic", Parse(Guarded.Replace("Lock(Closed, 2)", "Lock(Closed, -6)", System.StringComparison.Ordinal)));
        await WaitUntilAsync(() => Owed(coordinator).Any(s => s.Contains("if (n > 1)", System.StringComparison.Ordinal)));
        AssertIntegerSuggestion(Assert.Single(Owed(coordinator)),
            "TRULIC3005 (5,14): Ok: then branch of `if (n > 1)` (line 5) is reached by no verify row. Previously reached through Gate.Door.Door: Door \"locking\" row at 30:7. ",
            "n", n => n > 1);
    }

    /// <summary>Waits until no run of <paramref name="coordinator"/> is left: a run can start another before it
    /// ends, so a snapshot of the work is awaited until one is already complete.</summary>
    private static async Task SettledAsync(LiveVerificationCoordinator coordinator)
    {
        Task idle;
        while (!(idle = coordinator.WorkIdle).IsCompleted)
            await idle.WaitAsync(HangGuard.Bound);
    }

    private static async Task WaitUntilAsync(System.Func<bool> condition, System.TimeSpan? bound = null)
    {
        var limit = bound ?? HangGuard.Bound;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var satisfied = condition();
        while (!satisfied && clock.Elapsed < limit)
        {
            await Task.Delay(20);
            satisfied = condition();
        }
        Assert.True(satisfied, "Timed out waiting for the condition.");
    }

    [Fact]
    public void AClaimTheLatestRunCreditsNothing_DropsItsEarlierCredit()
    {
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        var onCoverage = typeof(LiveVerificationCoordinator).GetMethod("OnCoverage",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var credits = (System.Collections.Generic.Dictionary<string, System.Collections.Generic.IReadOnlyList<Trulic.Verification.Coverage.OutcomeKey>>)
            typeof(LiveVerificationCoordinator).GetField("_claimOutcomes",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(coordinator)!;
        var outcome = Trulic.Verification.Coverage.OutcomeKey.At(new SourceLocation(5, 3), Trulic.Compiler.Lowering.BranchSiteKind.If, 1);
        Trulic.Verification.VerificationResult Claim(string name) =>
            new($"forall_F_{name}", "credit.trulic", 4, 3, Trulic.Verification.VerificationState.Verified, null, TargetFunction: "Test.F");
        var claims = new[] { "lost", "failed", "unanswered" };
        onCoverage.Invoke(coordinator, [new Trulic.Verification.DriverRun([], [.. claims.Select(Claim)])
        {
            ClaimOutcomes = claims.ToDictionary(name => $"Test.F::forall_F_{name}",
                _ => (System.Collections.Generic.IReadOnlyList<Trulic.Verification.Coverage.OutcomeKey>)[outcome], System.StringComparer.Ordinal),
        }]);
        Assert.Equal(3, credits.Count);

        onCoverage.Invoke(coordinator, [new Trulic.Verification.DriverRun([],
        [
            Claim("lost") with { Reason = Trulic.Verification.VerificationFailureReason.OperationalResourceFailure },
            Claim("failed") with { State = Trulic.Verification.VerificationState.Failed },
        ])]);

        Assert.Equal(new[] { "Test.F::forall_F_unanswered" }, credits.Keys.ToArray());
        Assert.Equal(new[] { outcome }, credits["Test.F::forall_F_unanswered"]);
    }

    private static SourceModule Parse(string source)
    {
        var (module, _) = SourceModule.TryParse(source);
        Assert.NotNull(module);
        return module;
    }
}
