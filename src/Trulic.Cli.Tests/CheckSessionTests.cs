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
    private readonly List<string> _extraDirsToDelete = [];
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
        foreach (var extra in _extraDirsToDelete)
        {
            try
            {
                if (new DirectoryInfo(extra).LinkTarget is not null)
                    Directory.Delete(extra);
                else if (Directory.Exists(extra))
                    Directory.Delete(extra, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string NewShortSocketDir(string tag)
    {
        // Keep Unix domain socket paths well under macOS's 104-byte sun_path limit.
        var baseDir = OperatingSystem.IsWindows() ? Path.GetTempPath() : "/tmp";
        var dir = Path.Combine(baseDir, $"ts-{tag}-{Guid.NewGuid().ToString("N")[..8]}");
        _extraDirsToDelete.Add(dir);
        return dir;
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
    public void Daemon_SurvivesIdleTrim_AndExitsCleanlyOnIdleTimeout()
    {
        var dir = CreateShippingProject("idle-timeout");
        var sessionId = NewSessionId("idle");
        var sessionDir = NewShortSocketDir("idle");
        var env = new Dictionary<string, string>
        {
            [SessionEndpoint.SessionDirEnvVar] = sessionDir,
            [SessionEndpoint.TrimSecondsEnvVar] = "1",
            [SessionEndpoint.IdleSecondsEnvVar] = "5",
        };

        var first = RunCliProcessWithEnv(dir, sessionId, env, timeoutMs: 30_000, "check", "--explain");
        Assert.True(first.ExitCode == 0, first.StdOut + first.StdErr);
        var pid = ExtractPid(first.StdOut);
        Assert.True(pid > 0);

        // Wait past the 1s trim poll (aggressive GC compaction) and verify the daemon survives with the same PID.
        Thread.Sleep(2200);
        var afterTrim = RunCliProcessWithEnv(dir, sessionId, env, timeoutMs: 10_000, "check", "--explain");
        Assert.True(afterTrim.ExitCode == 0, afterTrim.StdOut + afterTrim.StdErr);
        Assert.Equal(pid, ExtractPid(afterTrim.StdOut));

        // Now wait for the 5s idle timeout to shut down the daemon cleanly and remove its socket file.
        var sw = Stopwatch.StartNew();
        var exited = false;
        while (sw.Elapsed < TimeSpan.FromSeconds(12))
        {
            var status = RunCliProcessWithEnv(dir, sessionId, env, timeoutMs: 10_000, "session", "status");
            if (status.StdOut.Contains("not running", StringComparison.Ordinal))
            {
                exited = true;
                break;
            }
            Thread.Sleep(250);
        }

        Assert.True(exited, $"Expected daemon pid {pid} to exit after 5s idle timeout.");
        if (!OperatingSystem.IsWindows())
            Assert.Empty(Directory.GetFiles(sessionDir, "*.sock"));
    }

    [Fact]
    public async Task ConcurrentColdStarts_SpawnExactlyOneDaemon()
    {
        var dir = CreateShippingProject("cold-race");
        var sessionId = NewSessionId("cold-race");

        var tasks = Enumerable.Range(0, 6)
            .Select(_ => Task.Run(() => RunCliProcess(dir, sessionId, args: ["check", "--explain"])))
            .ToArray();

        var results = await Task.WhenAll(tasks);
        var pids = new HashSet<int>();
        foreach (var res in results)
        {
            Assert.True(res.ExitCode == 0, res.StdOut + res.StdErr);
            pids.Add(ExtractPid(res.StdOut));
        }

        Assert.Single(pids);

        var stopAll = RunCliProcess(dir, sessionId, args: ["session", "stop", "--all"]);
        Assert.Equal(0, stopAll.ExitCode);
        var status = RunCliProcess(dir, sessionId, args: ["session", "status"]);
        Assert.Contains("not running", status.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StopAll_DuringActiveRequest_DoesNotDeleteReplacementDaemonSocket()
    {
        var slowDir = CreateShippingProject("slow-in-flight");
        var fastDir = CreateShippingProject("fast-successor");
        var socketDir = NewShortSocketDir("succ");
        var endpoint = CreateTestEndpoint(socketDir, "successor");

        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);

        var engine1 = new CheckSessionEngine
        {
            DefaultBeforeExecuteHook = (_, _) =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            },
        };
        await using var daemon1 = new CheckSessionDaemon(
            endpoint,
            engine1,
            idleTimeoutSeconds: 60,
            trimIdleSeconds: 60,
            cancelGracePeriod: TimeSpan.FromSeconds(30),
            onNonCooperativeCancelTimeout: static () => { });
        var daemon1Task = Task.Run(() => daemon1.RunAsync());

        // Wait deterministically for Daemon 1 to start listening.
        Assert.True(await WaitForDaemonReadyAsync(endpoint, fastDir), "Daemon 1 did not become ready.");

        // Start an in-flight check on Daemon 1 and wait until it hits BeforeExecuteHook.
        var inFlightReq = new SessionCheckRequest(
            slowDir,
            new ParsedCheckArgs([], false, null, null, false, false, Fresh: true, Explain: false, Verbose: false),
            120, false, true, false);
        var slowClientTask = CheckSessionClient.TrySendCheckAsync(endpoint, inFlightReq, autoStart: false, CancellationToken.None);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "In-flight check did not enter execution gate.");

        // Issue stop --all while the check is held open inside Daemon 1.
        var stopRes = await CheckSessionClient.TryStopAsync(endpoint, fastDir, stopAll: true, CancellationToken.None);
        Assert.NotNull(stopRes);
        Assert.True(stopRes.Stopped);

        // Daemon 1 releases its socket and lifetime lock BEFORE draining, so Daemon 2 starts immediately on the same endpoint.
        await using var daemon2 = new CheckSessionDaemon(endpoint, new CheckSessionEngine(), idleTimeoutSeconds: 60, trimIdleSeconds: 60);
        Task? daemon2Task = null;
        var started2 = false;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            daemon2Task = Task.Run(() => daemon2.RunAsync());
            var readySw = Stopwatch.StartNew();
            while (readySw.Elapsed < TimeSpan.FromMilliseconds(500) && !daemon2Task.IsCompleted)
            {
                var st = await CheckSessionClient.TryQueryStatusAsync(endpoint, fastDir, CancellationToken.None);
                // Daemon 1 has ActiveRequests == 1; only Daemon 2 answers with ActiveRequests == 0 while still running.
                if (st is not null && st.ActiveRequests == 0 && !daemon2Task.IsCompleted)
                {
                    started2 = true;
                    break;
                }
                await Task.Delay(25);
            }
            if (started2)
                break;
            await daemon2Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
        Assert.True(started2, "Replacement daemon could not acquire endpoint while Daemon 1 was draining.");

        // Verify Daemon 2 serves a warm check cleanly.
        var fastReq = new SessionCheckRequest(
            fastDir,
            new ParsedCheckArgs([], false, null, null, false, false, Fresh: false, Explain: true, Verbose: false),
            120, false, true, false);
        var fastRes = await CheckSessionClient.TrySendCheckAsync(endpoint, fastReq, autoStart: false, CancellationToken.None);
        Assert.NotNull(fastRes);
        Assert.Equal(0, fastRes.ExitCode);

        // Now release Daemon 1's in-flight request and wait for Daemon 1 to finish draining and exit completely.
        release.Set();
        await daemon1Task.WaitAsync(TimeSpan.FromSeconds(10));
        await slowClientTask.WaitAsync(TimeSpan.FromSeconds(10));

        // Daemon 2's socket must still be intact and reachable after Daemon 1 exits.
        var statusAfterDrain = await CheckSessionClient.TryQueryStatusAsync(endpoint, fastDir, CancellationToken.None);
        Assert.NotNull(statusAfterDrain);
        if (!OperatingSystem.IsWindows())
            Assert.True(File.Exists(endpoint.EndpointAddress), "Daemon 1 deleted Daemon 2's active Unix socket.");

        daemon2.RequestShutdown();
        await daemon2Task!.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task EvictScope_DuringActiveRequest_BlocksRetiredCommit()
    {
        var dir = CreateShippingProject("evict-active", threshold: 5000);
        var shippingPath = Path.Combine(dir, "Shipping.trulic");
        var engine = new CheckSessionEngine();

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

        Assert.True(enteredA.Wait(TimeSpan.FromSeconds(10)));

        // Evict the project while Request A is active, edit to V2 (failing), and complete Request B.
        Assert.Equal(1, engine.EvictScope(dir));
        File.WriteAllText(shippingPath, File.ReadAllText(shippingPath).Replace("= 5000", "= 5001", StringComparison.Ordinal));

        var resultB = engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest([]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy);
        Assert.True(resultB.HasAnyFailureOrError);

        // Release retired Request A (V1 passing); its commit must be dropped.
        releaseA.Set();
        var resultA = await taskA.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(resultA.HasAnyFailureOrError);

        // Both active engine and fresh engine must still see V2's failure with 0 fresh runs.
        var verifyActive = engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest([]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy);
        Assert.Empty(verifyActive.FreshResults);
        Assert.Contains(verifyActive.ReusedResults, r => r.State == VerificationState.Failed);

        var verifyDisk = new CheckSessionEngine().RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest([]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy);
        Assert.Empty(verifyDisk.FreshResults);
        Assert.Contains(verifyDisk.ReusedResults, r => r.State == VerificationState.Failed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentDisjointNarrowChecks_MergeInBothCompletionOrders(bool firstFinishesFirst)
    {
        var dir = CreateShippingProject("merge-order-" + firstFinishesFirst);
        var engine = new CheckSessionEngine();

        using var entered1 = new ManualResetEventSlim(false);
        using var entered2 = new ManualResetEventSlim(false);
        using var release1 = new ManualResetEventSlim(false);
        using var release2 = new ManualResetEventSlim(false);

        var task1 = Task.Run(() => engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest(["Commerce.Shipping.ShippingFee"]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy,
            beforeExecuteHook: (_, _) =>
            {
                entered1.Set();
                release1.Wait(TimeSpan.FromSeconds(10));
            }));

        Assert.True(entered1.Wait(TimeSpan.FromSeconds(10)));

        var task2 = Task.Run(() => engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest(["Commerce.Tax.TaxRate"]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy,
            beforeExecuteHook: (_, _) =>
            {
                entered2.Set();
                release2.Wait(TimeSpan.FromSeconds(10));
            }));

        Assert.True(entered2.Wait(TimeSpan.FromSeconds(10)));

        if (firstFinishesFirst)
        {
            release1.Set();
            await task1.WaitAsync(TimeSpan.FromSeconds(10));
            release2.Set();
            await task2.WaitAsync(TimeSpan.FromSeconds(10));
        }
        else
        {
            release2.Set();
            await task2.WaitAsync(TimeSpan.FromSeconds(10));
            release1.Set();
            await task1.WaitAsync(TimeSpan.FromSeconds(10));
        }

        // Subsequent checks of both disjoint targets must reuse all 6 entries (0 fresh).
        var recheckBoth = engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest(["Commerce.Shipping.ShippingFee", "Commerce.Tax.TaxRate"]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy);
        Assert.Empty(recheckBoth.FreshResults);
        Assert.Equal(6, recheckBoth.ReusedResults.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentNarrowChecks_AfterEdit_MergeInBothCompletionOrders(bool firstFinishesFirst)
    {
        var dir = CreateShippingProject("merge-after-edit-" + firstFinishesFirst);
        var engine = new CheckSessionEngine();

        // 1. Seed a complete passing snapshot first.
        var seed = engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest([]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy);
        Assert.False(seed.HasAnyFailureOrError);

        // 2. Edit BOTH Shipping and Tax so both now fail.
        var shippingPath = Path.Combine(dir, "Shipping.trulic");
        var taxPath = Path.Combine(dir, "Tax.trulic");
        File.WriteAllText(shippingPath, File.ReadAllText(shippingPath).Replace("= 5000", "= 5001", StringComparison.Ordinal));
        File.WriteAllText(taxPath, File.ReadAllText(taxPath).Replace("return 25", "return 26", StringComparison.Ordinal));

        using var entered1 = new ManualResetEventSlim(false);
        using var entered2 = new ManualResetEventSlim(false);
        using var release1 = new ManualResetEventSlim(false);
        using var release2 = new ManualResetEventSlim(false);

        var task1 = Task.Run(() => engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest(["Commerce.Shipping.ShippingFee"]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy,
            beforeExecuteHook: (_, _) =>
            {
                entered1.Set();
                release1.Wait(TimeSpan.FromSeconds(10));
            }));
        Assert.True(entered1.Wait(TimeSpan.FromSeconds(10)));

        var task2 = Task.Run(() => engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest(["Commerce.Tax.TaxRate"]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy,
            beforeExecuteHook: (_, _) =>
            {
                entered2.Set();
                release2.Wait(TimeSpan.FromSeconds(10));
            }));
        Assert.True(entered2.Wait(TimeSpan.FromSeconds(10)));

        if (firstFinishesFirst)
        {
            release1.Set();
            await task1.WaitAsync(TimeSpan.FromSeconds(10));
            release2.Set();
            await task2.WaitAsync(TimeSpan.FromSeconds(10));
        }
        else
        {
            release2.Set();
            await task2.WaitAsync(TimeSpan.FromSeconds(10));
            release1.Set();
            await task1.WaitAsync(TimeSpan.FromSeconds(10));
        }

        // Subsequent check of both rules must reuse BOTH failures with 0 fresh runs.
        var recheck = engine.RunProjectOnDisk(
            TrulicRoot.Open(Path.Combine(dir, "trulic.json")),
            new FocusedCheckRequest(["Commerce.Shipping.ShippingFee", "Commerce.Tax.TaxRate"]),
            CancellationToken.None,
            CliPolicyAdapter.TrustPolicy);
        Assert.Empty(recheck.FreshResults);
        Assert.Equal(6, recheck.ReusedResults.Count);
        Assert.Contains(recheck.ReusedResults, r => r.OwnerDecl == "Commerce.Shipping.ShippingFee" && r.State == VerificationState.Failed);
        Assert.Contains(recheck.ReusedResults, r => r.OwnerDecl == "Commerce.Tax.TaxRate" && r.State == VerificationState.Failed);
    }

    [Fact]
    public void FullSweepAfterNarrowCheck_DoesNotResurrectDeletedOrRenamedExamples()
    {
        var dir = Path.Combine(_root, "no-ghost-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
        var file = Path.Combine(dir, "Rules.trulic");
        File.WriteAllText(file, """
            module Demo.Ghost

            pure Good(x: Integer): Integer {
              return x
              verify "old block" {
                (1) == 1
              }
            }

            pure Bad(x: Integer): Integer {
              return x
              verify "bad block" {
                (2) == 3
              }
            }
            """);

        var sessionId = NewSessionId("no-ghost");

        // 1. Cold full check: Good passes, Bad fails (exit 1).
        var seed = RunCliProcess(dir, sessionId, args: ["check"]);
        Assert.Equal(1, seed.ExitCode);

        // 2. Delete Bad entirely and rename Good's verify block while editing its row.
        File.WriteAllText(file, """
            module Demo.Ghost

            pure Good(x: Integer): Integer {
              return x
              verify "new block" {
                (10) == 10
              }
            }
            """);

        // 3. Run narrow check Good, then full check --all, then unchanged check.
        Assert.Equal(0, RunCliProcess(dir, sessionId, args: ["check", "Demo.Ghost.Good"]).ExitCode);
        Assert.Equal(0, RunCliProcess(dir, sessionId, args: ["check", "--all"]).ExitCode);

        var afterFull = RunCliProcess(dir, sessionId, args: ["check"]);
        Assert.True(afterFull.ExitCode == 0, afterFull.StdOut + afterFull.StdErr);
        Assert.Contains("Reused: 1 current", afterFull.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("bad block", afterFull.StdOut, StringComparison.Ordinal);

        // 4. Searching for the old renamed block name must NOT return a ghost pass.
        var oldBlock = RunCliProcess(dir, sessionId, args: ["check", "--example", "old block"]);
        Assert.Equal(1, oldBlock.ExitCode);
    }

    [Fact]
    public void CallersExplain_AttributesInvalidationToEditedDeclaration_NotUnchangedCallerRoot()
    {
        var dir = CreateShippingProject("callers-explain");
        var sessionId = NewSessionId("callers-explain");

        Assert.Equal(0, RunCliProcess(dir, sessionId, args: ["check"]).ExitCode);

        // Edit only FreeFrom (CapDiscount itself is unchanged).
        var shippingPath = Path.Combine(dir, "Shipping.trulic");
        File.WriteAllText(shippingPath, File.ReadAllText(shippingPath).Replace("= 5000", "= 5001", StringComparison.Ordinal));

        var res = RunCliProcess(dir, sessionId, args: ["check", "Commerce.HelpersA.CapDiscount", "--callers", "--explain"]);
        Assert.Equal(1, res.ExitCode);
        Assert.Contains("Commerce.Shipping.FreeFrom -> Commerce.Shipping.ShippingFee", res.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("changed Logic Hash (via Commerce.HelpersA.CapDiscount -> Commerce.Shipping.ShippingFee)", res.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void Explain_SiblingRowsWithDistinctConstantDependencies_ReportPerRowPaths()
    {
        var dir = Path.Combine(_root, "row-deps-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
        var file = Path.Combine(dir, "Deps.trulic");
        File.WriteAllText(file, """
            module Demo.Deps

            const Alpha: Integer = 1
            const Beta: Integer = 2

            pure Echo(x: Integer): Integer {
              return x

              verify "rows" {
                (Alpha) == 1
                (Beta) == 2
              }
            }
            """);

        var sessionId = NewSessionId("row-deps");
        Assert.Equal(0, RunCliProcess(dir, sessionId, args: ["check"]).ExitCode);

        // Edit both constants; each sibling row must attribute invalidation only to the constant it references.
        File.WriteAllText(file, File.ReadAllText(file)
            .Replace("const Alpha: Integer = 1", "const Alpha: Integer = 10", StringComparison.Ordinal)
            .Replace("const Beta: Integer = 2", "const Beta: Integer = 20", StringComparison.Ordinal));

        var res = RunCliProcess(dir, sessionId, args: ["check", "--explain"]);
        Assert.Equal(1, res.ExitCode);
        var recomputedLines = res.StdOut.Split('\n')
            .Where(l => l.Contains("— changed Logic Hash", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(2, recomputedLines.Length);
        Assert.Contains("via Demo.Deps.Alpha -> Demo.Deps.Echo", recomputedLines[0], StringComparison.Ordinal);
        Assert.DoesNotContain("Demo.Deps.Beta", recomputedLines[0], StringComparison.Ordinal);
        Assert.Contains("via Demo.Deps.Beta -> Demo.Deps.Echo", recomputedLines[1], StringComparison.Ordinal);
        Assert.DoesNotContain("Demo.Deps.Alpha", recomputedLines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void FastArgsParser_MatchesSpectre_OnDoubleDashAndOptionShapedValues()
    {
        Assert.False(CheckArgsParser.TryParseForSession(["--", "Good"], out _));
        Assert.False(CheckArgsParser.TryParseForSession(["--example", "--no-session"], out _));
        Assert.False(CheckArgsParser.TryParseForSession(["--example=--no-session"], out _));
        Assert.False(CheckArgsParser.TryParseForSession(["--example="], out _));
        Assert.False(CheckArgsParser.TryParseForSession(["--line="], out _));
        Assert.False(CheckArgsParser.TryParseForSession(["--line", "-1"], out _));
        Assert.False(CheckArgsParser.TryParseForSession(["Good", "--callers", "false"], out _));
        Assert.False(CheckArgsParser.TryParseForSession(["Good", "--fresh", "true"], out _));
        Assert.False(CheckArgsParser.TryParseForSession(["--no-session"], out _));
        Assert.False(CheckArgsParser.TryParseForSession(["--help"], out _));
        Assert.False(CheckArgsParser.TryParseForSession(["--unknown-flag"], out _));
        Assert.True(CheckArgsParser.TryParseForSession(["Commerce.Shipping", "--callers", "--explain"], out var ok));
        Assert.NotNull(ok);
        Assert.Equal(["Commerce.Shipping"], ok.Targets);
        Assert.True(ok.Callers);
        Assert.True(ok.Explain);

        // End-to-end parity: passing Good + failing Bad; every edge-case CLI invocation matches --no-session.
        var dir = Path.Combine(_root, "parser-parity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(dir, "Rules.trulic"), """
            module Demo.Parity

            pure Good(x: Integer): Integer {
              return x
              verify "ok" { (1) == 1 }
            }

            pure Bad(x: Integer): Integer {
              return x
              verify "bad" { (1) == 2 }
            }
            """);
        var sessionId = NewSessionId("parser-parity");

        var cases = new string[][]
        {
            ["--", "Good"],
            ["--example", "--no-session"],
            ["--fresh", "--example=", "--example=ok"],
            ["--line=", "--line=5"],
            ["Good", "--callers", "false"],
        };
        var noSessionEnv = new Dictionary<string, string> { [SessionEndpoint.NoSessionEnvVar] = "1" };

        foreach (var testArgs in cases)
        {
            var withSession = RunCliProcess(dir, sessionId, args: ["check", .. testArgs]);
            var withoutSession = RunCliProcessWithEnv(dir, sessionId, noSessionEnv, timeoutMs: 30_000, ["check", .. testArgs]);
            Assert.True(
                withoutSession.ExitCode == withSession.ExitCode,
                $"Exit mismatch for `check {string.Join(' ', testArgs)}`: session={withSession.ExitCode}, direct={withoutSession.ExitCode}");
        }
    }

    [Fact]
    public void GlobalizationProbe_MatchesVerificationCacheIdentity()
    {
        Assert.Equal(CheckSnapshotStore.CurrentGlobalization, SessionEndpoint.ProbeGlobalizationIdentity());
    }

    [Fact]
    public void SymlinkedOrNonPrivateUnixSessionDirectory_FallsBackToInProcess()
    {
        if (OperatingSystem.IsWindows())
            return;

        var dir = CreateShippingProject("symlink-dir");
        var realTarget = NewShortSocketDir("real");
        Directory.CreateDirectory(realTarget);
        var linkPath = NewShortSocketDir("link");
        Directory.CreateSymbolicLink(linkPath, realTarget);

        // Both symlink and symlink with trailing separator must be rejected without touching realTarget.
        foreach (var candidate in new[] { linkPath, linkPath + "/" })
        {
            var env = new Dictionary<string, string> { [SessionEndpoint.SessionDirEnvVar] = candidate };
            var res = RunCliProcessWithEnv(dir, NewSessionId("symlink"), env, timeoutMs: 30_000, "check", "--explain");
            Assert.True(res.ExitCode == 0, res.StdOut + res.StdErr);
            Assert.Contains("Session: direct (in-process)", res.StdOut, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(realTarget, "*.sock"));
        }

        // An existing 0755 directory must NOT be silently chmodded to 0700; client falls back in-process.
        var sharedModeDir = NewShortSocketDir("mode755");
#pragma warning disable CA1416
        const UnixFileMode Mode755 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        Directory.CreateDirectory(sharedModeDir);
        File.SetUnixFileMode(sharedModeDir, Mode755);
        var env755 = new Dictionary<string, string> { [SessionEndpoint.SessionDirEnvVar] = sharedModeDir };
        var res755 = RunCliProcessWithEnv(dir, NewSessionId("mode755"), env755, timeoutMs: 30_000, "check", "--explain");
        Assert.True(res755.ExitCode == 0, res755.StdOut + res755.StdErr);
        Assert.Contains("Session: direct (in-process)", res755.StdOut, StringComparison.Ordinal);
        Assert.Equal(Mode755, File.GetUnixFileMode(sharedModeDir));
#pragma warning restore CA1416
    }

    [Fact]
    public void RelativeSessionDirectory_ResolvesConsistentlyBetweenClientAndDaemon()
    {
        var dir = CreateShippingProject("rel-dir");
        var sessionId = NewSessionId("rel-dir");
        // Run from a short base directory so the relative session folder stays under Unix sun_path limit.
        var shortBase = NewShortSocketDir("relb");
        Directory.CreateDirectory(shortBase);
        var projectDir = Path.Combine(shortBase, "p");
        Directory.CreateDirectory(projectDir);
        foreach (var file in Directory.GetFiles(dir))
            File.Copy(file, Path.Combine(projectDir, Path.GetFileName(file)));

        var env = new Dictionary<string, string> { [SessionEndpoint.SessionDirEnvVar] = "sdir" };
        var res = RunCliProcessWithEnv(projectDir, sessionId, env, timeoutMs: 30_000, "check", "--explain");
        Assert.True(res.ExitCode == 0, res.StdOut + res.StdErr);
        Assert.Contains("Session: warm (pid ", res.StdOut, StringComparison.Ordinal);

        var status = RunCliProcessWithEnv(projectDir, sessionId, env, timeoutMs: 10_000, "session", "status");
        Assert.Contains("running (pid ", status.StdOut, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(projectDir, "sdir", "sdir")));

        RunCliProcessWithEnv(projectDir, sessionId, env, timeoutMs: 10_000, "session", "stop", "--all");

        // Relative XDG_RUNTIME_DIR on Unix must also resolve consistently between client and daemon.
        if (!OperatingSystem.IsWindows())
        {
            var xdgDir = Path.Combine(projectDir, "xdg");
            Directory.CreateDirectory(xdgDir);
            var xdgEnv = new Dictionary<string, string> { ["XDG_RUNTIME_DIR"] = "xdg" };
            var xdgSid = NewSessionId("rel-xdg");
            var xdgRes = RunCliProcessWithEnv(projectDir, xdgSid, xdgEnv, timeoutMs: 30_000, "check", "--explain");
            Assert.True(xdgRes.ExitCode == 0, xdgRes.StdOut + xdgRes.StdErr);
            Assert.Contains("Session: warm (pid ", xdgRes.StdOut, StringComparison.Ordinal);
            var xdgStatus = RunCliProcessWithEnv(projectDir, xdgSid, xdgEnv, timeoutMs: 10_000, "session", "status");
            Assert.Contains("running (pid ", xdgStatus.StdOut, StringComparison.Ordinal);
            RunCliProcessWithEnv(projectDir, xdgSid, xdgEnv, timeoutMs: 10_000, "session", "stop", "--all");
        }
    }

    [Fact]
    public void DifferentCallerLocales_IsolateSessionsAndMatchDirectVerdicts()
    {
        if (OperatingSystem.IsWindows())
            return;

        var dir = Path.Combine(_root, "locale-iso-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "trulic.json"), """{"layout":"in-host"}""");
        File.WriteAllText(Path.Combine(dir, "Rates.trulic"), """
            extern module Demo.Rates impl "Rates.impl.cs"

            public extern FormatHalf(n: Integer): String
              because "format decimal with current culture"
              verify "half" {
                (1) == "1.5"
              }
            """);
        var implPath = Path.Combine(dir, "Rates.impl.cs");
        File.WriteAllText(implPath, """
            namespace Demo.Rates;
            public static partial class RatesFunctions
            {
                private static partial string FormatHalf__Impl(long n) => (n + 0.5m).ToString();
            }
            """);

        var sessionId = NewSessionId("locale-iso");
        var enEnv = new Dictionary<string, string> { ["LANG"] = "en_US.UTF-8", ["LC_ALL"] = "en_US.UTF-8" };
        var svEnv = new Dictionary<string, string> { ["LANG"] = "sv_SE.UTF-8", ["LC_ALL"] = "sv_SE.UTF-8" };
        var svDirectEnv = new Dictionary<string, string>(svEnv) { [SessionEndpoint.NoSessionEnvVar] = "1" };

        // Start warm session in en_US.UTF-8 (passes: "1.5" == "1.5").
        var enWarm = RunCliProcessWithEnv(dir, sessionId, enEnv, timeoutMs: 30_000, "check", "--explain");
        Assert.True(enWarm.ExitCode == 0, enWarm.StdOut + enWarm.StdErr);
        var enPid = ExtractPid(enWarm.StdOut);

        // Run fresh under sv_SE.UTF-8 with the same TRULIC_SESSION_ID (keeps 0.5m so en_US passes and sv_SE formats "1,5" and fails).
        var svDirect = RunCliProcessWithEnv(dir, sessionId, svDirectEnv, timeoutMs: 30_000, "check", "--fresh");
        var svWarm = RunCliProcessWithEnv(dir, sessionId, svEnv, timeoutMs: 30_000, "check", "--fresh", "--explain");
        Assert.Equal(svDirect.ExitCode, svWarm.ExitCode);
        if (svDirect.ExitCode != 0)
        {
            // Confirm en_US still passes while sv_SE fails on a separate daemon PID.
            var enRecheck = RunCliProcessWithEnv(dir, sessionId, enEnv, timeoutMs: 30_000, "check", "--fresh", "--explain");
            Assert.Equal(0, enRecheck.ExitCode);
            Assert.Equal(enPid, ExtractPid(enRecheck.StdOut));
            Assert.NotEqual(enPid, ExtractPid(svWarm.StdOut));
        }

        RunCliProcessWithEnv(dir, sessionId, enEnv, timeoutMs: 10_000, "session", "stop", "--all");
        RunCliProcessWithEnv(dir, sessionId, svEnv, timeoutMs: 10_000, "session", "stop", "--all");
    }

    [Fact]
    public void GitHubActions_BypassesWarmDaemon_AndPreservesAnnotations()
    {
        var dir = CreateShippingProject("gha-bypass");
        var sessionId = NewSessionId("gha-bypass");

        // Start a normal warm daemon first (without GITHUB_ACTIONS).
        Assert.Equal(0, RunCliProcess(dir, sessionId, args: ["check"]).ExitCode);

        // Introduce a source error and run with GITHUB_ACTIONS=true.
        var shippingPath = Path.Combine(dir, "Shipping.trulic");
        File.WriteAllText(shippingPath, File.ReadAllText(shippingPath).Replace("return 490", "return \"wrong\"", StringComparison.Ordinal));

        var ghaEnv = new Dictionary<string, string>
        {
            ["GITHUB_ACTIONS"] = "true",
            ["GITHUB_WORKSPACE"] = dir,
        };
        var res = RunCliProcessWithEnv(dir, sessionId, ghaEnv, timeoutMs: 30_000, "check");
        Assert.Equal(1, res.ExitCode);
        Assert.Contains("::error ", res.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancelledNonCooperativeRequest_TriggersDaemonExitAfterGracePeriod()
    {
        var dir = CreateShippingProject("hang-cancel");
        var socketDir = NewShortSocketDir("hang");
        var endpoint = CreateTestEndpoint(socketDir, "hang");

        using var entered = new ManualResetEventSlim(false);
        using var unblockWorker = new ManualResetEventSlim(false);
        using var forcedExitTriggered = new ManualResetEventSlim(false);

        var engine = new CheckSessionEngine
        {
            DefaultBeforeExecuteHook = (_, _) =>
            {
                // Deliberately ignore the CancellationToken to simulate a non-cooperative extern loop.
                entered.Set();
                unblockWorker.Wait(TimeSpan.FromSeconds(10));
            },
        };

        await using var daemon = new CheckSessionDaemon(
            endpoint,
            engine,
            idleTimeoutSeconds: 60,
            trimIdleSeconds: 60,
            cancelGracePeriod: TimeSpan.FromMilliseconds(200),
            onNonCooperativeCancelTimeout: () => forcedExitTriggered.Set());
        var daemonTask = Task.Run(() => daemon.RunAsync());

        Assert.True(await WaitForDaemonReadyAsync(endpoint, dir), "Daemon did not become ready.");

        using var clientCts = new CancellationTokenSource();
        var req = new SessionCheckRequest(
            dir,
            new ParsedCheckArgs([], false, null, null, false, false, Fresh: true, Explain: false, Verbose: false),
            120, false, true, false);
        var clientTask = CheckSessionClient.TrySendCheckAsync(endpoint, req, autoStart: false, clientCts.Token);

        // Wait deterministically until the daemon has entered execution, then cancel the client.
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "Check did not enter execution gate.");
        await clientCts.CancelAsync();

        var clientRes = await clientTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(clientRes);
        Assert.Equal(130, clientRes.ExitCode);

        // Because the worker ignores cancellation, the daemon must release its endpoint and trigger forced exit after 200ms.
        Assert.True(forcedExitTriggered.Wait(TimeSpan.FromSeconds(5)), "Daemon did not trigger forced exit after cancel grace period.");
        if (!OperatingSystem.IsWindows())
            Assert.False(File.Exists(endpoint.EndpointAddress), "Daemon did not remove its Unix socket before forced exit.");

        unblockWorker.Set();
        await daemonTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static SessionEndpoint CreateTestEndpoint(string socketDir, string tag)
    {
        var id = $"{tag}-{Guid.NewGuid().ToString("N")[..8]}";
        if (OperatingSystem.IsWindows())
        {
            return new SessionEndpoint(
                id,
                socketDir,
                $"trulic-session-test-{id}",
                Path.Combine(socketDir, $"s-{id}.spawn.lock"),
                Path.Combine(socketDir, $"s-{id}.daemon.lock"),
                IsUnixSocket: false);
        }

        return new SessionEndpoint(
            id,
            socketDir,
            Path.Combine(socketDir, $"s-{id}.sock"),
            Path.Combine(socketDir, $"s-{id}.spawn.lock"),
            Path.Combine(socketDir, $"s-{id}.daemon.lock"),
            IsUnixSocket: true);
    }

    private static async Task<bool> WaitForDaemonReadyAsync(SessionEndpoint endpoint, string workDir, TimeSpan? timeout = null)
    {
        var sw = Stopwatch.StartNew();
        var limit = timeout ?? TimeSpan.FromSeconds(5);
        while (sw.Elapsed < limit)
        {
            var status = await CheckSessionClient.TryQueryStatusAsync(endpoint, workDir, CancellationToken.None);
            if (status is not null)
                return true;
            await Task.Delay(25);
        }
        return false;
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
