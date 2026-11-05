using System.Text.Json;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests;

public sealed class RunnerHistoryRootTests : IDisposable
{
    public enum Route { Directory, Files, Parsed, Queries }
    public enum History { Missing, Valid, Malformed, Stale }
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-root-sink-" + Guid.NewGuid().ToString("N"));
    private const string Lib = "module Gate.Lib\npure Clamp(n: Integer): Integer verify \"own\" { (5) == 5 } {\n if (n < 0) { return 0; }\n if (n > 100) { return 100; }\n return n;\n}";
    private const string App = "module Gate.App\nimport Gate.Lib { Clamp }\npure Price(n: Integer): Integer verify \"price\" { (-3) == 0 } { return Clamp(n); }";
    private const string Proof = "module Gate.Proof\npure Identity(n: Integer): Integer verify \"own\" { (1) == 1 } verify \"law\" forall (n) { (n) == n } { return n; }";
    public static IEnumerable<object[]> Cells =>
        from route in Enum.GetValues<Route>()
        from root in new[] { false, true }
        from sink in new[] { false, true }
        from history in Enum.GetValues<History>()
        where route switch { Route.Directory or Route.Files => !sink, Route.Queries => sink && !root, _ => true }
        select new object[] { route, root, sink, history };

    [Theory]
    [MemberData(nameof(Cells))]
    public void OnlyExplicitRootPersistsHistory_QuerySinkBypassesOnlyProofCache(Route route, bool root, bool sink, History history)
    {
        Assert.Equal(36, Cells.Count());
        Assert.Equal(new[] { 8, 8, 16, 4 }, Enum.GetValues<Route>().Select(r => Cells.Count(c => (Route)c[0] == r)));
        Assert.Equal(new[] { "Directory", "Files", "Parsed", "Queries" }, Enum.GetNames<Route>());
        Assert.Equal(new[] { "Missing", "Valid", "Malformed", "Stale" }, Enum.GetNames<History>());
        var paths = WriteSources();
        if (history != History.Missing)
        {
            var seed = VerifyRunner.RunFiles(paths, cacheRoot: _root);
            Assert.All(seed.Results, r => Assert.Equal(VerificationState.Verified, r.State));
            var entry = Assert.Single(ProofCache.LoadAllEntries(_root));
            var cache = ProofCache.ForRoot(_root);
            cache.PutClaim("Gate.Proof", entry.ClaimKey, entry.Claim with { State = VerificationState.Failed, Message = "cached sentinel" });
            cache.Flush();
            var historyPath = Path.Combine(_root, ".trulic", "caller-context.json");
            if (history == History.Malformed) File.WriteAllText(historyPath, "{");
            if (history == History.Stale)
            {
                var snapshot = JsonSerializer.Deserialize<CallerContext.Snapshot>(File.ReadAllText(historyPath))!;
                File.WriteAllText(historyPath, JsonSerializer.Serialize(snapshot with { Version = "stale fixture" }));
            }
        }
        var before = Disk();
        var proofTimes = ProofTimes();
        File.WriteAllText(paths[1], App.Replace("(-3) == 0", "(500) == 100", StringComparison.Ordinal));
        var parsed = Parse(paths);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze(parsed.Select(s => s.Module!).ToList()).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var queries = new List<VerifiedProofQuery>();
        var run = route switch
        {
            Route.Directory => VerifyRunner.Run(_root, root ? _root : null),
            Route.Files => VerifyRunner.RunFiles(paths, root ? _root : null, configDirectory: _root),
            Route.Parsed => VerifyRunner.RunParsed(parsed, root ? _root : null, null, _root, sink ? queries.Add : null, CancellationToken.None),
            _ => VerifyRunner.RunWithProofQueries(paths, null, _root, queries.Add, CancellationToken.None),
        };
        var expected = "Clamp: then branch of `if (n < 0)` (line 3) is reached by no verify row"
            + (root && history == History.Valid ? ". Previously reached through Gate.App.Price: Price \"price\" row at 3:50" : "");
        var finding = Assert.Single(run.Diagnostics, d => d.Code == "TRULIC3005");
        Assert.Equal(new[] { expected + ". The inputs (n = -1000) reach it: `trulic compile fix` adds the row `(-1000) == ___`, and the expected value is yours to state" }, run.Diagnostics.Select(d => d.Message));
        Assert.Equal(new[] { new Trulic.Verification.Coverage.OutcomeKey(3, 2, Trulic.Compiler.CodeGen.BranchSiteKind.If, 1) }, run.UntakenOutcomes["Gate.Lib.Clamp"]);
        var claim = Assert.Single(run.Results, r => r.EntryName == "forall_Identity_law");
        Assert.Equal(4, run.Results.Count);
        Assert.All(run.Results.Where(r => r != claim), r => Assert.Equal(VerificationState.Verified, r.State));
        Assert.Equal(root && history != History.Missing && !sink ? VerificationState.Failed : VerificationState.Verified, claim.State);
        Assert.Equal(root && history != History.Missing && !sink ? "cached sentinel" : null, claim.Message);
        Assert.Equal(sink ? 1 : 0, queries.Count);
        foreach (var query in queries)
        {
            Assert.Equal(("Gate.Proof", "Identity", "law"), (query.ModuleName, query.FunctionName, query.ProofName));
            Assert.NotEqual(0UL, query.ClaimKey);
            using var context = new Context();
            using var solver = context.MkSolver();
            solver.FromString(query.SmtQuery);
            Assert.Equal(Status.UNSATISFIABLE, solver.Check());
        }
        if (!root) Assert.Equal(before, Disk());
        else
        {
            var snapshot = JsonSerializer.Deserialize<CallerContext.Snapshot>(File.ReadAllText(Path.Combine(_root, ".trulic", "caller-context.json")))!;
            Assert.Equal(1, snapshot.Format);
            Assert.Equal(TrulicVersion.ProofCacheKey, snapshot.Version);
            Assert.Equal(history == History.Valid ? 2 : 1, snapshot.Entries.Length);
            Assert.All(snapshot.Entries, e => Assert.Equal("Gate.Lib.Clamp", e.Target));
            if (sink)
            {
                Assert.Equal(before.Where(p => p.Key.StartsWith("proof-cache/", StringComparison.Ordinal)), Disk().Where(p => p.Key.StartsWith("proof-cache/", StringComparison.Ordinal)));
                Assert.Equal(proofTimes, ProofTimes());
            }
            else Assert.Single(Directory.GetFiles(Path.Combine(_root, ".trulic", "proof-cache"), "*.json"));
        }
    }

    [Theory]
    [InlineData("analyze", false)]
    [InlineData("analyze", true)]
    [InlineData("error", false)]
    [InlineData("error", true)]
    [InlineData("cancel-before", false)]
    [InlineData("cancel-before", true)]
    [InlineData("cancel-sink", true)]
    [InlineData("throw-sink", true)]
    public void IncompleteRun_DoesNotReplaceEitherDiskSnapshot(string stop, bool sink)
    {
        var paths = WriteSources();
        VerifyRunner.RunFiles(paths, cacheRoot: _root);
        var before = Disk();
        File.WriteAllText(paths[1], stop == "error" ? "module Broken\npure F(n: Missing): Integer { return n; }" : App.Replace("(-3) == 0", "(500) == 100", StringComparison.Ordinal));
        using var cancellation = new CancellationTokenSource();
        if (stop == "cancel-before") cancellation.Cancel();
        var captured = 0;
        void Query(VerifiedProofQuery query)
        {
            captured++;
            if (stop == "cancel-sink") cancellation.Cancel();
            if (stop == "throw-sink") throw new InvalidOperationException("sink fixture");
        }
        VerifyRun Run() => VerifyRunner.RunParsed(Parse(paths), _root, null, _root, sink ? Query : null, cancellation.Token, execute: stop != "analyze");
        if (stop.StartsWith("cancel", StringComparison.Ordinal)) Assert.ThrowsAny<OperationCanceledException>(() => Run());
        else if (stop == "throw-sink") Assert.Equal("sink fixture", Assert.Throws<InvalidOperationException>(() => Run()).Message);
        else
        {
            var run = Run();
            Assert.Empty(run.Results);
            Assert.Equal(stop == "error", run.Diagnostics.Any(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error));
        }
        Assert.Equal(stop is "cancel-sink" or "throw-sink" ? 1 : 0, captured);
        Assert.Equal(before, Disk());
    }

    private string[] WriteSources()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
        var paths = new[] { "lib.trulic", "app.trulic", "proof.trulic" }.Select(n => Path.Combine(_root, n)).ToArray();
        foreach (var pair in paths.Zip(new[] { Lib, App, Proof })) File.WriteAllText(pair.First, pair.Second);
        return paths;
    }
    private static ParsedSource[] Parse(string[] paths) => [.. paths.Select(path =>
    {
        var parsed = TrulicParser.TryParse(File.ReadAllText(path));
        return new ParsedSource(path, parsed.Module, parsed.Diagnostics);
    })];
    private KeyValuePair<string, string>[] Disk()
    {
        var path = Path.Combine(_root, ".trulic");
        return Directory.Exists(path) ? [.. Directory.GetFiles(path, "*", SearchOption.AllDirectories)
            .Select(f => KeyValuePair.Create(Path.GetRelativePath(path, f).Replace('\\', '/'), File.ReadAllText(f))).OrderBy(p => p.Key, StringComparer.Ordinal)] : [];
    }
    private KeyValuePair<string, long>[] ProofTimes() => Directory.Exists(Path.Combine(_root, ".trulic", "proof-cache"))
        ? [.. Directory.GetFiles(Path.Combine(_root, ".trulic", "proof-cache"), "*.json").Order(StringComparer.Ordinal).Select(f => KeyValuePair.Create(f, File.GetLastWriteTimeUtc(f).Ticks))] : [];
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); GC.SuppressFinalize(this); }
}
