using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Cli.Session;
using Trulic.Compiler.Config;
using Trulic.Lsp;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class CheckSessionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-session-tests-").FullName;
    private readonly List<string> _sessionIdsToStop = [];
    private readonly string _trulicDllPath = typeof(CliApp).Assembly.Location;

    public void Dispose()
    {
        foreach (var id in _sessionIdsToStop)
        {
            try
            {
                RunCliProcess(_root, id, timeoutMs: 5000, "session", "stop", "--all");
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
            {
            }
        }
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string NewSessionId(string tag)
    {
        var id = $"{tag}-{Environment.ProcessId}-{Guid.NewGuid():N}";
        _sessionIdsToStop.Add(id);
        return id;
    }

    private (int ExitCode, string StdOut, string StdErr) RunCliProcess(
        string workingDirectory,
        string? sessionId,
        int timeoutMs = 30_000,
        params string[] args) =>
        RunCliProcessWithEnv(workingDirectory, sessionId, extraEnv: null, timeoutMs, args);

    private (int ExitCode, string StdOut, string StdErr) RunCliProcessWithEnv(
        string workingDirectory,
        string? sessionId,
        IReadOnlyDictionary<string, string>? extraEnv,
        int timeoutMs,
        params string[] args)
    {
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")
            ?? (OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        var psi = new ProcessStartInfo
        {
            FileName = dotnet,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add(_trulicDllPath);
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        if (sessionId is not null)
            psi.Environment[SessionEndpoint.SessionIdEnvVar] = sessionId;
        psi.Environment["NO_COLOR"] = "1";
        if (extraEnv is not null)
        {
            foreach (var (k, v) in extraEnv)
                psi.Environment[k] = v;
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start trulic CLI process.");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(timeoutMs))
        {
            try { proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw new TimeoutException($"trulic {string.Join(' ', args)} timed out after {timeoutMs}ms.");
        }
        return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private string CreateShippingProject(string name, int threshold = 5000, int helperCap = 1000)
    {
        var dir = Path.Combine(_root, name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");

        File.WriteAllText(Path.Combine(dir, "HelpersA.trulic"), $$"""
            module Commerce.HelpersA

            pure CapDiscount(amount: Integer): Integer {
              if (amount > {{helperCap}}) {
                return {{helperCap}}
              }
              return amount

              verify "cap" {
                (100) == 100
                (1500) == {{helperCap}}
              }
            }
            """);

        File.WriteAllText(Path.Combine(dir, "HelpersB.trulic"), """
            module Commerce.HelpersB

            pure CapDiscount(amount: Integer): Integer {
              if (amount > 200) {
                return 200
              }
              return amount

              verify "cap b" {
                (100) == 100
                (500) == 200
              }
            }
            """);

        File.WriteAllText(Path.Combine(dir, "Shipping.trulic"), $$"""
            module Commerce.Shipping

            import Commerce.HelpersA

            const FreeFrom: Integer = {{threshold}}

            pure ShippingFee(subtotal: Integer, discount: Integer): Integer {
              let capped = CapDiscount(discount)
              let due = subtotal - capped
              if (due >= FreeFrom) {
                return 0
              }
              return 490

              verify "shipping" {
                (subtotal: 4999, discount: 0) == 490
                (subtotal: 5000, discount: 0) == 0
                (subtotal: 6000, discount: 1500) == 0
                (subtotal: 5999, discount: 1500) == 490
              }
            }
            """);

        File.WriteAllText(Path.Combine(dir, "Tax.trulic"), """
            module Commerce.Tax

            pure TaxRate(domestic: Boolean): Integer {
              if (domestic) {
                return 25
              }
              return 0

              verify "rates" {
                (true) == 25
                (false) == 0
              }
            }
            """);

        return dir;
    }

    [Fact]
    public void WarmSession_MatchesFresh_AndDistinguishesEveryInvalidationReason()
    {
        var dir = CreateShippingProject("invalidation");
        var sessionId = NewSessionId("inv");

        // 1. Cold run: missing result
        var cold = RunCliProcess(dir, sessionId, args: ["check", "--explain"]);
        Assert.True(cold.ExitCode == 0, cold.StdOut + cold.StdErr);
        Assert.Contains("missing result", cold.StdOut, StringComparison.Ordinal);
        Assert.Contains("Session: warm (pid ", cold.StdOut, StringComparison.Ordinal);
        Assert.Contains("Fresh: 10 ran (10 passed)", cold.StdOut, StringComparison.Ordinal);

        // 2. Unchanged repeat: all reused
        var repeat = RunCliProcess(dir, sessionId, args: ["check", "--explain"]);
        Assert.True(repeat.ExitCode == 0, repeat.StdOut + repeat.StdErr);
        Assert.Contains("Reused (10):", repeat.StdOut, StringComparison.Ordinal);
        Assert.Contains("— reused", repeat.StdOut, StringComparison.Ordinal);
        Assert.Contains("Fresh: 0 ran (0 passed)", repeat.StdOut, StringComparison.Ordinal);

        // 3. Example-only edit: 1 recomputed ("edited example"), 3 sibling examples reused ("reused")
        var shippingPath = Path.Combine(dir, "Shipping.trulic");
        var originalShipping = File.ReadAllText(shippingPath);
        File.WriteAllText(shippingPath, originalShipping.Replace("(subtotal: 4999, discount: 0) == 490", "(subtotal: 4999, discount: 0) == 491", StringComparison.Ordinal));
        var exampleEditWarm = RunCliProcess(dir, sessionId, args: ["check", "--explain"]);
        var exampleEditFresh = RunCliProcess(dir, sessionId, args: ["check", "--fresh", "--no-session", "--explain"]);
        Assert.Equal(exampleEditFresh.ExitCode, exampleEditWarm.ExitCode);
        Assert.Equal(1, exampleEditWarm.ExitCode);
        Assert.Contains("Recomputed (1):", exampleEditWarm.StdOut, StringComparison.Ordinal);
        Assert.Contains("— edited example", exampleEditWarm.StdOut, StringComparison.Ordinal);
        Assert.Contains("Reused (3):", exampleEditWarm.StdOut, StringComparison.Ordinal);
        Assert.Contains("— reused", exampleEditWarm.StdOut, StringComparison.Ordinal);
        Assert.Contains("— forced fresh", exampleEditFresh.StdOut, StringComparison.Ordinal);

        // Restore shipping and re-warm
        File.WriteAllText(shippingPath, originalShipping);
        Assert.Equal(0, RunCliProcess(dir, sessionId, args: ["check"]).ExitCode);

        // 4. Helper edit: changed Logic Hash with dependency path, parity with fresh
        var helpersAPath = Path.Combine(dir, "HelpersA.trulic");
        var originalHelpersA = File.ReadAllText(helpersAPath);
        File.WriteAllText(helpersAPath, originalHelpersA.Replace("return 1000", "return 500", StringComparison.Ordinal));
        var helperWarm = RunCliProcess(dir, sessionId, args: ["check", "--explain"]);
        var helperFresh = RunCliProcess(dir, sessionId, args: ["check", "--fresh", "--no-session"]);
        Assert.Equal(helperFresh.ExitCode, helperWarm.ExitCode);
        Assert.Equal(1, helperWarm.ExitCode);
        Assert.Contains("changed Logic Hash", helperWarm.StdOut, StringComparison.Ordinal);
        Assert.Contains("Commerce.HelpersA.CapDiscount -> Commerce.Shipping.ShippingFee", helperWarm.StdOut, StringComparison.Ordinal);

        // Restore HelpersA and re-warm
        File.WriteAllText(helpersAPath, originalHelpersA);
        Assert.Equal(0, RunCliProcess(dir, sessionId, args: ["check"]).ExitCode);

        // 5. Import change: switch Commerce.HelpersA -> Commerce.HelpersB (changes resolved CapDiscount)
        File.WriteAllText(shippingPath, originalShipping.Replace("import Commerce.HelpersA", "import Commerce.HelpersB", StringComparison.Ordinal));
        var importWarm = RunCliProcess(dir, sessionId, args: ["check", "--explain"]);
        var importFresh = RunCliProcess(dir, sessionId, args: ["check", "--fresh", "--no-session"]);
        Assert.Equal(importFresh.ExitCode, importWarm.ExitCode);
        Assert.Equal(1, importWarm.ExitCode);
        Assert.Contains("changed Logic Hash", importWarm.StdOut, StringComparison.Ordinal);

        // Restore import and re-warm
        File.WriteAllText(shippingPath, originalShipping);
        Assert.Equal(0, RunCliProcess(dir, sessionId, args: ["check"]).ExitCode);

        // 6. Configuration change (trulic.json): changed settings
        File.WriteAllText(Path.Combine(dir, "trulic.json"), """{"verify":{"failOn":["failed","unverified","refused"]}}""");
        var configWarm = RunCliProcess(dir, sessionId, args: ["check", "--explain"]);
        var configFresh = RunCliProcess(dir, sessionId, args: ["check", "--fresh", "--no-session"]);
        Assert.Equal(configFresh.ExitCode, configWarm.ExitCode);
        Assert.Equal(0, configWarm.ExitCode);
        Assert.Contains("changed settings (project configuration)", configWarm.StdOut, StringComparison.Ordinal);

        // 7. Toolchain upgrade: rewrite snapshot ToolchainKey to simulate a previous toolchain build
        var snapPath = CheckSnapshotStore.SnapshotPath(dir);
        var doc = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(snapPath))!;
        doc["ToolchainKey"] = JsonSerializer.SerializeToElement("0.4.0+0000000000000000");
        File.WriteAllText(snapPath, JsonSerializer.Serialize(doc));
        var upgradeWarm = RunCliProcess(dir, sessionId, args: ["check", "--explain"]);
        var upgradeFresh = RunCliProcess(dir, sessionId, args: ["check", "--fresh", "--no-session"]);
        Assert.Equal(upgradeFresh.ExitCode, upgradeWarm.ExitCode);
        Assert.Equal(0, upgradeWarm.ExitCode);
        Assert.Contains("— new toolchain", upgradeWarm.StdOut, StringComparison.Ordinal);

        // 8. Missing earlier inputs (corrupt snapshot): unknown reason
        File.WriteAllText(snapPath, "{not-valid-json");
        var unknownWarm = RunCliProcess(dir, sessionId, args: ["check", "--explain"]);
        Assert.Equal(0, unknownWarm.ExitCode);
        Assert.Contains("unknown reason", unknownWarm.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoWorktrees_WithSameModuleNames_StayIsolatedInSharedSession()
    {
        var wtA = CreateShippingProject("worktree-a", threshold: 5000);
        var wtB = CreateShippingProject("worktree-b", threshold: 5001); // Fails example at 5000!
        var sessionId = NewSessionId("worktrees");

        var a1 = RunCliProcess(wtA, sessionId, args: ["check", "--explain"]);
        var b1 = RunCliProcess(wtB, sessionId, args: ["check", "--explain"]);
        Assert.True(a1.ExitCode == 0, a1.StdOut + a1.StdErr);
        Assert.Equal(1, b1.ExitCode);

        // Repeat both interleaved: wtA must still pass with 0 fresh, wtB must still fail with 0 fresh.
        var a2 = RunCliProcess(wtA, sessionId, args: ["check", "--explain"]);
        var b2 = RunCliProcess(wtB, sessionId, args: ["check", "--explain"]);
        Assert.Equal(0, a2.ExitCode);
        Assert.Contains("Fresh: 0 ran (0 passed)", a2.StdOut, StringComparison.Ordinal);
        Assert.Equal(1, b2.ExitCode);
        Assert.Contains("Fresh: 0 ran (0 passed)", b2.StdOut, StringComparison.Ordinal);

        // Status lists both isolated roots in one shared daemon.
        var status = RunCliProcess(wtA, sessionId, args: ["session", "status"]);
        Assert.Equal(0, status.ExitCode);
        Assert.Contains("Loaded projects (2):", status.StdOut, StringComparison.Ordinal);

        // Stopping from wtA clears only wtA; wtB remains loaded in the daemon.
        var stopA = RunCliProcess(wtA, sessionId, args: ["session", "stop"]);
        Assert.Equal(0, stopA.ExitCode);
        Assert.Contains("1 other project(s) remain warm", stopA.StdOut, StringComparison.Ordinal);

        var statusAfterStopA = RunCliProcess(wtB, sessionId, args: ["session", "status"]);
        Assert.Equal(0, statusAfterStopA.ExitCode);
        Assert.Contains("Loaded projects (1):", statusAfterStopA.StdOut, StringComparison.Ordinal);

        // Stopping --all shuts down the daemon completely.
        var stopAll = RunCliProcess(wtB, sessionId, args: ["session", "stop", "--all"]);
        Assert.Equal(0, stopAll.ExitCode);
        var statusStopped = RunCliProcess(wtB, sessionId, args: ["session", "status"]);
        Assert.Contains("not running", statusStopped.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void CliSession_ReadsDiskFiles_AndExcludesUnsavedEditorText()
    {
        var dir = CreateShippingProject("editor-exclusion");
        var shippingPath = Path.Combine(dir, "Shipping.trulic");

        // Open the project in the LSP workspace and apply an unsaved breaking edit in memory only.
        var workspace = new TrulicWorkspace();
        var root = TrulicRoot.Open(Path.Combine(dir, "trulic.json"));
        workspace.InitializeProjects(root);
        var uri = TrulicWorkspace.PathToUri(shippingPath);
        var brokenUnsavedText = File.ReadAllText(shippingPath).Replace("= 5000", "= 99999", StringComparison.Ordinal);
        workspace.OpenDocument(uri, brokenUnsavedText);
        Assert.Contains("= 99999", workspace.GetDocumentContent(uri), StringComparison.Ordinal);

        // CLI session check reads only disk files and must pass (ignoring unsaved editor text).
        var engine = new CheckSessionEngine();
        var result = engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest([]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy);
        Assert.False(result.HasAnyFailureOrError);
        Assert.Equal(10, result.FreshResults.Count);
        Assert.All(result.FreshResults, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public async Task HeldRequest_CannotOverwriteNewerVerdict_AndCancellationLeavesSessionHealthy()
    {
        var dir = CreateShippingProject("stale-guard", threshold: 5000);
        var shippingPath = Path.Combine(dir, "Shipping.trulic");
        var engine = new CheckSessionEngine();

        // Seed V1 (passing) cleanly.
        var seed = engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest([]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy);
        Assert.False(seed.HasAnyFailureOrError);

        // 1. Hold Request A (on V1) paused mid-flight right before execution.
        using var enteredA = new ManualResetEventSlim(false);
        using var releaseA = new ManualResetEventSlim(false);

        var taskA = Task.Run(() => engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest([], ForceFresh: true),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy,
            beforeExecuteHook: (_, _) =>
            {
                enteredA.Set();
                releaseA.Wait(TimeSpan.FromSeconds(10));
            }));

        Assert.True(enteredA.Wait(TimeSpan.FromSeconds(10)), "Request A did not reach execution gate.");

        // 2. Edit the rule on disk to V2 (failing!) while Request A is held open.
        File.WriteAllText(shippingPath, File.ReadAllText(shippingPath).Replace("= 5000", "= 5001", StringComparison.Ordinal));

        // 3. Run Request B on V2 to completion; B commits V2's failing verdict.
        var resultB = engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest([]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy);
        Assert.True(resultB.HasAnyFailureOrError);
        Assert.Contains(resultB.FreshResults, r => r.State == VerificationState.Failed);

        // 4. Release stale Request A (V1) and wait for it to finish.
        releaseA.Set();
        var resultA = await taskA.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(resultA.HasAnyFailureOrError); // A ran consistently against its V1 snapshot.

        // 5. Request C on V2 must reuse V2's failing verdict (0 fresh!) — proving A did NOT overwrite memory or disk.
        var resultC = engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest([]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy);
        Assert.Empty(resultC.FreshResults);
        Assert.Contains(resultC.ReusedResults, r => r.State == VerificationState.Failed);

        // Verify disk snapshot ALSO retained V2 (a brand-new engine reads V2 with 0 fresh).
        var freshEngine = new CheckSessionEngine();
        var fromDisk = freshEngine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest([]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy);
        Assert.Empty(fromDisk.FreshResults);
        Assert.Contains(fromDisk.ReusedResults, r => r.State == VerificationState.Failed);

        // 6. Test cancellation while held open leaves session healthy for the next call.
        using var enteredCancel = new ManualResetEventSlim(false);
        using var cancelCts = new CancellationTokenSource();
        var cancelTask = Task.Run(() => engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest([], ForceFresh: true),
            cancelCts.Token,
            CliPolicyAdapter.TrustPolicy,
            beforeExecuteHook: (_, ct) =>
            {
                enteredCancel.Set();
                ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
                ct.ThrowIfCancellationRequested();
            }));

        Assert.True(enteredCancel.Wait(TimeSpan.FromSeconds(10)));
        await cancelCts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, engine.ActiveRequests);

        // Session remains healthy after cancellation.
        var afterCancel = engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest([]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy);
        Assert.Contains(afterCancel.ReusedResults, r => r.State == VerificationState.Failed);
    }

    [Fact]
    public async Task ConcurrentClients_CompleteCleanly_AcrossSameAndDifferentWorktrees()
    {
        var wtA = CreateShippingProject("conc-a", threshold: 5000);
        var wtB = CreateShippingProject("conc-b", threshold: 5001);
        var sessionId = NewSessionId("concurrent");

        // Warm both worktrees so the daemon is running.
        Assert.Equal(0, RunCliProcess(wtA, sessionId, args: ["check"]).ExitCode);
        Assert.Equal(1, RunCliProcess(wtB, sessionId, args: ["check"]).ExitCode);

        // Fire 6 concurrent CLI processes hitting both worktrees and different targets simultaneously.
        var tasks = new[]
        {
            Task.Run(() => (ExpectedExit: 0, Result: RunCliProcess(wtA, sessionId, args: ["check"]))),
            Task.Run(() => (ExpectedExit: 0, Result: RunCliProcess(wtA, sessionId, args: ["check", "Commerce.Shipping.ShippingFee", "--explain"]))),
            Task.Run(() => (ExpectedExit: 0, Result: RunCliProcess(wtA, sessionId, args: ["check", "Commerce.Tax.TaxRate", "--explain"]))),
            Task.Run(() => (ExpectedExit: 1, Result: RunCliProcess(wtB, sessionId, args: ["check"]))),
            Task.Run(() => (ExpectedExit: 1, Result: RunCliProcess(wtB, sessionId, args: ["check", "Commerce.Shipping.ShippingFee"]))),
            Task.Run(() => (ExpectedExit: 0, Result: RunCliProcess(wtB, sessionId, args: ["check", "Commerce.Tax.TaxRate"]))),
        };

        var outcomes = await Task.WhenAll(tasks);
        foreach (var (expectedExit, res) in outcomes)
        {
            Assert.True(
                res.ExitCode == expectedExit,
                $"Expected exit {expectedExit}, got {res.ExitCode}.\nSTDOUT:\n{res.StdOut}\nSTDERR:\n{res.StdErr}");
        }
    }

    [Fact]
    public void DaemonCrashRecovery_AndUnavailableSessionFallback_PreserveCorrectness()
    {
        var dir = CreateShippingProject("crash-recovery");
        var sessionId = NewSessionId("crash");

        // 1. Start daemon via check and read its PID from status.
        var first = RunCliProcess(dir, sessionId, args: ["check", "--explain"]);
        Assert.Equal(0, first.ExitCode);
        var pid1 = ExtractPid(first.StdOut);
        Assert.True(pid1 > 0);

        // 2. Kill the daemon abruptly (SIGKILL), leaving any socket file stale on disk.
        using (var daemonProc = Process.GetProcessById(pid1))
        {
            daemonProc.Kill(entireProcessTree: true);
            daemonProc.WaitForExit(5000);
        }

        // 3. Next CLI call cleans up stale socket, restarts a fresh daemon, and still reuses the disk snapshot!
        var afterCrash = RunCliProcess(dir, sessionId, args: ["check", "--explain"]);
        Assert.True(afterCrash.ExitCode == 0, afterCrash.StdOut + afterCrash.StdErr);
        var pid2 = ExtractPid(afterCrash.StdOut);
        Assert.True(pid2 > 0 && pid2 != pid1, $"Expected restarted daemon PID != {pid1}, got {pid2}.");
        Assert.Contains("Fresh: 0 ran (0 passed)", afterCrash.StdOut, StringComparison.Ordinal);

        // 4. Bypassing the session via --no-session and TRULIC_NO_SESSION=1 preserves identical verdicts.
        var noSessionFlag = RunCliProcess(dir, sessionId, args: ["check", "--no-session", "--explain"]);
        Assert.Equal(0, noSessionFlag.ExitCode);
        Assert.Contains("Session: direct (in-process)", noSessionFlag.StdOut, StringComparison.Ordinal);

        var noSessionEnv = RunCliProcessWithEnv(
            dir, sessionId,
            new Dictionary<string, string> { [SessionEndpoint.NoSessionEnvVar] = "1" },
            timeoutMs: 30_000,
            "check", "--explain");
        Assert.Equal(0, noSessionEnv.ExitCode);
        Assert.Contains("Session: direct (in-process)", noSessionEnv.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void ProtectedRule_KeepsProtectedValuesOutOfSessionExplanations()
    {
        var dir = Path.Combine(_root, "secret-explain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");

        var secretFile = Path.Combine(dir, "PinCheck.trulic");
        File.WriteAllText(secretFile, """
            module Demo.Security

            tag Secret propagates redacts

            @Secret
            pure VerifyPin(pin: Integer): Boolean {
              return pin == 987654

              verify "secret pin label" {
                (987654) == true
                (123456) == false
              }
            }
            """);

        var sessionId = NewSessionId("secret");

        var cold = RunCliProcess(dir, sessionId, args: ["check", "--explain"]);
        Assert.True(cold.ExitCode == 0, cold.StdOut + cold.StdErr);
        AssertNoSecrets(cold.StdOut, checkBlockLabel: true);

        var unchanged = RunCliProcess(dir, sessionId, args: ["check", "--explain"]);
        Assert.Equal(0, unchanged.ExitCode);
        Assert.Contains("Reused (2):", unchanged.StdOut, StringComparison.Ordinal);
        AssertNoSecrets(unchanged.StdOut, checkBlockLabel: true);

        // Edit only the second example row and verify explanation distinguishes recomputed vs reused without leaking values.
        File.WriteAllText(secretFile, File.ReadAllText(secretFile).Replace("(123456) == false", "(123456) == true", StringComparison.Ordinal));
        var afterEdit = RunCliProcess(dir, sessionId, args: ["check", "--explain"]);
        Assert.Equal(1, afterEdit.ExitCode);
        Assert.Contains("Recomputed (1):", afterEdit.StdOut, StringComparison.Ordinal);
        Assert.Contains("— edited example", afterEdit.StdOut, StringComparison.Ordinal);
        Assert.Contains("Reused (1):", afterEdit.StdOut, StringComparison.Ordinal);
        Assert.Contains("— reused", afterEdit.StdOut, StringComparison.Ordinal);
        AssertNoSecrets(afterEdit.StdOut, checkBlockLabel: true);

        var snapshotJson = File.ReadAllText(CheckSnapshotStore.SnapshotPath(dir));
        AssertNoSecrets(snapshotJson, checkBlockLabel: false);

        static void AssertNoSecrets(string text, bool checkBlockLabel)
        {
            Assert.DoesNotContain("987654", text, StringComparison.Ordinal);
            Assert.DoesNotContain("123456", text, StringComparison.Ordinal);
            if (checkBlockLabel)
                Assert.DoesNotContain("secret pin label", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Daemon_IdleTimeout_ShutsDownCleanly()
    {
        var dir = CreateShippingProject("idle-timeout");
        var sessionId = NewSessionId("idle");
        var env = new Dictionary<string, string> { [SessionEndpoint.IdleSecondsEnvVar] = "2" };

        var first = RunCliProcessWithEnv(dir, sessionId, env, timeoutMs: 30_000, "check", "--explain");
        Assert.Equal(0, first.ExitCode);
        var pid = ExtractPid(first.StdOut);
        Assert.True(pid > 0);

        // Wait up to 8 seconds for the 2-second idle timeout to shut down the daemon cleanly.
        var sw = Stopwatch.StartNew();
        var exited = false;
        while (sw.Elapsed < TimeSpan.FromSeconds(8))
        {
            var status = RunCliProcessWithEnv(dir, sessionId, env, timeoutMs: 10_000, "session", "status");
            if (status.StdOut.Contains("not running", StringComparison.Ordinal))
            {
                exited = true;
                break;
            }
            Thread.Sleep(250);
        }

        Assert.True(exited, $"Expected daemon pid {pid} to exit after 2s idle timeout.");
    }

    [Fact]
    public void ScopeCounts_ReconcileFreshReusedAndOutsideSelectionAcrossAllRunKinds()
    {
        var dir = CreateShippingProject("reconcile");
        var sessionId = NewSessionId("reconcile");
        const int totalExamples = 10; // HelpersA(2) + HelpersB(2) + Shipping(4) + Tax(2)

        void AssertReconciled(string output, int expectedFresh, int expectedReused, int expectedOutside)
        {
            Assert.Equal(totalExamples, expectedFresh + expectedReused + expectedOutside);
            Assert.Contains($"Fresh: {expectedFresh} ran", output, StringComparison.Ordinal);
            Assert.Contains($"Reused: {expectedReused} current", output, StringComparison.Ordinal);
            Assert.Contains($"Outside selection: {expectedOutside} example(s)", output, StringComparison.Ordinal);
            Assert.Contains("Omitted checks:", output, StringComparison.Ordinal);
        }

        // Cold: all 10 fresh, 0 reused, 0 outside
        var cold = RunCliProcess(dir, sessionId, args: ["check"]);
        Assert.Equal(0, cold.ExitCode);
        AssertReconciled(cold.StdOut, expectedFresh: 10, expectedReused: 0, expectedOutside: 0);

        // Unchanged: 0 fresh, 10 reused, 0 outside
        var unchanged = RunCliProcess(dir, sessionId, args: ["check"]);
        Assert.Equal(0, unchanged.ExitCode);
        AssertReconciled(unchanged.StdOut, expectedFresh: 0, expectedReused: 10, expectedOutside: 0);

        // Named target (TaxRate = 2 examples): 0 fresh, 2 reused, 8 outside
        var named = RunCliProcess(dir, sessionId, args: ["check", "Commerce.Tax.TaxRate"]);
        Assert.Equal(0, named.ExitCode);
        AssertReconciled(named.StdOut, expectedFresh: 0, expectedReused: 2, expectedOutside: 8);

        // Single example edit in Shipping (4 examples in ShippingFee): 1 fresh, 3 reused, 6 outside
        var shippingPath = Path.Combine(dir, "Shipping.trulic");
        File.WriteAllText(shippingPath, File.ReadAllText(shippingPath).Replace("(subtotal: 4999, discount: 0) == 490", "(subtotal: 4999, discount: 0) == 491", StringComparison.Ordinal));
        var edited = RunCliProcess(dir, sessionId, args: ["check"]);
        Assert.Equal(1, edited.ExitCode);
        AssertReconciled(edited.StdOut, expectedFresh: 1, expectedReused: 3, expectedOutside: 6);
    }

    private static int ExtractPid(string output)
    {
        var match = Regex.Match(output, @"Session:\s*warm\s*\(pid\s+(\d+)\)");
        Assert.True(match.Success, $"Could not find warm session PID in output:\n{output}");
        return int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }
}
