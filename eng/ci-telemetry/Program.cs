using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Build.Logging;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

if (args[0] == "--self-test") { Contracts.Run(); return; }
if (args[0] == "--compare")
{
    try
    {
        if (args.Length != 5 || args[3] != "0" || args[4] != "0")
            throw new InvalidDataException("Pair requires two successful command exits");
        var left = Trx.Read(args[1]);
        var right = Trx.Read(args[2]);
        const string cls = "Trulic.Compiler.Tests.E2E.CodeGenCompilationTests";
        var intended = new[] { "ShapeFieldNamedCompareTo_Compiles", "TypeAlias_Simple_Compiles" }
            .Select(method => $"{cls}|{method}|{cls}.{method}").ToArray();
        if (!left.Valid || !right.Valid || !left.AllPassed || !right.AllPassed || !left.Identities.SequenceEqual(intended) || !right.Identities.SequenceEqual(intended) || left.Outcomes != right.Outcomes)
            throw new InvalidDataException("Pair has inconsistent counters, identities or outcomes");
        Console.WriteLine($"Validated diagnostic pair: {left.Count} identical identities/outcomes; no full-suite inference");
        return;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine($"Invalid diagnostic pair: {error.Message}");
        Environment.ExitCode = 1;
    }
    return;
}
if (args[0] == "--finalize") { Retention.Write(args[1]); return; }
var root = args[0];
Directory.CreateDirectory(root);
var lines = new List<string> { "### CI telemetry", "Times overlap across tests, helpers, analyzers and parallel jobs. CPU below is GNU time's reaped-command scope; detached servers are visible only in resource snapshots.", "| Phase | wall s | user s | system s | exit |", "|---|---:|---:|---:|---:|" };
var phases = new List<object>();
foreach (var file in Directory.GetFiles(root, "step.*").Where(f => Path.GetFileName(f).Length == 13).Order(StringComparer.Ordinal))
{
    var values = File.ReadLines(file).Where(l => l.Contains('=')).Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
    string Get(string key) => values.GetValueOrDefault(key, "unknown");
    lines.Add($"| {Get("action")} ({Path.GetFileName(file)}) | {Get("wall_seconds")} | {Get("user_seconds")} | {Get("system_seconds")} | {Get("exit")} |");
    phases.Add(new { file = Path.GetFileName(file), values });
}
var reports = new List<Trx>();
foreach (var file in Directory.GetFiles(root, "*.trx", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
{
    try
    {
        var report = Trx.Read(file);
        reports.Add(report);
        lines.Add($"TRX `{Path.GetRelativePath(root, file)}`: {report.Count} rows; counters valid={report.Valid}; peak active rows={report.PeakConcurrency}; last class={report.LastClass} (span {report.LastClassSpanSeconds:F2}s); identity SHA256={report.Population}.");
    }
    catch (Exception error) { lines.Add($"TRX `{Path.GetFileName(file)}`: unknown ({error.GetType().Name})."); }
}
var analyzers = new List<string>();
foreach (var file in Directory.GetFiles(root, "*.binlog"))
{
    try
    {
        var source = new BinaryLogReplayEventSource();
        var messages = new List<string>();
        var projects = new Dictionary<int, string>();
        source.ProjectStarted += (_, e) => { if (e.BuildEventContext is not null) projects[e.BuildEventContext.ProjectContextId] = Path.GetFileName(e.ProjectFile) ?? "unknown"; };
        source.MessageRaised += (_, e) =>
        {
            var text = e.Message ?? "";
            if (text.Contains("Analyzer execution time", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Generator execution time", StringComparison.OrdinalIgnoreCase)
                || AnalyzerTiming.Seconds(text) >= 0)
                messages.Add($"{Path.GetFileName(file)} project={projects.GetValueOrDefault(e.BuildEventContext?.ProjectContextId ?? -1, "unknown")}: {text.Trim()}");
        };
        source.Replay(file);
        analyzers.AddRange(messages);
    }
    catch (Exception error) { analyzers.Add($"{Path.GetFileName(file)}: unknown ({error.GetType().Name})"); }
}
File.WriteAllLines(Path.Combine(root, "analyzers.txt"), analyzers);
lines.AddRange(analyzers.OrderByDescending(AnalyzerTiming.Seconds).Take(15).Select(s => $"- {s}"));
foreach (var file in Directory.GetFiles(root, "operations.*.tsv", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
{
    var operations = System.IO.File.ReadLines(file).Select(l => l.Split('\t')).Where(p => p.Length == 7).ToArray();
    foreach (var group in operations.GroupBy(p => p[0] + "/" + p[1]).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Take(10))
    {
        var allocations = group.Select(p => long.TryParse(p[6], out var value) && value >= 0 ? (long?)value : null).ToArray();
        lines.Add($"Helper {group.Key}: {group.Count()} observed invocations (32,768-record host cap), {group.Sum(p => double.Parse(p[5], CultureInfo.InvariantCulture)):F1} inclusive ms; known current-thread allocated bytes sum={allocations.Sum()}; unknown allocation rows={allocations.Count(v => v is null)}. Nested/parallel scopes overlap; sums are not exclusive totals.");
    }
}
foreach (var file in Directory.GetFiles(root, "*.resources"))
    lines.Add($"Resource `{Path.GetFileName(file)}`: {Resources.Describe(System.IO.File.ReadAllText(file))}");
var inventory = Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => new { file = Path.GetRelativePath(root, f).Replace('\\', '/'), bytes = new FileInfo(f).Length }).ToArray();
lines.Add($"Artifact inputs: {inventory.Length} files, {inventory.Sum(f => f.bytes)} bytes before pruning/upload. Upload/download action durations: unknown in this step; obtain completed job step timestamps from GitHub Jobs API.");
lines.Add("Environment: see environment.txt for actual revision, PR head, main/full versus PR/sampled, SDK/image/model/affinity. Raw .resources counters retain VM/shared-cgroup/process scopes; unknown is not zero. See trace-status for observed phase and profiler version.");
File.WriteAllText(Path.Combine(root, "summary.json"), JsonSerializer.Serialize(new { phases, reports, inventory }, new JsonSerializerOptions { WriteIndented = true }));
File.WriteAllLines(Path.Combine(root, "summary.md"), lines);
var summary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
if (!string.IsNullOrEmpty(summary)) File.AppendAllLines(summary, lines);

record Trx(string File, int Count, bool Valid, string Population, string Outcomes, int PeakConcurrency, string LastClass, bool AllPassed, double? LastClassSpanSeconds, [property: System.Text.Json.Serialization.JsonIgnore] string[] Identities)
{
    public static Trx Read(string file)
    {
        var doc = XDocument.Load(file);
        XNamespace ns = doc.Root!.Name.Namespace;
        var definitions = doc.Descendants(ns + "UnitTest").ToDictionary(e => (string)e.Attribute("id")!, e => e.Element(ns + "TestMethod")!);
        var rows = doc.Descendants(ns + "UnitTestResult").ToArray();
        string Identity(XElement row)
        {
            var method = definitions[(string)row.Attribute("testId")!];
            return $"{method.Attribute("className")?.Value}|{method.Attribute("name")?.Value}|{row.Attribute("testName")?.Value}";
        }
        var population = string.Join('\n', rows.Select(Identity).Order(StringComparer.Ordinal));
        var outcomes = string.Join('\n', rows.Select(r => Identity(r) + "|" + r.Attribute("outcome")!.Value).Order(StringComparer.Ordinal));
        var counters = doc.Descendants(ns + "Counters").Single();
        var mapping = new[] { "Passed", "Failed", "Error", "Timeout", "Aborted", "Inconclusive", "PassedButRunAborted", "NotRunnable", "NotExecuted", "Disconnected", "Warning", "Completed", "InProgress", "Pending" };
        var valid = rows.Length > 0 && rows.All(r => mapping.Contains((string?)r.Attribute("outcome")));
        foreach (var outcome in mapping)
        {
            var key = char.ToLowerInvariant(outcome[0]) + outcome[1..];
            valid &= int.TryParse((string?)counters.Attribute(key) ?? "0", out var count)
                && count == rows.Count(r => (string?)r.Attribute("outcome") == outcome);
        }
        valid &= (int?)counters.Attribute("total") == rows.Length;
        valid &= (int?)counters.Attribute("executed") == rows.Count(r => (string?)r.Attribute("outcome") != "NotExecuted");
        var unsuccessful = rows.Any(r => new[] { "Failed", "Error", "Timeout", "Aborted" }.Contains((string?)r.Attribute("outcome")));
        valid &= (string?)doc.Descendants(ns + "ResultSummary").Single().Attribute("outcome") == (unsuccessful ? "Failed" : "Completed");
        var events = rows.SelectMany(r => new[] { (Time: DateTimeOffset.Parse(r.Attribute("startTime")!.Value, CultureInfo.InvariantCulture), Delta: 1), (Time: DateTimeOffset.Parse(r.Attribute("endTime")!.Value, CultureInfo.InvariantCulture), Delta: -1) }).OrderBy(e => e.Time).ThenBy(e => e.Delta);
        var active = 0; var peak = 0;
        foreach (var e in events) { active += e.Delta; peak = Math.Max(peak, active); }
        var last = rows.OrderBy(r => DateTimeOffset.Parse(r.Attribute("endTime")!.Value, CultureInfo.InvariantCulture)).LastOrDefault();
        var lastClass = last is null ? "unknown" : definitions[(string)last.Attribute("testId")!].Attribute("className")!.Value;
        var tail = rows.Where(r => definitions[(string)r.Attribute("testId")!].Attribute("className")!.Value == lastClass).ToArray();
        double? span = tail.Length == 0 ? null : (tail.Max(r => DateTimeOffset.Parse(r.Attribute("endTime")!.Value, CultureInfo.InvariantCulture)) - tail.Min(r => DateTimeOffset.Parse(r.Attribute("startTime")!.Value, CultureInfo.InvariantCulture))).TotalSeconds;
        return new(Path.GetFullPath(file), rows.Length, valid, Hash(population), Hash(outcomes), peak, lastClass, rows.All(r => (string?)r.Attribute("outcome") == "Passed"), span, rows.Select(Identity).Order(StringComparer.Ordinal).ToArray());
    }
    static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

static class Contracts
{
    public static void Run()
    {
        var file = Path.GetTempFileName();
        try
        {
            const string fixture = "<TestRun><TestDefinitions><UnitTest id='a'><TestMethod className='C' name='M'/></UnitTest></TestDefinitions><Results><UnitTestResult testId='a' testName='row' outcome='Passed' startTime='2026-01-01T00:00:00Z' endTime='2026-01-01T00:00:01Z'/></Results><ResultSummary outcome='Completed'><Counters total='1' executed='1' passed='1' failed='0'/></ResultSummary></TestRun>";
            File.WriteAllText(file, fixture);
            var original = Trx.Read(file);
            if (!original.Valid || original.Count != 1 || original.PeakConcurrency != 1 || original.LastClass != "C" || original.LastClassSpanSeconds != 1) throw new Exception("Valid TRX rejected");
            File.WriteAllText(file, fixture.Replace("passed='1'", "passed='2'"));
            if (Trx.Read(file).Valid) throw new Exception("Counter drift accepted");
            File.WriteAllText(file, fixture.Replace("testName='row'", "testName='different'"));
            if (Trx.Read(file).Population == original.Population) throw new Exception("Identity drift invisible");
            File.WriteAllText(file, fixture.Replace("outcome='Passed'", "outcome='Unknown'"));
            if (Trx.Read(file).Valid) throw new Exception("Unknown outcome accepted");
            var states = new[] { "Passed", "Failed", "Error", "Timeout", "Aborted", "Inconclusive", "PassedButRunAborted", "NotRunnable", "NotExecuted", "Disconnected", "Warning", "Completed", "InProgress", "Pending" };
            foreach (var state in states)
            {
                var sample = XDocument.Parse(fixture);
                sample.Descendants("UnitTestResult").Single().SetAttributeValue("outcome", state);
                var counters = sample.Descendants("Counters").Single();
                counters.SetAttributeValue("passed", state == "Passed" ? "1" : "0");
                counters.SetAttributeValue(char.ToLowerInvariant(state[0]) + state[1..], "1");
                counters.SetAttributeValue("executed", state == "NotExecuted" ? "0" : "1");
                sample.Descendants("ResultSummary").Single().SetAttributeValue("outcome", new[] { "Failed", "Error", "Timeout", "Aborted" }.Contains(state) ? "Failed" : "Completed");
                sample.Save(file);
                var result = Trx.Read(file);
                if (!result.Valid || result.Count != 1 || result.AllPassed != (state == "Passed")) throw new Exception($"State mapping: {state}");
                counters.SetAttributeValue("total", "2");
                sample.Save(file);
                if (Trx.Read(file).Valid) throw new Exception($"State count drift: {state}");
            }
            if (AnalyzerTiming.Seconds("0.125   38   Example.Analyzer (CA0001)") != 0.125
                || AnalyzerTiming.Seconds("0.2.1-alpha.0.425") >= 0) throw new Exception("Analyzer row classification");
            Console.WriteLine("PASS: TRX counts, concurrency, tail, identity drift and unknown states");
        }
        finally { System.IO.File.Delete(file); }
    }
}

static class AnalyzerTiming
{
    public static double Seconds(string text)
    {
        var match = System.Text.RegularExpressions.Regex.Match(text, @"(?:^|: )\s*[<>]?(\d+(?:\.\d+)?)\s+[<>]?\d+(?:\.\d+)?%?\s+\S");
        return match.Success ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : -1;
    }
}
