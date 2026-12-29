using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using Trulic.Verification;
using Trulic.Verification.Coverage;
using Trulic.Cli.ProofChecking;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Cli.Commands;
using Trulic.Compiler.Config;
using Xunit;
using Trulic.Compiler.Lowering;

namespace Trulic.Cli.Tests;

public sealed class CallerProvenanceTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions ArtifactJson = new() { WriteIndented = true };
    [Fact]
    public async Task SeparateProcesses_RetainFormerRows_AndFixOnlyTheCallee()
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-provenance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "trulic.json"), "{}");
            const string lib = "module Gate.Lib\npure Clamp(n: Integer): Integer\n{\n if (n < 0) { return 0 }\n if (n > 100) { return 100 }\n return n\n\n verify \"own\" { (5) == 5 }\n}\n";
            const string app = "module Gate.App\nimport Gate.Lib { Clamp }\npure Price(n: Integer): Integer\n{\n return Clamp(n)\n\n verify \"price\" { (-3) == 0 }\n}\n";
            var libPath = Path.Combine(root, "lib.trulic");
            var appPath = Path.Combine(root, "app.trulic");
            File.WriteAllText(libPath, lib);
            File.WriteAllText(appPath, app);
            var before = await RunAsync(root, "compile");
            Assert.Equal(1, before.Exit);
            AssertClampHighMessage(Assert.Single(Messages(before.Output)));
            var edited = app.Replace("(-3) == 0", "(500) == 100", StringComparison.Ordinal);
            File.WriteAllText(appPath, edited);
            string? lowWitness = null;
            for (var i = 0; i < 2; i++)
            {
                var after = await RunAsync(root, "compile");
                Assert.Equal(1, after.Exit);
                var message = Assert.Single(Messages(after.Output));
                var witness = AssertClampLowMessage(message, "Previously reached through Gate.App.Price: Price \"price\" row at 7:19. ");
                if (lowWitness is { } prev) Assert.Equal(prev, witness);
                lowWitness = witness;
                Assert.Equal(lib, File.ReadAllText(libPath));
            }
            var fixedRun = await RunAsync(root, "compile", "fix");
            Assert.Equal(0, fixedRun.Exit);
            Assert.Equal(Trulic.Compiler.Formatting.Formatter.Format(edited).Output, File.ReadAllText(appPath));
            Assert.Equal(Trulic.Compiler.Formatting.Formatter.Format(lib.Replace("(5) == 5", $"(5) == 5\n({lowWitness}) == ___", StringComparison.Ordinal)).Output,
                File.ReadAllText(libPath));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    internal static async Task VerifyProofReportHistoryAcrossProcessesAsync(bool proofs, bool existingHistory)
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-proof-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "trulic.json"), "{}");
            const string lib = "module Gate.Lib\npure Clamp(n: Integer): Integer\n{\n if (n < 0) { return 0 }\n if (n > 100) { return 100 }\n return n\n\n verify \"own\" { (5) == 5 }\n}\n";
            const string app = "module Gate.App\nimport Gate.Lib { Clamp }\npure Price(n: Integer): Integer\n{\n return Clamp(n)\n\n verify \"price\" { (-3) == 0 }\n}\n";
            const string proof = "module Gate.Proof\npure Identity(n: Integer): Integer\n{\n return n\n\n verify \"own\" { (1) == 1 }\n verify \"law\" forall (n) { (n) == n }\n}\n";
            var libPath = Path.Combine(root, "lib.trulic");
            var appPath = Path.Combine(root, "app.trulic");
            File.WriteAllText(libPath, lib);
            File.WriteAllText(appPath, app);
            File.WriteAllText(Path.Combine(root, "proof.trulic"), proof);
            var historyPath = Path.Combine(root, ".trulic", "caller-context.json");
            var output = Path.Combine(root, "proofs");
            if (existingHistory) Assert.Equal(1, (await RunAsync(root, "compile")).Exit);
            var cacheBefore = ProofFiles(root);
            Dictionary<string, string>? firstArtifacts = null;
            ulong? hash = null;
            async Task CheckAsync(Action<string> assertMessage)
            {
                if (Directory.Exists(output)) Directory.Delete(output, recursive: true);
                var run = await RunAsync(root, proofs ? ["compile", "--report", "proofs=" + output] : ["compile"]);
                Assert.Equal(1, run.Exit);
                assertMessage(Assert.Single(Messages(run.Output)));
                Assert.Equal(lib, File.ReadAllText(libPath));
                if (proofs)
                {
                    var manifest = ProofArtifactCommandTests.ReadCurrent(output, "failed");
                    var directory = Assert.Single(ProofArtifactCommandTests.ArtifactDirectories(output, manifest));
                    var artifacts = Directory.GetFiles(directory).ToDictionary(p => Path.GetFileName(p)!, File.ReadAllText, StringComparer.Ordinal);
                    Assert.Equal(new[] { "check-result.json", "proof.smt2", "query.smt2" }, artifacts.Keys.Order(StringComparer.Ordinal));
                    using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                    var checker = new ProofLogChecker(ProofWorkerProcessFactory.ForAssembly(typeof(CompileCommand).Assembly.Location));
                    Assert.Equal(ProofLogCheckStatus.Checked, (await checker.CheckAsync(
                        Path.Combine(directory, "query.smt2"), Path.Combine(directory, "proof.smt2"), deadline.Token, CancellationToken.None)).Status);
                    var expectedResult = JsonSerializer.Serialize(new { schemaVersion = "0.1", status = "Checked", module = "Gate.Proof",
                        function = "Identity", proof = "law", queryFile = "query.smt2", proofLogFile = "proof.smt2",
                        proofLogBytes = new FileInfo(Path.Combine(directory, "proof.smt2")).Length }, ArtifactJson) + Environment.NewLine;
                    Assert.Equal(expectedResult, artifacts["check-result.json"]);
                    if (firstArtifacts is null) firstArtifacts = artifacts;
                    else Assert.Equal(firstArtifacts.OrderBy(p => p.Key), artifacts.OrderBy(p => p.Key));
                    Assert.Equal(cacheBefore.OrderBy(p => p.Key), ProofFiles(root).OrderBy(p => p.Key));
                }
                else Assert.Single(ProofFiles(root));
            }
            await CheckAsync(AssertClampHighMessage);
            var cold = File.Exists(historyPath) ? File.ReadAllText(historyPath) : null;
            await CheckAsync(AssertClampHighMessage);
            var warm = File.Exists(historyPath) ? File.ReadAllText(historyPath) : null;
            var latest = app.Replace("Price", "Checkout", StringComparison.Ordinal).Replace("\"price\"", "\"checkout\"", StringComparison.Ordinal);
            File.WriteAllText(appPath, latest);
            await CheckAsync(AssertClampHighMessage);
            var renamed = File.Exists(historyPath) ? File.ReadAllText(historyPath) : null;
            var edited = latest.Replace("(-3) == 0", "(500) == 100", StringComparison.Ordinal);
            File.WriteAllText(appPath, edited);
            string? lowWitness = null;
            for (var i = 0; i < 2; i++)
            {
                await CheckAsync(m =>
                {
                    var witness = AssertClampLowMessage(m, "Previously reached through Gate.App.Checkout: Checkout \"checkout\" row at 7:22. ");
                    if (lowWitness is { } prev) Assert.Equal(prev, witness);
                    lowWitness = witness;
                });
                if (hash is null)
                {
                    hash = AssertHistoryText(cold!, null, "Gate.App.Price: Price \"price\" row at 7:19", false);
                    Assert.Equal(cold, warm);
                    AssertHistoryText(renamed!, hash, "Gate.App.Checkout: Checkout \"checkout\" row at 7:22", false);
                }
                AssertHistory(historyPath, hash, "Gate.App.Checkout: Checkout \"checkout\" row at 7:22", true);
            }
            Assert.Equal(0, (await RunAsync(root, "compile", "fix")).Exit);
            Assert.Equal(Trulic.Compiler.Formatting.Formatter.Format(edited).Output, File.ReadAllText(appPath));
            Assert.Equal(Trulic.Compiler.Formatting.Formatter.Format(lib.Replace("(5) == 5", $"(5) == 5\n({lowWitness}) == ___", StringComparison.Ordinal)).Output, File.ReadAllText(libPath));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static Dictionary<string, string> ProofFiles(string root)
    {
        var path = Path.Combine(root, ".trulic", "proof-cache");
        return Directory.Exists(path) ? Directory.GetFiles(path, "*.json").ToDictionary(p => Path.GetFileName(p)!, File.ReadAllText, StringComparer.Ordinal)! : [];
    }

    private static ulong AssertHistory(string path, ulong? previousHash, string caller, bool high)
        => AssertHistoryText(File.ReadAllText(path), previousHash, caller, high);

    private static ulong AssertHistoryText(string text, ulong? previousHash, string caller, bool high)
    {
        var snapshot = JsonSerializer.Deserialize<CallerContext.Snapshot>(text)!;
        var hash = snapshot.Entries[0].Hash;
        Assert.NotEqual(0UL, hash);
        if (previousHash is { } old) Assert.Equal(old, hash);
        var keys = high ? new[] { new OutcomeKey(4, 2, BranchSiteKind.If, 1), new OutcomeKey(5, 2, BranchSiteKind.If, 1) }
            : new[] { new OutcomeKey(4, 2, BranchSiteKind.If, 1) };
        var identity = new CallerContext.Caller(caller.Split(':')[0], caller);
        Assert.Equal(JsonSerializer.Serialize(new CallerContext.Snapshot(2, TrulicVersion.ProofCacheKey,
            [.. keys.Select(k => new CallerContext.Entry("Gate.Lib.Clamp", hash, k, [identity]))])), text);
        return hash;
    }

    private const string PresentationMessage = "ERR TRULIC3005 lib.trulic(5,13): Clamp: no verify row. Previously reached through Gate.App.Checkout: Checkout \"checkout\" row at 4:22.";

    public static IEnumerable<object[]> PresentationCells()
    {
        foreach (var color in new[] { false, true })
        foreach (var wrap in new[] { false, true })
        foreach (var state in new[] { "exact", "changed", "missing", "extra" })
            yield return [color, wrap, state];
    }

    [Theory]
    [MemberData(nameof(PresentationCells))]
    public void Messages_PresentationGrid(bool color, bool wrap, string state)
    {
        Assert.Equal(16, PresentationCells().Count());
        var expected = state switch
        {
            "exact" => new[] { PresentationMessage },
            "changed" => new[] { "ERR TRULIC3005 lib.trulic(5,13): Clamp: changed body." },
            "missing" => [],
            "extra" => new[] { PresentationMessage, "ERR TRULIC3005 other.trulic(7,9): Extra: no verify row." },
            _ => throw new ArgumentOutOfRangeException(nameof(state))
        };
        var raw = state switch
        {
            "exact" => "ERR TRULIC3005 lib.trulic(5,13): Clamp: no verify row. Previously reached through Gate.App.Checkout: Checkout \"checkout\" row at 4:22.",
            "changed" => "ERR TRULIC3005 lib.trulic(5,13): Clamp: changed body.",
            "missing" => "compile complete",
            "extra" => "ERR TRULIC3005 lib.trulic(5,13): Clamp: no verify row. Previously reached through Gate.App.Checkout: Checkout \"checkout\" row at 4:22.\n  excerpt\nERR TRULIC3005 other.trulic(7,9): Extra: no verify row.",
            _ => throw new ArgumentOutOfRangeException(nameof(state))
        };
        if (wrap) raw = raw.Replace(": ", ":\n", StringComparison.Ordinal);
        if (color) raw = raw.Replace("ERR TRULIC3005", "\u001b[38;5;9mERR TRULIC3005\u001b[0m", StringComparison.Ordinal);
        var output = "compile banner\n" + raw + "\n  source excerpt\n";
        Assert.Equal(expected, Messages(output));
        Assert.Equal(state == "exact", Messages(output).SequenceEqual(new[] { PresentationMessage }));
    }

    [Fact]
    public void Messages_PreservesNonSgrContent()
    {
        const string expected = "ERR TRULIC3005 file(1,1): keep \u001b[2K control.";
        Assert.Equal(new[] { expected }, Messages(expected + "\n  excerpt"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Messages_ActualProcessPresentation(bool color)
    {
        // On macOS the temporary folder is behind a link, and the child process names its folder past the link.
        var root = ProjectFolders.Canonical(Directory.CreateTempSubdirectory("trulic-presentation-").FullName);
        try
        {
            File.WriteAllText(Path.Combine(root, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(root, "lib.trulic"), "module Gate.Lib\npure Clamp(n: Integer): Integer\n{\n if (n < 0) { return 0 }\n return n\n\n verify \"own\" { (5) == 5 }\n}\n");
            var run = await RunWithPresentationAsync(root, color, "compile");
            Assert.Equal(1, run.Exit);
            output.WriteLine(JsonSerializer.Serialize(new { color, run.Exit, run.Output }));
            Assert.Equal(color, run.Output.Contains("\u001b[", StringComparison.Ordinal));
            var actualMessage = Assert.Single(Messages(run.Output));
            var witness = AssertClampLowMessage(actualMessage, "");
            var message = $"Clamp: then branch of `if (n < 0)` (line 4) is reached by no verify row. The inputs (n = {witness}) reach it: `trulic compile fix` adds the row `({witness}) == ___`, and the expected value is yours to state";
            // The colored run sets GITHUB_ACTIONS, so it also annotates the diagnostic, on one line.
            Assert.Equal(
                // GITHUB_WORKSPACE is the root's parent, so the file is named from there.
                color ? [$"::error file={Path.GetFileName(root)}/lib.trulic,line=4,col=13,title=TRULIC3005::" + message] : [],
                run.Output.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("::", StringComparison.Ordinal) && line.Contains("title=TRULIC3005::", StringComparison.Ordinal)));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void AssertClampHighMessage(string actual)
    {
        var prefix = Regex.Escape("ERR TRULIC3005 lib.trulic(5,15): Clamp: then branch of `if (n > 100)` (line 5) is reached by no verify row. ");
        var match = Regex.Match(actual, $@"^{prefix}The inputs \(n = (-?\d+)\) reach it: `trulic compile fix` adds the row `\(\1\) == ___`, and the expected value is yours to state$");
        Assert.True(match.Success, $"Unexpected diagnostic:\n{actual}");
        var value = long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(value > 100, $"Expected n > 100 witness, got {value}");
    }

    private static string AssertClampLowMessage(string actual, string previousClause)
    {
        var prefix = Regex.Escape($"ERR TRULIC3005 lib.trulic(4,13): Clamp: then branch of `if (n < 0)` (line 4) is reached by no verify row. {previousClause}");
        var match = Regex.Match(actual, $@"^{prefix}The inputs \(n = (-?\d+)\) reach it: `trulic compile fix` adds the row `\(\1\) == ___`, and the expected value is yours to state$");
        Assert.True(match.Success, $"Unexpected diagnostic:\n{actual}");
        var value = long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(value < 0, $"Expected n < 0 witness, got {value}");
        return match.Groups[1].Value;
    }

    private static string[] Messages(string output)
    {
        output = Regex.Replace(output, @"\x1B\[[0-9;]*m", "");
        var lines = output.ReplaceLineEndings("\n").Split('\n');
        return [.. lines.Select((line, i) => (line, i)).Where(p => p.line.TrimStart().StartsWith("ERR TRULIC3005", StringComparison.Ordinal))
            .Select(p => Regex.Replace(string.Join(" ", lines.Skip(p.i).TakeWhile((line, index) => index == 0 || line.Length > 0 && !line.StartsWith("  ", StringComparison.Ordinal) && !line.StartsWith('╭') && !line.StartsWith("::", StringComparison.Ordinal))), @"\s+", " ").Trim())];
    }

    private static async Task<(int Exit, string Output)> RunAsync(string root, params string[] args)
        => await RunWithPresentationAsync(root, null, args);

    private static async Task<(int Exit, string Output)> RunWithPresentationAsync(string root, bool? color, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        if (color is { } enabled)
        {
            start.Environment["GITHUB_ACTIONS"] = "true";
            start.Environment["GITHUB_WORKSPACE"] = Path.GetDirectoryName(root);
            start.Environment["CI"] = "true";
            start.Environment.Remove("NO_COLOR");
            if (!enabled)
            {
                start.Environment.Remove("GITHUB_ACTIONS");
                start.Environment.Remove("CI");
                start.Environment.Remove("FORCE_COLOR");
                start.Environment.Remove("CLICOLOR_FORCE");
                start.Environment["NO_COLOR"] = "1";
            }
        }
        start.ArgumentList.Add(typeof(CompileCommand).Assembly.Location);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await stdout + await stderr);
    }
}

public sealed class CallerProvenanceHistoryColdTests
{
    [Fact]
    public Task ProofReport_PreservesLatestHistoryAcrossProcesses_NoProofs_Cold() =>
        CallerProvenanceTests.VerifyProofReportHistoryAcrossProcessesAsync(proofs: false, existingHistory: false);
}

public sealed class CallerProvenanceHistoryWarmTests
{
    [Fact]
    public Task ProofReport_PreservesLatestHistoryAcrossProcesses_NoProofs_Warm() =>
        CallerProvenanceTests.VerifyProofReportHistoryAcrossProcessesAsync(proofs: false, existingHistory: true);
}

public sealed class CallerProvenanceHistoryProofsColdTests
{
    [Fact]
    public Task ProofReport_PreservesLatestHistoryAcrossProcesses_Proofs_Cold() =>
        CallerProvenanceTests.VerifyProofReportHistoryAcrossProcessesAsync(proofs: true, existingHistory: false);
}

public sealed class CallerProvenanceHistoryProofsWarmTests
{
    [Fact]
    public Task ProofReport_PreservesLatestHistoryAcrossProcesses_Proofs_Warm() =>
        CallerProvenanceTests.VerifyProofReportHistoryAcrossProcessesAsync(proofs: true, existingHistory: true);
}
