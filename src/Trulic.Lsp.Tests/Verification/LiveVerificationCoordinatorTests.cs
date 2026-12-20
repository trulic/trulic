using System.Collections.Concurrent;
using System.Linq;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Verification;
using Trulic.Testing;
using Trulic.Verification;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

public class LiveVerificationCoordinatorTests
{
    private sealed class RecordingPublisher : ILiveDecorationPublisher
    {
        public ConcurrentQueue<LiveDecorationsParams> Notifications { get; } = new();
        public void Publish(LiveDecorationsParams payload) => Notifications.Enqueue(payload);
    }

    [Theory]
    [InlineData("none", 0)]
    [InlineData("edited", 1)]
    [InlineData("other", 0)]
    [InlineData("connected", 1)]
    [InlineData("closed", 0)]
    [InlineData("invalidated", 0)]
    public async Task OnDocumentChanged_PreEditCoverage_RequiresStoredReports(string reports, int expectedPasses)
    {
        const string source = """
            module Coord.Edited
            pure F(n: Integer): Integer
            {
              return n

              verify "identity" { (2) == 2 }
            }
            """;
        var original = Parse(source);
        var otherSource = reports == "connected"
            ? """
                module Coord.Other
                import Coord.Edited { F }
                pure G(n: Integer): Integer
                {
                  return F(n)

                  verify "identity" { (2) == 2 }
                }
                """
            : source.Replace("Coord.Edited", "Coord.Other", StringComparison.Ordinal);
        var other = Parse(otherSource);
        var publisher = new RecordingPublisher();
        var refreshed = new ConcurrentQueue<string>();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null,
            onResultsChanged: refreshed.Enqueue);
        coordinator.Initialize([("edited.trulic", original), ("other.trulic", other)]);
        if (reports != "none")
        {
            var edited = reports == "edited";
            await coordinator.OnDocumentChangedAsync(edited ? "edited.trulic" : "other.trulic", edited ? original : other);
            await coordinator.WorkIdle;
            Assert.Empty(coordinator.DeadOutcomeDiagnosticsForFile(edited ? "edited.trulic" : "other.trulic"));
            if (reports == "closed") await coordinator.OnDocumentClosedAsync("other.trulic");
            if (reports == "invalidated") await coordinator.InvalidateFileAsync("other.trulic");
        }
        var passes = 0;
        coordinator.BeforeOutcomeCoverage = closure =>
        {
            if (closure.Any(module => ReferenceEquals(module, original)))
                System.Threading.Interlocked.Increment(ref passes);
        };

        await coordinator.OnDocumentChangedAsync("edited.trulic", Parse(source + "\n// comment"));
        await coordinator.WorkIdle;

        Assert.Equal(expectedPasses, passes);
        var result = Assert.Single(coordinator.States.SnapshotForFile("edited.trulic"));
        Assert.Equal("F_identity", result.EntryName);
        Assert.Equal(VerificationState.Verified, result.State);
        var notification = publisher.Notifications.Last(n => n.Uri == "edited.trulic");
        Assert.Equal(LiveDecorationState.Verified, Assert.Single(notification.Decorations).State);
        Assert.Empty(coordinator.ExtraDiagnosticsForFile("edited.trulic"));
        Assert.Empty(coordinator.RunDiagnosticsForFile("edited.trulic"));
        Assert.Contains("edited.trulic", refreshed);
    }

    [Fact]
    public async Task OnDocumentChanged_CommentOnlyEdit_PreservesResultsDiagnosticsAndDecorations()
    {
        const string source = """
            module Coord.Comment
            pure F(n: Integer): Integer
            {
              return n

              verify "identity" { (2) == 2 }
            }
            """;
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        await coordinator.OnDocumentChangedAsync("comment.trulic", Parse(source));
        await coordinator.WorkIdle;
        var results = coordinator.States.SnapshotForFile("comment.trulic").ToArray();
        var diagnostics = coordinator.ExtraDiagnosticsForFile("comment.trulic").ToArray();
        var decorations = publisher.Notifications.Last().Decorations.ToArray();
        Assert.Equal(VerificationState.Verified, Assert.Single(results).State);

        await coordinator.OnDocumentChangedAsync("comment.trulic", Parse(source + "\n// comment"));
        await coordinator.WorkIdle;

        Assert.Equal(results, coordinator.States.SnapshotForFile("comment.trulic"));
        Assert.Equal(diagnostics, coordinator.ExtraDiagnosticsForFile("comment.trulic"));
        Assert.Equal(decorations, publisher.Notifications.Last().Decorations);
        Assert.Empty(coordinator.RunDiagnosticsForFile("comment.trulic"));
    }

    [Fact]
    public async Task OnDocumentChanged_BodyEdit_ScopesCoverageToEditedClosureNotWorkspace()
    {
        const string editedV1 = """
            module Coord.Edited
            pure F(n: Integer): Integer
            {
              return n * 2

              verify "basic" { (2) == 4 }
            }
            """;
        const string editedV2 = """
            module Coord.Edited
            pure F(n: Integer): Integer
            {
              return n * 2 + 0

              verify "basic" { (2) == 4 }
            }
            """;
        const string callerSource = """
            module Coord.Caller
            import Coord.Edited { F }
            pure Use(n: Integer): Integer
            {
              return F(n)

              verify "call" { (3) == 6 }
            }
            """;
        const string soloV1 = """
            module Coord.Solo
            pure S(n: Integer): Integer
            {
              return n * 2

              verify "solo" { (2) == 4 }
            }
            """;
        const string soloV2 = """
            module Coord.Solo
            pure S(n: Integer): Integer
            {
              return n * 2 + 0

              verify "solo" { (2) == 4 }
            }
            """;

        var edited1 = Parse(editedV1);
        var caller = Parse(callerSource);
        var solo1 = Parse(soloV1);
        var seed = new System.Collections.Generic.List<(string FilePath, SourceModule Module)>
        {
            ("edited.trulic", edited1),
            ("caller.trulic", caller),
            ("solo.trulic", solo1),
        };
        for (var i = 0; i < 4; i++)
        {
            seed.Add(($"unrelated-{i}.trulic", Parse($$"""
                module Coord.Unrelated{{i}}
                pure U{{i}}(n: Integer): Integer
                {
                  return n

                  verify "u" { (1) == 1 }
                }
                """)));
        }

        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        coordinator.Initialize(seed);
        foreach (var (path, module) in seed)
            await coordinator.OnDocumentChangedAsync(path, module);
        await coordinator.WorkIdle;

        // An edit captures coverage before it lands and again when its dead-outcome report lands. The edit's own
        // bookkeeping can overtake that second capture, which then runs once more, so three passes is the most.
        const int MaxPasses = 3;
        var observedClosures = new ConcurrentQueue<string[]>();
        coordinator.BeforeOutcomeCoverage = closure =>
            observedClosures.Enqueue([.. closure.Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal)]);

        // Editing the isolated module must inspect only Coord.Solo, never unrelated workspace modules.
        var solo2 = Parse(soloV2);
        await coordinator.OnDocumentChangedAsync("solo.trulic", solo2);
        await coordinator.WorkIdle;

        Assert.NotEmpty(observedClosures);
        Assert.All(observedClosures, names => Assert.Equal(new[] { "Coord.Solo" }, names));
        Assert.True(observedClosures.Count <= MaxPasses,
            $"Expected at most {MaxPasses} passes for Coord.Solo, got {observedClosures.Count}.");

        // Editing a module in a 2-module component must inspect only that 2-module component, once per pass.
        observedClosures.Clear();
        var edited2 = Parse(editedV2);
        await coordinator.OnDocumentChangedAsync("edited.trulic", edited2);
        await coordinator.WorkIdle;

        Assert.NotEmpty(observedClosures);
        Assert.All(observedClosures, names => Assert.Equal(new[] { "Coord.Caller", "Coord.Edited" }, names));
        Assert.True(observedClosures.Count <= MaxPasses,
            $"Expected at most {MaxPasses} passes for the 2-module component, got {observedClosures.Count}.");

        // ExtraDiagnosticsForFile also scopes to the file's connected component, even when given the full workspace.
        observedClosures.Clear();
        var workspace = seed.Select(s => s.Module).ToList();
        workspace[0] = edited2;
        workspace[2] = solo2;
        _ = coordinator.ExtraDiagnosticsForFile("solo.trulic", () => workspace);
        Assert.Equal(new[] { "Coord.Solo" }, Assert.Single(observedClosures));
    }

    [Fact]
    public async Task OnDocumentChanged_AddingAndRemovingImport_ReconcilesComponentScope()
    {
        const string libSource = """
            module Coord.TopoLib
            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "basic" { (2) == 4 }
            }
            """;
        const string clientDisconnected = """
            module Coord.TopoClient
            pure Use(n: Integer): Integer
            {
              return n + n

              verify "basic" { (2) == 4 }
            }
            """;
        const string clientConnected = """
            module Coord.TopoClient
            import Coord.TopoLib { Double }
            pure Use(n: Integer): Integer
            {
              return Double(n)

              verify "basic" { (2) == 4 }
            }
            """;
        const string unrelatedSource = """
            module Coord.TopoOther
            pure Other(n: Integer): Integer
            {
              return n

              verify "basic" { (1) == 1 }
            }
            """;

        var lib = Parse(libSource);
        var client0 = Parse(clientDisconnected);
        var unrelated = Parse(unrelatedSource);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        coordinator.Initialize([("lib.trulic", lib), ("client.trulic", client0), ("other.trulic", unrelated)]);
        await coordinator.OnDocumentChangedAsync("lib.trulic", lib);
        await coordinator.OnDocumentChangedAsync("client.trulic", client0);
        await coordinator.OnDocumentChangedAsync("other.trulic", unrelated);
        await coordinator.WorkIdle;

        var observed = new ConcurrentQueue<string[]>();
        coordinator.BeforeOutcomeCoverage = closure =>
            observed.Enqueue([.. closure.Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal)]);

        // Adding an import merges client and lib into one component, still excluding TopoOther.
        var client1 = Parse(clientConnected);
        await coordinator.OnDocumentChangedAsync("client.trulic", client1);
        await coordinator.WorkIdle;
        Assert.Contains(observed, names => names.SequenceEqual(new[] { "Coord.TopoClient", "Coord.TopoLib" }));
        Assert.DoesNotContain(observed, names => names.Contains("Coord.TopoOther", StringComparer.Ordinal));

        // Removing the import splits client back into its own 1-module component.
        observed.Clear();
        var client2 = Parse(clientDisconnected + "\n// split");
        await coordinator.OnDocumentChangedAsync("client.trulic", client2);
        await coordinator.WorkIdle;
        // Pre-edit pass sees the old 2-module component; post-edit dead-outcome pass sees only TopoClient.
        Assert.Contains(observed, names => names.SequenceEqual(new[] { "Coord.TopoClient" }));
        Assert.DoesNotContain(observed, names => names.Contains("Coord.TopoOther", StringComparer.Ordinal));

        // Subsequent body edit sees ONLY TopoClient.
        observed.Clear();
        await coordinator.OnDocumentChangedAsync("client.trulic", Parse(clientDisconnected.Replace("n + n", "n * 2", StringComparison.Ordinal)));
        await coordinator.WorkIdle;
        Assert.NotEmpty(observed);
        Assert.All(observed, names => Assert.Equal(new[] { "Coord.TopoClient" }, names));
    }

    // A capture of a component's coverage that a newer generation overtakes runs again: the change that overtook it
    // can belong to another component, which captures nothing for this one.
    [Fact]
    public async Task ACaptureThatANewerGenerationOvertakes_RunsAgain()
    {
        var client = Parse("""
            module Coord.Retry
            pure Use(n: Integer): Integer
            {
              return n * 2

              verify "basic" { (2) == 4 }
            }
            """);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        coordinator.Initialize([("client.trulic", client)]);
        await coordinator.OnDocumentChangedAsync("client.trulic", client);
        await coordinator.WorkIdle;

        const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var byFile = (System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, DeadOutcomeReport>>)
            typeof(LiveVerificationCoordinator).GetField("_deadOutcomesByFile", Private)!.GetValue(coordinator)!;
        System.Collections.Generic.List<DeadOutcomeReport> reports = [.. byFile["client.trulic"].Values];
        Assert.NotEmpty(reports);

        var captures = 0;
        var overtaken = false;
        coordinator.BeforeOutcomeCoverage = _ => captures++;
        coordinator.BeforeCallerContextCommit = () =>
        {
            if (overtaken) return;
            overtaken = true;
            typeof(LiveVerificationCoordinator).GetMethod("OnCoverage", Private)!
                .Invoke(coordinator, [new DriverRun([], [])]);
        };
        typeof(LiveVerificationCoordinator).GetMethod("OnDeadOutcomes", Private)!.Invoke(coordinator, [reports]);

        Assert.Equal((true, 2), (overtaken, captures));
    }

    // A newer batch of reports for the same component captures it, so the overtaken capture does not run a third time.
    [Fact]
    public async Task ACaptureThatANewerRequestForItsComponentOvertakes_DoesNotRunAgain()
    {
        var client = Parse("""
            module Coord.Retry
            pure Use(n: Integer): Integer
            {
              return n * 2

              verify "basic" { (2) == 4 }
            }
            """);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        coordinator.Initialize([("client.trulic", client)]);
        await coordinator.OnDocumentChangedAsync("client.trulic", client);
        await coordinator.WorkIdle;

        const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var byFile = (System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, DeadOutcomeReport>>)
            typeof(LiveVerificationCoordinator).GetField("_deadOutcomesByFile", Private)!.GetValue(coordinator)!;
        System.Collections.Generic.List<DeadOutcomeReport> reports = [.. byFile["client.trulic"].Values];
        Assert.NotEmpty(reports);

        var captures = 0;
        var overtaken = false;
        coordinator.BeforeOutcomeCoverage = _ => captures++;
        coordinator.BeforeCallerContextCommit = () =>
        {
            if (overtaken) return;
            overtaken = true;
            typeof(LiveVerificationCoordinator).GetMethod("OnDeadOutcomes", Private)!.Invoke(coordinator, [reports]);
        };
        typeof(LiveVerificationCoordinator).GetMethod("OnDeadOutcomes", Private)!.Invoke(coordinator, [reports]);

        Assert.Equal((true, 2), (overtaken, captures));
    }

    // Reports for files in two components capture each component, not their union. One batch can reach two components,
    // for example when an earlier report credits a function of another component.
    [Fact]
    public async Task ReportsForTwoComponents_CaptureEachComponent()
    {
        var lib = Parse("""
            module Coord.SplitLib
            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "basic" { (2) == 4 }
            }
            """);
        var client = Parse("""
            module Coord.SplitClient
            pure Use(n: Integer): Integer
            {
              return n + n

              verify "basic" { (2) == 4 }
            }
            """);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        coordinator.Initialize([("lib.trulic", lib), ("client.trulic", client)]);
        await coordinator.OnDocumentChangedAsync("lib.trulic", lib);
        await coordinator.OnDocumentChangedAsync("client.trulic", client);
        await coordinator.WorkIdle;

        const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var byFile = (System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, DeadOutcomeReport>>)
            typeof(LiveVerificationCoordinator).GetField("_deadOutcomesByFile", Private)!.GetValue(coordinator)!;
        System.Collections.Generic.List<DeadOutcomeReport> reports =
            [.. byFile["client.trulic"].Values, .. byFile["lib.trulic"].Values];

        var observed = new ConcurrentQueue<string>();
        coordinator.BeforeOutcomeCoverage = closure =>
            observed.Enqueue(string.Join(",", closure.Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal)));
        typeof(LiveVerificationCoordinator).GetMethod("OnDeadOutcomes", Private)!.Invoke(coordinator, [reports]);

        Assert.Equal(["Coord.SplitClient", "Coord.SplitLib"], observed.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void CallerContext_ComponentScopedUpdate_PreservesPrefixCollidingOtherModuleAndPrunesDeletedModule()
    {
        var modA = Parse("""
            module Prefix
            pure Alpha(n: Integer): Integer
            {
              return n

              verify "a" { (1) == 1 }
            }
            """);
        var modAB = Parse("""
            module Prefix.Sub
            pure Beta(n: Integer): Integer
            {
              if (n > 0) { return 1 } return 0

              verify "b" { (1) == 1 }
            }
            """);
        var callerAB = Parse("""
            module Prefix.SubCaller
            import Prefix.Sub { Beta }
            pure UseBeta(n: Integer): Integer
            {
              return Beta(n)

              verify "use" { (2) == 1 }
            }
            """);

        var context = new CallerContext();
        var key = new Trulic.Verification.Coverage.OutcomeKey(4, 2, Trulic.Compiler.Lowering.BranchSiteKind.If, 1);
        var callerRow = new VerificationResult(
            "UseBeta_use", "subcaller.trulic", 4, 3, VerificationState.Verified, null, TargetFunction: "Prefix.SubCaller.UseBeta");
        var betaCoverage = new Trulic.Verification.Coverage.FunctionCoverage(
            "Prefix.Sub.Beta", "Prefix.Sub", "sub.trulic",
            [new Trulic.Verification.Coverage.LineCoverage(4, 1, 1, 2)
            {
                Outcomes = [new Trulic.Verification.Coverage.OutcomeCoverage(key, Trulic.Verification.Coverage.CoverageEvidence.ByExample)
                {
                    ThroughCallers = [callerRow],
                }],
            }]);

        // Seed caller history for Prefix.Sub.Beta.
        context.Update([modAB.Module, callerAB.Module], [betaCoverage], completePopulation: false);
        Assert.Contains("Prefix.SubCaller.UseBeta", context.Sentence("Prefix.Sub.Beta", key), StringComparison.Ordinal);

        // Component-scoped update for `Prefix` (a prefix of `Prefix.Sub`) with `Prefix.Sub` still in workspace keeps Prefix.Sub.Beta.
        var hashesA = IncrementalDriver.DeadOutcomeHashes([modA.Module]);
        var hostsA = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
        context.Update([modA.Module], [], completePopulation: true, hashesA, hostsA,
            new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal) { "Prefix", "Prefix.Sub", "Prefix.SubCaller" });
        Assert.Contains("Prefix.SubCaller.UseBeta", context.Sentence("Prefix.Sub.Beta", key), StringComparison.Ordinal);

        // Once `Prefix.Sub` leaves the workspace, the component-scoped complete-population update prunes its stale entry.
        context.Update([modA.Module], [], completePopulation: true, hashesA, hostsA,
            new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal) { "Prefix" });
        Assert.Equal("", context.Sentence("Prefix.Sub.Beta", key));
    }

    [Fact]
    public async Task OnDocumentChangedAsync_PublishesNotification_ForChangedFile()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        var module = Parse("""
            module Coord.Basic

            pure F(n: Integer): Integer
            {
              return n * 2

              verify "F basic" {
                (2) == 4
              }
            }
            """);

        await coordinator.OnDocumentChangedAsync("coord.trulic", module);

        var notification = Assert.Single(publisher.Notifications);
        Assert.Equal("coord.trulic", notification.Uri);
        Assert.NotEmpty(notification.Decorations);
    }

    [Fact]
    public async Task OnDocumentChangedAsync_StoresVerificationResults_InStateStore()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        var module = Parse("""
            module Coord.Store

            pure F(n: Integer): Integer
            {
              return n * 2

              verify "F basic" {
                (2) == 4
              }
            }
            """);

        await coordinator.OnDocumentChangedAsync("store.trulic", module);

        Assert.True(coordinator.States.Count > 0);
        var verifyName = coordinator.States.Snapshot()
            .Single(r => r.EntryName.StartsWith("F_", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, verifyName.State);
    }


    /// <summary>
    /// The stored traces and the AST they were computed from must travel
    /// together. `Handle(DidChangeTextDocumentParams)` updates the workspace and
    /// PUBLISHES before it calls `OnDocumentChangedAsync`, so between an edit
    /// and the verification completing the workspace holds the NEW module while
    /// `SnapshotForFile` still returns the OLD run's traces. Resolving the
    /// requirement against the new arms and comparing it to the old traces
    /// invents a TRULIC3005 the CLI does not report — or, on the reverse edit,
    /// hides a real one.
    /// <para>
    /// Observed directly rather than by racing the handler: the coordinator is
    /// given V1 and verified, then asked for diagnostics with a closure that
    /// carries V2 under the same module name. That is exactly the state the
    /// publish path is in mid-edit, made deterministic.
    /// </para>
    /// </summary>
    [Fact]
    public async Task ExtraDiagnosticsForFile_UsesTheModuleItsTracesCameFrom_NotTheClosuresCopy()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        // V1: two arms, two rows, each arm taken — no untaken outcome.
        var v1 = Parse("""
            module Coord.Pairing

            pure Pick(n: Boolean): Integer
            {
              return match n {
                true => 1
                false => 2
              }

              verify "true" {
                (true) == 1
              }
              verify "false" {
                (false) == 2
              }
            }
            """);

        await coordinator.OnDocumentChangedAsync("pairing.trulic", v1);

        // V2: the same module and function after an edit that raises the
        // requirement well above the two traces V1 recorded.
        var v2 = Parse("""
            module Coord.Pairing

            pure Pick(n: Integer, p: Boolean): Integer
            {
              return match n {
                1 => 1
                2 => 2
                _ when p => 3
                _ when p => 4
                _ when p => 5
                _ when p => 6
                _ when p => 7
                _ when p => 8
                _ => 9
              }

              verify "true" {
                (1, false) == 1
              }
              verify "false" {
                (2, false) == 2
              }
            }
            """);

        var diagnostics = coordinator.ExtraDiagnosticsForFile(
            "pairing.trulic", () => new List<SourceModule> { v2 });

        Assert.Empty(diagnostics.Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column})"));
    }

    [Fact]
    public async Task OnDocumentChangedAsync_PublishesFailedDecoration_OnBrokenVerify()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        var failing = Parse("""
            module Coord.Fail

            pure F(n: Integer): Integer
            {
              return n + 100

              verify "F basic" {
                (2) == 4
              }
            }
            """);

        await coordinator.OnDocumentChangedAsync("fail.trulic", failing);

        var notification = publisher.Notifications.Last();
        Assert.Contains(notification.Decorations, d => d.State == LiveDecorationState.Failed);
    }

    [Fact]
    public async Task Initialize_SeedsWorkspace_BeforeFirstEdit()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        var module = Parse("""
            module Coord.Seed

            pure F(n: Integer): Integer
            {
              return n

              verify "F basic" {
                (1) == 2
              }
            }
            """);

        coordinator.Initialize(new[] { ("seed.trulic", module) });
        await coordinator.OnDocumentChangedAsync("seed.trulic", module);

        var notification = Assert.Single(publisher.Notifications);
        Assert.Equal("seed.trulic", notification.Uri);
    }

    [Fact]
    public async Task OnDocumentChangedAsync_InvokesResultsChanged_SoDiagnosticsRefresh()
    {
        // The diagnostics refresh hook must fire for the edited file —
        // this is the trigger that pushes verification failures into the
        // Problems panel (it was missing, so failed verifies never reached
        // textDocument/publishDiagnostics).
        var publisher = new RecordingPublisher();
        var changed = new ConcurrentQueue<string>();
        using var coordinator = new LiveVerificationCoordinator(
            publisher, onResultsChanged: changed.Enqueue, configuredSeverities: null);
        var module = Parse("""
            module Coord.Diag

            pure F(n: Integer): Integer
            {
              return n + 100

              verify "F basic" {
                (2) == 4
              }
            }
            """);

        await coordinator.OnDocumentChangedAsync("diag.trulic", module);

        Assert.Contains("diag.trulic", changed);
    }

    [Fact]
    public async Task OnDocumentChangedAsync_AfterObligationRemoved_DropsStaleResultAndDecoration()
    {
        // Deleting a verify block must stop its last result republishing —
        // the coordinator reconciles per-file state against the obligations
        // that still exist after the edit.
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        var withVerify = Parse("""
            module Coord.Del

            pure F(n: Integer): Integer
            {
              return n + 100

              verify "F basic" {
                (2) == 4
              }
            }
            """);
        await coordinator.OnDocumentChangedAsync("del.trulic", withVerify);
        Assert.NotEmpty(coordinator.States.SnapshotForFile("del.trulic"));

        var withoutVerify = Parse("""
            module Coord.Del

            pure F(n: Integer): Integer
            {
              return n + 100
            }
            """);
        await coordinator.OnDocumentChangedAsync("del.trulic", withoutVerify);

        Assert.Empty(coordinator.States.SnapshotForFile("del.trulic"));
        var last = publisher.Notifications.Last();
        Assert.Empty(last.Decorations);
    }

    [Fact]
    public async Task OnDocumentClosed_DropsModule_SoLaterEditsIgnoreIt()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        var module = Parse("""
            module Coord.Close

            pure F(n: Integer): Integer
            {
              return n

              verify "F basic" {
                (1) == 1
              }
            }
            """);

        coordinator.Initialize(new[] { ("close.trulic", module) });
        await coordinator.OnDocumentClosedAsync("close.trulic");

        var other = Parse("""
            module Coord.Other

            pure G(n: Integer): Integer
            {
              return n

              verify "G basic" {
                (1) == 1
              }
            }
            """);
        // Editing a different file must publish only for that file; the
        // closed module must be gone from the mirror, so nothing is published
        // for it.
        await coordinator.OnDocumentChangedAsync("other.trulic", other);

        Assert.Contains(publisher.Notifications, n => n.Uri == "other.trulic");
        Assert.DoesNotContain(publisher.Notifications, n => n.Uri == "close.trulic");
    }

    [Fact]
    public async Task InvalidateFile_ClearsStaleResultsAndPublishesEmpty()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        var module = Parse("""
            module Coord.Invalid

            pure F(n: Integer): Integer
            {
              return n + 100

              verify "F basic" {
                (2) == 4
              }
            }
            """);
        await coordinator.OnDocumentChangedAsync("inv.trulic", module);
        Assert.NotEmpty(coordinator.States.SnapshotForFile("inv.trulic"));

        await coordinator.InvalidateFileAsync("inv.trulic");

        Assert.Empty(coordinator.States.SnapshotForFile("inv.trulic"));
        Assert.Empty(publisher.Notifications.Last().Decorations);
    }

    [Fact]
    public async Task InvalidateFile_DropsModuleFromMirror_SoLaterEditsIgnoreIt()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        var module = Parse("""
            module Coord.Invalidated

            pure F(n: Integer): Integer
            {
              return n

              verify "F basic" {
                (1) == 1
              }
            }
            """);
        await coordinator.OnDocumentChangedAsync("inv.trulic", module);

        // The file no longer parses: the last-valid module must leave the
        // workspace mirror, not just the result/decoration cache.
        await coordinator.InvalidateFileAsync("inv.trulic");
        publisher.Notifications.Clear();

        // Editing a different file must publish only for that file; the
        // invalidated module must be gone from the mirror, so nothing is
        // published or discharged for it.
        var other = Parse("""
            module Coord.Other

            pure G(n: Integer): Integer
            {
              return n

              verify "G basic" {
                (1) == 1
              }
            }
            """);
        await coordinator.OnDocumentChangedAsync("other.trulic", other);

        Assert.Contains(publisher.Notifications, n => n.Uri == "other.trulic");
        Assert.DoesNotContain(publisher.Notifications, n => n.Uri == "inv.trulic");
        Assert.Empty(coordinator.States.SnapshotForFile("inv.trulic"));
    }

    [Fact]
    public async Task OnDocumentChanged_LocationOnlyEdit_RepositionsStoredResult()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        const string body = """
            pure F(n: Integer): Integer
            {
              return n

              verify "F basic" {
                (1) == 1
              }
            }
            """;
        var v1 = Parse("module Coord.Reposition\n\n" + body);
        await coordinator.OnDocumentChangedAsync("repo.trulic", v1);

        var before = Assert.Single(coordinator.States.SnapshotForFile("repo.trulic"));
        var beforeDecoration = Assert.Single(publisher.Notifications.Last().Decorations);

        // Prepend a comment line: identical Logic Hash (no re-dispatch), but the
        // verify shifts down one line. The stored result — which diagnostics are
        // projected from — must move with the decoration, not stay at the old line.
        var v2 = Parse("// a leading comment\nmodule Coord.Reposition\n\n" + body);
        await coordinator.OnDocumentChangedAsync("repo.trulic", v2);

        var after = Assert.Single(coordinator.States.SnapshotForFile("repo.trulic"));
        Assert.Equal(before.EntryName, after.EntryName);
        Assert.Equal(before.Line + 1, after.Line);
        Assert.Equal(beforeDecoration with { Line = beforeDecoration.Line + 1 },
            Assert.Single(publisher.Notifications.Last().Decorations));
    }

    [Fact]
    public async Task OnDocumentClosed_AfterDecorationsPublished_PublishesEmptySet()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        var module = Parse("""
            module Coord.CloseEmpty

            pure F(n: Integer): Integer
            {
              return n

              verify "F basic" {
                (1) == 1
              }
            }
            """);
        await coordinator.OnDocumentChangedAsync("ce.trulic", module);
        Assert.NotEmpty(publisher.Notifications.Last().Decorations);

        await coordinator.OnDocumentClosedAsync("ce.trulic");

        // The last notification for the file must be an empty set, so the
        // client drops the gutter/inline dots instead of keeping the prior
        // session's rows and reapplying them on reopen.
        var last = publisher.Notifications.Last(n => n.Uri == "ce.trulic");
        Assert.Empty(last.Decorations);
    }

    [Fact]
    public async Task RunDiagnosticsForFile_AfterCleanRun_IsEmpty()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        var module = Parse("""
            module Coord.RunDiag

            pure F(n: Integer): Integer
            {
              return n

              verify "F basic" {
                (1) == 1
              }
            }
            """);
        await coordinator.OnDocumentChangedAsync("rd.trulic", module);

        // A clean discharge produces no tool-internal (TRULIC0001/8xxx)
        // diagnostics, so nothing is retained for the Problems-panel merge.
        Assert.Empty(coordinator.RunDiagnosticsForFile("rd.trulic"));
    }

    [Fact]
    public async Task ExtraDiagnosticsForFile_WhenTheClosureIsIncompleteTwoLevelsDown_Declines()
    {
        // The closure predicate has to be TRANSITIVE. Here
        // the edited file's direct import IS open, so a one-level predicate
        // says "resolvable" — but that import is itself missing one, so the
        // rewrite stops mid-chain and the requirement is again computed over
        // arms codegen drops. The guard must decline for the whole chain, not
        // just the first link.
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        // Coord.Mid imports Coord.Deep, which is never opened.
        await coordinator.OnDocumentChangedAsync("mid.trulic", Parse(
            "module Coord.Mid\n\nimport Coord.Deep { Bit }\n\ntype Flag: Bit\n"));
        await coordinator.OnDocumentChangedAsync("app.trulic", Parse(
            "module Coord.App\n\nimport Coord.Mid { Flag }\n\n"
            + "pure Pick(n: Flag, p: Boolean): Integer\n"
            + "{\n"
            + "  return match n {\n"
            + "    true => 1\n"
            + "    false => 2\n"
            + "    _ when p => 3\n"
            + "    _ when p => 4\n"
            + "    _ when p => 5\n"
            + "    _ when p => 6\n"
            + "    _ when p => 7\n"
            + "    _ when p => 8\n"
            + "    _ when p => 9\n"
            + "  };\n"
            + "\n"
            + "  verify \"rows\" {\n"
            + "    (true, false) == 1\n"
            + "    (false, false) == 2\n"
            + "  }\n"
            + "}\n"));

        // SCOPE: this asserts the coordinator's end of the contract. A closure
        // that does not resolve runs no row, so no dead-outcome report for
        // Pick is current and the obligation is never judged (#302): the
        // diagnostic is absent because nothing ran, not because a predicate
        // declined. Analysis over the same partial set says TRULIC3001 only,
        // never an outcome count.
        Assert.DoesNotContain(
            coordinator.ExtraDiagnosticsForFile("app.trulic"),
            d => d.Code == "TRULIC3005");
    }

    [Fact]
    public async Task ExtraDiagnosticsForFile_ImportedBooleanAlias_AgreesWithTheCli()
    {
        // The editor and the CLI must agree about a given file. This module's
        // match subject is an IMPORTED alias over Boolean, so `true`/`false`
        // close it and the emitter drops the guarded arms after them — the CLI
        // verifies it clean on four rows. Handing the trace checker THIS
        // DOCUMENT ALONE cannot resolve the import, so the requirement counts
        // every arm and the editor shows an unsatisfiable TRULIC3005 no extra
        // row could clear.
        //
        // NOTE: this assertion alone cannot separate "resolved" from
        // "declined" — the StillReportsARealShortfall test below is the half
        // that fails when the closure does not reach the checker.
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        await coordinator.OnDocumentChangedAsync("lib.trulic", Parse(
            "module Coord.Lib\n\ntype Flag: Boolean\n"));
        await coordinator.OnDocumentChangedAsync("app.trulic", Parse(
            "module Coord.App\n\nimport Coord.Lib { Flag }\n\n"
            + "pure Pick(n: Flag, p: Boolean): Integer\n"
            + "{\n"
            + "  return match n {\n"
            + "    true => 1\n"
            + "    false => 2\n"
            + "    _ when p => 3\n"
            + "    _ when p => 4\n"
            + "    _ when p => 5\n"
            + "    _ when p => 6\n"
            + "    _ when p => 7\n"
            + "    _ when p => 8\n"
            + "    _ when p => 9\n"
            + "  };\n"
            + "\n"
            + "  verify \"rows\" {\n"
            + "    (true, false) == 1\n"
            + "    (false, false) == 2\n"
            + "    (true, true) == 1\n"
            + "    (false, true) == 2\n"
            + "  }\n"
            + "}\n"));

        Assert.DoesNotContain(
            coordinator.ExtraDiagnosticsForFile("app.trulic"),
            d => d.Code == "TRULIC3005");
    }

    [Fact]
    public async Task ExtraDiagnosticsForFile_ImportedBooleanAlias_StillReportsARealShortfall()
    {
        // The discriminating half. "No TRULIC3005" is satisfied by the checker
        // DECLINING just as well as by it resolving, so the test above cannot
        // tell those apart on its own. This one can: the subject is the same
        // imported Boolean alias, but the two rows genuinely share a trace, so
        // a checker that resolved the import MUST report the shortfall. One
        // handed a single document declines, reports nothing, and this goes red.
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        await coordinator.OnDocumentChangedAsync("lib.trulic", Parse(
            "module Coord.Lib\n\ntype Flag: Boolean\n"));
        await coordinator.OnDocumentChangedAsync("app.trulic", Parse(
            "module Coord.App\n\nimport Coord.Lib { Flag }\n\n"
            + "pure Classify(n: Flag, k: Integer): Integer\n"
            + "{\n"
            + "  if (k > 100) { return 4; }\n"
            + "  if (k > 50)  { return 3; }\n"
            + "  if (k > 25)  { return 2; }\n"
            + "  return match n {\n"
            + "    true => 1\n"
            + "    false => 0\n"
            + "  };\n"
            + "\n"
            + "  verify \"row 1\" {\n    (true, 10) == 1\n  }\n"
            + "  verify \"row 2\" {\n    (true, 10) == 1\n  }\n"
            + "}\n"));

        await WaitUntilAsync(() => coordinator.ExtraDiagnosticsForFile("app.trulic").Any(d => d.Code == "TRULIC3005"));
    }

    /// <summary>
    /// The outcome obligation is judged once the function's dead-outcome entry
    /// has answered on the proof lane (it runs the rows against the text it
    /// names), so a test waits for it.
    /// </summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && clock.Elapsed < HangGuard.Bound)
            await Task.Delay(20);
        Assert.True(condition(), "Timed out waiting for the outcome obligation.");
    }

    [Fact]
    public async Task ExtraDiagnosticsForFile_BuildsTheClosure_OnlyWhenItWillBeUsed()
    {
        // This runs on every diagnostics publish, and the server's closure
        // factory materialises the whole workspace's parsed modules. Both early
        // returns below are the common case, so an eagerly-built list is a
        // whole-project allocation spent to discover it was not needed —
        // followed, when it IS needed, by a whole-project rewrite. Counting the
        // factory is what makes "not needed" observable; an eager caller cannot
        // pass this whatever the timings say.
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        var calls = 0;
        IReadOnlyList<SourceModule> Closure()
        {
            calls++;
            return Array.Empty<SourceModule>();
        }

        // Untracked file: no closure needed.
        Assert.Empty(coordinator.ExtraDiagnosticsForFile("never-seen.trulic", Closure));
        Assert.Equal(0, calls);

        // Tracked, but the module carries no verify blocks, so the store holds
        // no results for it: still no closure needed.
        await coordinator.OnDocumentChangedAsync("quiet.trulic", Parse(
            "module Coord.Quiet\n\npure Twice(n: Integer): Integer\n{\n  return n * 2\n}\n"));
        Assert.Empty(coordinator.ExtraDiagnosticsForFile("quiet.trulic", Closure));
        Assert.Equal(0, calls);

        // Results present: built, and built exactly once.
        await coordinator.OnDocumentChangedAsync("busy.trulic", Parse(
            "module Coord.Busy\n\npure Half(n: Integer): Integer\n"
            + "{\n  return n / 2;\n\n"
            + "  verify \"row\" {\n    (10) == 5\n  }\n}\n"));
        coordinator.ExtraDiagnosticsForFile("busy.trulic", Closure);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExtraDiagnosticsForFile_WhenVerifyRowsLeaveOutcomesUntaken_ReturnsATrulic3005ForEach()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        // Two passing verify rows that take the same path leave four outcomes
        // untaken: each is a TRULIC3005 that names the row that takes it. The
        // coordinator recomputes this from stored results + the module AST.
        var module = Parse("""
            module Coord.Trace

            pure Classify(n: Integer): Integer
            {
              if (n > 100) { return 4 }
              if (n > 50)  { return 3 }
              if (n > 25)  { return 2 }
              if (n > 0)   { return 1 }
              return 0

              verify "row 1" {
                (10) == 1
              }
              verify "row 2" {
                (10) == 1
              }
            }
            """);
        await coordinator.OnDocumentChangedAsync("trace.trulic", module);

        await WaitUntilAsync(() => coordinator.ExtraDiagnosticsForFile("trace.trulic").Count(d => d.Code == "TRULIC3005") == 4);
        var actualDiagnostics = coordinator.ExtraDiagnosticsForFile("trace.trulic")
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}): {d.Message}")
            .ToArray();
        Assert.Equal(4, actualDiagnostics.Length);
        static void AssertClassifyOutcome(string actual, string prefix, Func<long, bool> domain)
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                actual,
                $"^{System.Text.RegularExpressions.Regex.Escape(prefix)}"
                + @"The inputs \(n = (-?\d+)\) reach it: `trulic compile fix` adds the row `\(\1\) == ___`, and the expected value is yours to state$");
            Assert.True(match.Success, $"Unexpected diagnostic:\n{actual}");
            Assert.True(domain(long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)), $"Out-of-domain witness:\n{actual}");
        }
        AssertClassifyOutcome(actualDiagnostics[0], "TRULIC3005 (5,16): Classify: then branch of `if (n > 100)` (line 5) is reached by no verify row. ", n => n > 100);
        AssertClassifyOutcome(actualDiagnostics[1], "TRULIC3005 (6,16): Classify: then branch of `if (n > 50)` (line 6) is reached by no verify row. ", n => n > 50 && n <= 100);
        AssertClassifyOutcome(actualDiagnostics[2], "TRULIC3005 (7,16): Classify: then branch of `if (n > 25)` (line 7) is reached by no verify row. ", n => n > 25 && n <= 50);
        AssertClassifyOutcome(actualDiagnostics[3], "TRULIC3005 (8,3): Classify: the false side of `if (n > 0)` (line 8) is reached by no verify row. ", n => n <= 0);
        // A file with no module mirrored returns nothing.
        Assert.Empty(coordinator.ExtraDiagnosticsForFile("unknown.trulic"));
    }

    [Fact]
    public async Task DisjointModules_AreBothVerified_ThroughSeparateShards()
    {
        // Two modules with no import relationship land in separate driver-pool
        // shards. Both must still verify and publish — proving the multi-driver
        // split is behaviour-preserving across components.
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        var a = Parse("""
            module Multi.A

            pure F(n: Integer): Integer
            {
              return n

              verify "F basic" { (1) == 1 }
            }
            """);
        var b = Parse("""
            module Multi.B

            pure G(n: Integer): Integer
            {
              return n

              verify "G basic" { (1) == 1 }
            }
            """);

        coordinator.Initialize(new[] { ("a.trulic", a), ("b.trulic", b) });
        await coordinator.OnDocumentChangedAsync("a.trulic", a);
        await coordinator.OnDocumentChangedAsync("b.trulic", b);

        Assert.Contains(coordinator.States.SnapshotForFile("a.trulic"),
            r => r.State == VerificationState.Verified);
        Assert.Contains(coordinator.States.SnapshotForFile("b.trulic"),
            r => r.State == VerificationState.Verified);
    }

    [Fact]
    public async Task ImportedModulePair_VerifiesTogether_InOneShard()
    {
        // App imports Lib; they share a shard (one driver compiles both, as
        // required for cross-module import soundness). Both verify.
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        var lib = Parse("""
            module Lib

            pure Helper(n: Integer): Integer
            {
              return n

              verify "helper" { (2) == 2 }
            }
            """);
        var app = Parse("""
            module App

            import Lib

            pure F(n: Integer): Integer
            {
              return n

              verify "f" { (3) == 3 }
            }
            """);

        coordinator.Initialize(new[] { ("lib.trulic", lib), ("app.trulic", app) });
        await coordinator.OnDocumentChangedAsync("app.trulic", app);

        Assert.Contains(coordinator.States.SnapshotForFile("app.trulic"),
            r => r.State == VerificationState.Verified);
        Assert.Contains(coordinator.States.SnapshotForFile("lib.trulic"),
            r => r.State == VerificationState.Verified);
    }

    [Fact]
    public async Task AddingAnImport_MergesShards_AndStillVerifies()
    {
        // App and Lib start disjoint (two shards). An edit adds `import Lib` to
        // App, merging their import closures into one component — the pool must
        // rebuild the merged shard and App must still verify against Lib.
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        var lib = Parse("""
            module Lib

            pure Helper(n: Integer): Integer
            {
              return n

              verify "helper" { (2) == 2 }
            }
            """);
        var appV1 = Parse("""
            module App

            pure F(n: Integer): Integer
            {
              return n

              verify "f" { (3) == 3 }
            }
            """);
        coordinator.Initialize(new[] { ("lib.trulic", lib), ("app.trulic", appV1) });
        await coordinator.OnDocumentChangedAsync("app.trulic", appV1);

        // Edit App to import Lib — topology change that merges the two shards.
        var appV2 = Parse("""
            module App

            import Lib

            pure F(n: Integer): Integer
            {
              return n

              verify "f" { (3) == 3 }
            }
            """);
        await coordinator.OnDocumentChangedAsync("app.trulic", appV2);

        Assert.Contains(coordinator.States.SnapshotForFile("app.trulic"),
            r => r.State == VerificationState.Verified);

        // And editing Lib now re-verifies through the merged shard.
        await coordinator.OnDocumentChangedAsync("lib.trulic", lib);
        Assert.Contains(coordinator.States.SnapshotForFile("lib.trulic"),
            r => r.State == VerificationState.Verified);
    }

    [Fact]
    public async Task ClosingOneOfTwoModules_LeavesTheOtherVerifiable()
    {
        // Two disjoint shards; closing one must not disturb the other.
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);

        var a = Parse("""
            module Close.A

            pure F(n: Integer): Integer
            {
              return n

              verify "f" { (1) == 1 }
            }
            """);
        var b = Parse("""
            module Close.B

            pure G(n: Integer): Integer
            {
              return n

              verify "g" { (1) == 1 }
            }
            """);
        coordinator.Initialize(new[] { ("a.trulic", a), ("b.trulic", b) });
        await coordinator.OnDocumentChangedAsync("a.trulic", a);
        await coordinator.OnDocumentChangedAsync("b.trulic", b);

        await coordinator.OnDocumentClosedAsync("a.trulic");

        // B's shard survives and re-verifies after A is gone.
        await coordinator.OnDocumentChangedAsync("b.trulic", b);
        Assert.Contains(coordinator.States.SnapshotForFile("b.trulic"),
            r => r.State == VerificationState.Verified);
    }

    [Fact]
    public void LiveDecorationsMethod_NameMatchesProtocolContract()
    {
        Assert.Equal("trulic/liveDecorations", LiveDecorationsMethod.Name);
    }

    [Fact]
    public async Task OnDocumentChanged_MultiArrowInvariant_ReconcilesWithoutThrowing()
    {
        // #311 P1 regression: an invariant transition entry with two arrows +
        // a check enumerates two module VCs. Before the arrow discriminator they
        // shared an EntryName, and RepositionDecorationsLocked's
        // ToDictionary(e => e.Name) threw the moment this file was reconciled.
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: null);
        var module = Parse("""
            module Coord.MultiArrow

            union S { Pending, Active, Closed }

            shape Account {
              Balance: Integer
              Status: S

              transitions on Status {
                Reopen {
                  Closed => Active
                  Pending => Active
                }
              }

              check Balance >= 0 rejects Bad("neg")
            }
            """);

        // First edit reconciles (would throw pre-fix); the second exercises the
        // reposition path against existing decorations.
        await coordinator.OnDocumentChangedAsync("ma.trulic", module);
        await coordinator.OnDocumentChangedAsync("ma.trulic", module);

        var invNames = coordinator.States.Snapshot()
            .Where(r => r.Claim == ModuleVcClaim.InvariantPreservation)
            .Select(r => r.EntryName)
            .ToList();
        Assert.Equal(2, invNames.Count);
        Assert.Equal(2, invNames.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>
    /// The editor runs rows, so it raises the landing soundness alarm
    /// (TRULIC3021, #751) as `trulic compile` does: a row threw at a landing
    /// the gate proved. Before the gate answers for that landing, the same
    /// throw raises nothing, because the landing may yet be unproven.
    /// </summary>
    [Fact]
    public void ExtraDiagnosticsForFile_RaisesTheLandingAlarm_WhenAProvenLandingThrew()
    {
        const string file = "alarm.trulic";
        var module = Parse("""
            module Alarm.Live

            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            pure Make(i: Integer): Integer
            {
              if (i >= 0) {
                let w: WireId = i
                return w.Value
              }
              return 0

              verify "rows" { (1) == 1 }
            }
            """);
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        coordinator.Initialize([(file, module)]);
        coordinator.States.Update(new VerificationResult(
            EntryName: "Make_rows", SourceFile: file, Line: 7, Column: 19,
            State: VerificationState.Unverified,
            Message: "Value '-1' is not a valid WireId: a wire id is not negative (Parameter 'value')",
            TargetFunction: "Alarm.Live.Make",
            ThrownValidation: new ThrownValidation("WireId", "OutOfRange", "a wire id is not negative",
                "Value '-1' is not a valid WireId: a wire id is not negative (Parameter 'value')")));

        Assert.DoesNotContain(coordinator.ExtraDiagnosticsForFile(file), d => d.Code == "TRULIC3021");

        coordinator.States.Update(new VerificationResult(
            EntryName: "vc.landing.Make.WireId.10.21", SourceFile: file, Line: 10, Column: 21,
            State: VerificationState.Verified, TargetFunction: "Alarm.Live.Make",
            Claim: ModuleVcClaim.AliasLanding));

        var alarm = Assert.Single(coordinator.ExtraDiagnosticsForFile(file), d => d.Code == "TRULIC3021");
        Assert.Equal((7, 19), (alarm.Location.Line, alarm.Location.Column));
    }

    private const string LoweredErrorSource = """
        module Coord.Lowered

        error Unused { Issue }
        private pure Same(n: Integer): Integer
          rejects Unused
        {
          return n

          verify "is itself" forall (n: Integer) {
            (n) == n
          }
        }

        pure Twice(n: Integer): Integer
        {
          return n * 2

          verify "doubles" {
            (2) == 5
          }
        }
        """;

    private static Trulic.Compiler.Config.TrulicProjectConfig LoweringTRULIC3003() =>
        Trulic.Compiler.Config.TrulicProjectConfig.Empty with
        {
            Diagnostics = new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>
            {
                ["TRULIC3003"] = Trulic.Compiler.Config.ConfigSeverityOverride.Warning,
            },
        };

    private static string[] StatesOf(LiveVerificationCoordinator coordinator, string file) =>
        [.. coordinator.States.SnapshotForFile(file)
            .Select(r => $"{r.EntryName} {r.State} {r.Message}")
            .Order(StringComparer.Ordinal)];

    // A claim's result lands on its own tier after the edit returns, so wait
    // (bounded) for the file's states to reach the expected set.
    private static async Task<string[]> StatesOnceSettledAsync(
        LiveVerificationCoordinator coordinator, string file, string[] expected)
    {
        var deadline = System.DateTime.UtcNow + HangGuard.Bound;
        var states = StatesOf(coordinator, file);
        while (!states.SequenceEqual(expected, StringComparer.Ordinal) && System.DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
            states = StatesOf(coordinator, file);
        }
        return states;
    }

    private const string StoppedByTRULIC3003 =
        "Unverified verification could not run: Rejection variant 'Issue' is declared in 'Unused' but never used in function 'Same'";

    private static readonly string[] StoppedEntries =
    [
        $"Twice_doubles {StoppedByTRULIC3003}",
        $"forall_Same_is_itself {StoppedByTRULIC3003}",
        $"vc.reject.Same.Issue {StoppedByTRULIC3003}",
    ];

    private const string UnusedRejection =
        "vc.reject.Same.Issue Failed declared rejection variant `Issue` is never produced by `Same` (no construction site)";

    [Fact]
    public async Task AReloadThatLowersAnError_RerunsEveryEntry_SoTheWrongRowFailsAndTheClaimVerifies()
    {
        // The server hands the coordinator the workspace's current trulic.json
        // (TrulicLanguageServer, configuredSeverities) and calls
        // ReverifyAllAsync after a reload (TrulicWatchedFilesHandler), as the
        // cold runner reads the file on every compile. No source changes here,
        // so no Logic Hash would re-dispatch an entry by itself.
        Trulic.Compiler.Config.TrulicProjectConfig? config = Trulic.Compiler.Config.TrulicProjectConfig.Empty;
        using var coordinator = new LiveVerificationCoordinator(
            new RecordingPublisher(), configuredSeverities: () => config);

        await coordinator.OnDocumentChangedAsync("lowered.trulic", Parse(LoweredErrorSource));
        var stopped = StoppedEntries;
        Assert.Equal(stopped, await StatesOnceSettledAsync(coordinator, "lowered.trulic", stopped));

        config = LoweringTRULIC3003();
        await coordinator.ReverifyAllAsync();

        string[] ran = ["Twice_doubles Failed Twice \"doubles\" row 1 (n = 2)", "forall_Same_is_itself Verified ", UnusedRejection];
        Assert.Equal(ran, await StatesOnceSettledAsync(coordinator, "lowered.trulic", ran));
    }

    [Fact]
    public async Task AReloadThatLeavesTheErrorAnError_StillStopsEveryEntry()
    {
        var publisher = new RecordingPublisher();
        using var coordinator = new LiveVerificationCoordinator(
            publisher, configuredSeverities: () => Trulic.Compiler.Config.TrulicProjectConfig.Empty);

        await coordinator.OnDocumentChangedAsync("lowered.trulic", Parse(LoweredErrorSource));
        var stopped = StoppedEntries;
        Assert.Equal(stopped, await StatesOnceSettledAsync(coordinator, "lowered.trulic", stopped));
        var before = publisher.Notifications.Count;

        await coordinator.ReverifyAllAsync();

        // Pass-8 N22: the states above held before the reload, so the test
        // could not fail on a reload that ran nothing. The reload runs the
        // entries again, which shows as the claim's running placeholder (a
        // row resolves before its file publishes).
        Assert.Equal(stopped, await StatesOnceSettledAsync(coordinator, "lowered.trulic", stopped));
        Assert.Contains(
            publisher.Notifications.Skip(before).Where(n => n.Uri == "lowered.trulic").SelectMany(n => n.Decorations),
            d => d.State == LiveDecorationState.Running && d.EntryName == "forall_Same_is_itself");
    }

    /// <summary>
    /// A publisher that runs <see cref="Hook"/> inline from a publish, so a
    /// test can edit or close a file at a fixed point of a run.
    /// </summary>
    private sealed class HookPublisher : ILiveDecorationPublisher
    {
        public ConcurrentQueue<LiveDecorationsParams> Notifications { get; } = new();
        public Action<LiveDecorationsParams>? Hook { get; set; }

        public void Publish(LiveDecorationsParams payload)
        {
            Notifications.Enqueue(payload);
            Hook?.Invoke(payload);
        }
    }

    // A module of its own (no import of Coord.Lowered), so it is a shard of
    // its own, and a reload runs it too.
    private const string OtherShardSource = """
        module Coord.Other

        pure Once(n: Integer): Integer
        {
          return n

          verify "is itself" {
            (3) == 3
          }
        }
        """;

    [Fact]
    public async Task AnEditDuringAReload_Stands()
    {
        // Pass-8 B13: the reload replayed the modules it had snapshotted, one
        // file after another, so an edit made while it ran was overwritten by
        // the older module, and the fixed row ended Failed.
        Trulic.Compiler.Config.TrulicProjectConfig? config = Trulic.Compiler.Config.TrulicProjectConfig.Empty;
        var publisher = new HookPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: () => config);
        await coordinator.OnDocumentChangedAsync("other.trulic", Parse(OtherShardSource));
        await coordinator.OnDocumentChangedAsync("lowered.trulic", Parse(LoweredErrorSource));
        var stopped = StoppedEntries;
        Assert.Equal(stopped, await StatesOnceSettledAsync(coordinator, "lowered.trulic", stopped));

        Task? edit = null;
        publisher.Hook = payload =>
        {
            if (edit is null && payload.Uri == "other.trulic")
            {
                edit = coordinator.OnDocumentChangedAsync(
                    "lowered.trulic", Parse(LoweredErrorSource.Replace("(2) == 5", "(2) == 4", StringComparison.Ordinal)));
            }
        };
        config = LoweringTRULIC3003();
        await coordinator.ReverifyAllAsync();
        Assert.NotNull(edit);
        await edit!;

        string[] ran = ["Twice_doubles Verified ", "forall_Same_is_itself Verified ", UnusedRejection];
        Assert.Equal(ran, await StatesOnceSettledAsync(coordinator, "lowered.trulic", ran));
    }

    [Fact]
    public async Task AFileClosedDuringAReload_ShowsNothingOfIt()
    {
        // Pass-8 B13: the replay re-added a file closed while the reload ran,
        // so its decorations came back after its close cleared them.
        Trulic.Compiler.Config.TrulicProjectConfig? config = Trulic.Compiler.Config.TrulicProjectConfig.Empty;
        var publisher = new HookPublisher();
        using var coordinator = new LiveVerificationCoordinator(publisher, configuredSeverities: () => config);
        await coordinator.OnDocumentChangedAsync("other.trulic", Parse(OtherShardSource));
        await coordinator.OnDocumentChangedAsync("lowered.trulic", Parse(LoweredErrorSource));
        var stopped = StoppedEntries;
        Assert.Equal(stopped, await StatesOnceSettledAsync(coordinator, "lowered.trulic", stopped));

        Task? close = null;
        var closedAt = -1;
        publisher.Hook = payload =>
        {
            if (close is null && payload.Uri == "other.trulic")
            {
                close = coordinator.OnDocumentClosedAsync("lowered.trulic");
                closedAt = publisher.Notifications.Count;
            }
        };
        config = LoweringTRULIC3003();
        await coordinator.ReverifyAllAsync();
        Assert.NotNull(close);
        await close!;
        // Let any discharge of the reload that listed the file land.
        await Task.Delay(TimeSpan.FromSeconds(2));

        Assert.Equal(
            [],
            publisher.Notifications.Skip(closedAt)
                .Where(n => n.Uri == "lowered.trulic")
                .SelectMany(n => n.Decorations)
                .Select(d => $"{d.EntryName} {d.State}"));
    }

    [Fact]
    public async Task AReload_RunsEveryShard()
    {
        // Two modules that import neither other are two shards; a reload that
        // lowers the error each stops on runs both.
        Trulic.Compiler.Config.TrulicProjectConfig? config = Trulic.Compiler.Config.TrulicProjectConfig.Empty;
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: () => config);
        var second = LoweredErrorSource.Replace("module Coord.Lowered", "module Coord.Lowered2", StringComparison.Ordinal);
        await coordinator.OnDocumentChangedAsync("lowered.trulic", Parse(LoweredErrorSource));
        await coordinator.OnDocumentChangedAsync("lowered2.trulic", Parse(second));
        var stopped = StoppedEntries;
        Assert.Equal(stopped, await StatesOnceSettledAsync(coordinator, "lowered.trulic", stopped));
        Assert.Equal(stopped, await StatesOnceSettledAsync(coordinator, "lowered2.trulic", stopped));

        config = LoweringTRULIC3003();
        await coordinator.ReverifyAllAsync();

        string[] ran = ["Twice_doubles Failed Twice \"doubles\" row 1 (n = 2)", "forall_Same_is_itself Verified ", UnusedRejection];
        Assert.Equal(ran, await StatesOnceSettledAsync(coordinator, "lowered.trulic", ran));
        Assert.Equal(ran, await StatesOnceSettledAsync(coordinator, "lowered2.trulic", ran));
    }

    // LoweredErrorSource beside `Guard`, which declares a rejection no row
    // takes: TRULIC3002, an error no trulic.json can lower.
    private const string LoweredAndLockedErrorSource = LoweredErrorSource + """


        error E {
          Negative
        }

        pure Guard(n: Integer): Integer
          rejects E
        {
          if (n < 0) {
            reject E.Negative
          }
          return n

          verify "passes" {
            (1) == 1
          }
        }
        """;

    [Fact]
    public async Task AnEntryTheRunCouldNotRun_NamesTheErrorThatStoppedIt_NotALoweredOne()
    {
        // N19: the reason read the first raw error, which trulic.json lowered
        // (TRULIC3003), and so named a code that stops nothing.
        using var coordinator = new LiveVerificationCoordinator(
            new RecordingPublisher(), configuredSeverities: LoweringTRULIC3003);

        await coordinator.OnDocumentChangedAsync("stopped.trulic", Parse(LoweredAndLockedErrorSource));

        const string stoppedByTRULIC3002 =
            "Unverified verification could not run: Rejection 'Negative' is used in function 'Guard' but has no verification";
        string[] stopped =
        [
            $"Guard_passes {stoppedByTRULIC3002}",
            $"Twice_doubles {stoppedByTRULIC3002}",
            $"forall_Same_is_itself {stoppedByTRULIC3002}",
            $"vc.reject.Guard.Negative {stoppedByTRULIC3002}",
            $"vc.reject.Same.Issue {stoppedByTRULIC3002}",
        ];
        Assert.Equal(stopped, await StatesOnceSettledAsync(coordinator, "stopped.trulic", stopped));
    }

    // A module whose alias rows run apart from `Base`: an edit to `Base` changes no hash the alias rows read.
    private static string StoppedRowsSource(bool baseHasARow) => $$"""
        module Coord.Stopped

        error ShipError {
          OffGrid
        }

        type Money: Decimal
          check value == value rounded HalfUp by 0.01 rejects ShipError.OffGrid
          verify "money" {
            (0.001) rejects ShipError.OffGrid
            (1.00) == 1.00
          }

        pure Twice(n: Integer): Integer
        {
          return n * 2

          verify "doubles" {
            (2) == 5
          }
        }

        pure Base(size: Integer): Integer {
          return size
        {{(baseHasARow ? "\n  verify \"base\" {\n    (1) == 1\n  }" : "")}}
        }
        """;

    /// <summary>A run that an error stops leaves its rows unrun (#1354). The rows of `Money` and `Twice` read nothing
    /// of `Base`, so the edit that gives `Base` its row changes none of their hashes; they run once that error is
    /// gone, and the real failure of `Twice` shows again. Without the fix they kept "could not run".</summary>
    [Fact]
    public async Task ARowAStoppedRunCouldNotRun_RunsOnceTheErrorThatStoppedItIsGone()
    {
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        const string stoppedBy = "Unverified verification could not run: Function 'Base' has no happy-path verification";
        string[] missing =
        [
            $"Twice_doubles {stoppedBy}",
            $"type_Money_money_Case1 {stoppedBy}",
            $"type_Money_money_Case2 {stoppedBy}",
            $"vc.check.Money {stoppedBy}",
        ];
        string[] present =
        [
            "Base_base Verified ",
            "Twice_doubles Failed Twice \"doubles\" row 1 (n = 2)",
            "type_Money_money_Case1 Verified ",
            "type_Money_money_Case2 Verified ",
            "vc.check.Money Verified ",
        ];
        // Removed again, the row of `Base` takes its result away. A failed row runs again on each edit, so the stopped
        // run leaves `Twice` unrun, and the verdicts that read nothing of `Base` stay.
        string[] missingAgain =
        [
            $"Twice_doubles {stoppedBy}",
            "type_Money_money_Case1 Verified ",
            "type_Money_money_Case2 Verified ",
            "vc.check.Money Verified ",
        ];

        foreach (var (hasARow, expected) in new[] { (false, missing), (true, present), (false, missingAgain), (true, present) })
        {
            await coordinator.OnDocumentChangedAsync("stopped.trulic", Parse(StoppedRowsSource(hasARow)));
            Assert.Equal(expected, await StatesOnceSettledAsync(coordinator, "stopped.trulic", expected));
        }
    }

    // `Pay` rejects only through `Check`, so no construction site in `Pay` gives its rejection; a passing row does.
    private static string WitnessSource(string payRows) => $$"""
        module Coord.Witness

        error PayError {
          Negative
        }

        private pure Check(n: Integer): Integer
          rejects PayError.Negative
          check n >= 0 rejects PayError.Negative
        {
          return n

          verify "check" {
            (0) == 0
            (-1) rejects PayError.Negative
          }
        }

        pure Pay(n: Integer): Integer
          rejects PayError
        {
          return Check(n)

          verify "pay" {
        {{payRows}}
          }
        }
        """;

    /// <summary>A passing row of `Pay` witnesses the rejection that only `Check` constructs (#1354). The live claim reads
    /// the current rows as `trulic compile` does: on open, when the edit changes only another row, when the witness
    /// goes or fails, and when it comes back. Before the fix the claim said "no passing verify row" in each step.</summary>
    [Fact]
    public async Task ARejectionThatOnlyACalleeConstructs_IsWitnessedByTheCurrentPassingRow()
    {
        using var coordinator = new LiveVerificationCoordinator(new RecordingPublisher(), configuredSeverities: null);
        const string witness = "    (-1) rejects PayError.Negative";
        const string noWitness = "vc.reject.Pay.Negative Failed declared rejection variant `Negative` has no construction "
            + "site in `Pay`, and no passing verify row of `Pay` rejects `PayError.Negative`; a function `Pay` calls declares it";
        string[] witnessed =
        [
            "Check_check_Case1 Verified ",
            "Check_check_Case2 Verified ",
            "Pay_pay_Case1 Verified ",
            "Pay_pay_Case2 Verified ",
            "vc.reject.Pay.Negative Verified rejection variant `Negative` is producible: witnessed by a passing verify row",
        ];
        var steps = new (string Rows, string[] Expected)[]
        {
            ("    (1) == 1\n" + witness, witnessed),
            // Only the other row changes, so the request names the claim and not the row that witnesses it.
            ("    (2) == 2\n" + witness, witnessed),
            ("    (2) == 2", ["Check_check_Case1 Verified ", "Check_check_Case2 Verified ", "Pay_pay Verified ", noWitness]),
            ("    (2) == 2\n    (1) rejects PayError.Negative",
            [
                "Check_check_Case1 Verified ",
                "Check_check_Case2 Verified ",
                "Pay_pay_Case1 Verified ",
                "Pay_pay_Case2 Failed Pay \"pay\" row 2 (n = 1). Check selected the true side of check `n >= 0` at 9:9",
                noWitness,
            ]),
            ("    (2) == 2\n" + witness, witnessed),
        };

        foreach (var (rows, expected) in steps)
        {
            await coordinator.OnDocumentChangedAsync("witness.trulic", Parse(WitnessSource(rows)));
            Assert.Equal(expected, await StatesOnceSettledAsync(coordinator, "witness.trulic", expected));
        }
    }

    private static SourceModule Parse(string source)
    {
        var (module, _) = SourceModule.TryParse(source);
        Assert.NotNull(module);
        return module;
    }
}
