using Trulic.Runtime;
using Policy = Trulic.BuildTools.MutationReportPolicy.MutationReportPolicyFunctions;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Trulic.BuildTools;

internal static class MutationReportAdapter
{
    internal static readonly string[] Analysis = ["analysis-binding", "analysis-a-b", "analysis-c-d", "analysis-e-h", "analysis-i-l", "analysis-in", "analysis-m", "analysis-n-r", "analysis-s-ty", "analysis-t", "analysis-u-z"];
    internal static readonly string[] Codegen = ["codegen-core-expression", "codegen-core-common", "codegen-core-a-d", "codegen-core-e-o", "codegen-core-p-z"];
    internal static readonly (string Shard, int Target)[] Targets = Analysis.Select(s => (s, 90)).Concat([("syntax", 90)]).Concat(Codegen.Select(s => (s, 85))).Concat([("codegen-docs", 70), ("formatting", 70), ("misc", 80)]).ToArray();
    internal static int ExpectedShards => Targets.Length;
    internal static readonly string[] Markers = ["mutation-score", "mutation-shards"];

    internal static int Run(string root, string baseline, string repository, string? summaryPath, TextWriter output)
    {
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "stryker-config.json")));
        var floorText = config.RootElement.GetProperty("stryker-config").GetProperty("thresholds").GetProperty("break").GetRawText();
        var floor = Rational.ParseExact(floorText);
        var totals = new Dictionary<string, int>(StringComparer.Ordinal);
        var shards = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        var files = 0;
        var reportCount = 0;
        var artifacts = new HashSet<string>(StringComparer.Ordinal);
        var invalid = new HashSet<string>(StringComparer.Ordinal);
        var shardRoot = Path.Combine(root, "shards");
        foreach (var path in Directory.Exists(shardRoot) ? Directory.GetFiles(shardRoot, "mutation-report.json", SearchOption.AllDirectories) : [])
        {
            reportCount++;
            var artifact = Path.GetRelativePath(shardRoot, path).Split(Path.DirectorySeparatorChar)[0];
            artifacts.Add(artifact);
            var shard = artifact.StartsWith("mutation-report-", StringComparison.Ordinal) ? artifact[16..] : artifact;
            JsonDocument data;
            try { data = JsonDocument.Parse(File.ReadAllText(path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { invalid.Add(shard); continue; }
            using (data)
            {
                if (!shards.TryGetValue(shard, out var counts)) shards[shard] = counts = new(StringComparer.Ordinal);
                if (!TryRead(data.RootElement, out var reportFiles, out var statuses)) { invalid.Add(shard); continue; }
                files += reportFiles;
                foreach (var status in statuses)
                {
                    totals[status] = totals.GetValueOrDefault(status) + 1;
                    counts[status] = counts.GetValueOrDefault(status) + 1;
                }
            }
        }
        static int Count(Dictionary<string, int> counts, Func<string, bool> include) => counts.Where(p => include(p.Key)).Sum(p => p.Value);
        static Rational? Score(Dictionary<string, int> counts)
        {
            var score = Policy.Score(Count(counts, Policy.Detected), Count(counts, Policy.Scored));
            return score.IsSome ? score.Value : null;
        }
        static string F(Rational value, string format) => Policy.SummaryPercentage(value).ToDecimalExact().ToString(format, CultureInfo.InvariantCulture);
        static string Fmt(Rational? value) => value.HasValue ? Policy.WholePercentage(value.Value).ToDecimalExact().ToString("0", CultureInfo.InvariantCulture) + "%" : "—";
        var shardCount = shards.Count(p => Policy.ReportComplete(!invalid.Contains(p.Key) && p.Value.Keys.All(Policy.Complete), Count(p.Value, Policy.Scored)));
        var detected = Count(totals, Policy.Detected);
        var scored = Count(totals, Policy.Scored);
        var score = Score(totals);
        var readmePath = Path.Combine(root, "README.md");
        var readme = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(readmePath)).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var markers = Markers;
        static string Pattern(string m) => $"(<!-- {m}:start -->).*?(<!-- {m}:end -->)";
        var spans = new Dictionary<string, Match>(StringComparer.Ordinal);
        foreach (var m in markers)
        {
            var match = Regex.Match(readme, Pattern(m), RegexOptions.Singleline);
            if (Policy.MarkerValid(match.Success, Regex.Count(readme, Regex.Escape($"<!-- {m}:start -->")), Regex.Count(readme, Regex.Escape($"<!-- {m}:end -->")))) spans[m] = match;
        }
        var absent = markers.Where(m => !spans.ContainsKey(m) || spans.Any(o => o.Key != m && Policy.Overlaps(spans[m].Index, spans[m].Index + spans[m].Length, o.Value.Index, o.Value.Index + o.Value.Length))).ToArray();
        var faults = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!Policy.MatrixComplete(baseline)) faults["matrix-result"] = $"the shard matrix finished as '{(baseline.Length == 0 ? "unknown" : baseline)}', not success";
        if (!Policy.ShardsComplete(shardCount, ExpectedShards, reportCount, artifacts.SetEquals(Targets.Select(t => "mutation-report-" + t.Shard)))) faults["shard-reports"] = shardCount < ExpectedShards ? $"only {shardCount}/{ExpectedShards} shards produced a scored report" : reportCount != ExpectedShards ? $"{reportCount} reports were found for {ExpectedShards} expected shards" : "artifact names do not match the expected shard population";
        if (!Policy.HasScore(scored)) faults["scored-mutants"] = "no shard produced a scored mutant at all (e.g. an Actions billing/runner outage)";
        if (!Policy.MarkersComplete(absent.Length)) faults["readme-markers"] = "this run cannot write through the " + string.Join(", ", absent) + " markers — each opens no block of its own, carries a half more than once, or its block runs through another's, so there is nowhere to publish to";
        if (Policy.FloorFault(faults.Count, score ?? 0, floor)) faults["score-floor"] = $"the complete score {F(score!.Value, "F2")}% is below the {floorText}% compiler floor";
        var lines = new List<string> { "# Mutation baseline (aggregated, unit suite)", "" };
        lines.Add(score.HasValue ? $"**Score: {F(score.Value, "F2")}%**  ({detected} detected / {scored} scored mutants, {files} files, {shardCount}/{ExpectedShards} shards)" : "**No scored mutants found** across shards — every shard failed or produced no report (e.g. an Actions billing/runner outage).");
        if (faults.TryGetValue("score-floor", out var floorFault)) lines.AddRange(["", "**Threshold failure — not published:** " + floorFault + "."]);
        else if (faults.Count > 0) lines.AddRange(["", "**Incomplete run — not published:** " + string.Join("; ", faults.Values) + "."]);
        lines.AddRange(["", "| Status | Count |", "|---|---|"]);
        lines.AddRange(totals.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"| {p.Key} | {p.Value} |"));
        var summary = string.Join("\n", lines) + "\n";
        if (!string.IsNullOrEmpty(summaryPath)) File.AppendAllText(summaryPath, summary.Replace("\n", Environment.NewLine, StringComparison.Ordinal));
        output.Write(summary.Replace("\n", Environment.NewLine, StringComparison.Ordinal));
        output.WriteLine();
        if (Policy.MayWrite(faults.Count))
        {
            var sc = score!.Value;
            var color = Policy.Badge(sc);
            var pct = BadgePercentage(sc);
            var badge = $"[![Mutation score](https://img.shields.io/badge/mutation-{pct}%25-{color})](https://github.com/{repository}/actions/workflows/mutation.yml)";
            var core = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var sh in Analysis.Concat(["syntax"]).Concat(Codegen))
                foreach (var p in shards.GetValueOrDefault(sh) ?? []) core[p.Key] = core.GetValueOrDefault(p.Key) + p.Value;
            var header = $"**All shards: {Fmt(score)} (floor {floorText}%)** · **Semantic core (analysis + syntax + codegen-core): {Fmt(Score(core))}**";
            var rows = new List<string> { "| Shard | Score | Target | |", "|---|---|---:|:--:|" };
            foreach (var (sh, target) in Targets)
            {
                var value = Score(shards.GetValueOrDefault(sh) ?? []);
                var status = value is null ? "" : Policy.TargetMet(value.Value, target) ? "🟢" : "🔴";
                rows.Add($"| `{sh}` | {Fmt(value)} | {target}% | {status} |");
            }
            var table = header + "\n\n" + string.Join("\n", rows);
            foreach (var (marker, payload) in new[] { (markers[0], badge), (markers[1], table) })
                readme = new Regex(Pattern(marker), RegexOptions.Singleline).Replace(readme, m => m.Groups[1].Value + "\n" + payload + "\n" + m.Groups[2].Value, 1);
            File.WriteAllText(readmePath, readme.Replace("\n", Environment.NewLine, StringComparison.Ordinal));
        }
        foreach (var (mode, detail) in faults)
            output.WriteLine(mode == "score-floor" ? $"::error::The mutation baseline failed its score floor [{mode}]: {detail}. The README badge still shows the last accepted score. Triage surviving mutants and the tests that judge them." : $"::error::The mutation baseline is incomplete [{mode}]: {detail}. The README badge still shows the last accepted score. Check runner/billing status and the shard logs.");
        return faults.Count > 0 ? 1 : 0;
    }
    internal static string BadgePercentage(Rational score) =>
        Policy.BadgePercentage(score).ToDecimalExact().ToString("F1", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');

    internal static bool TryRead(JsonElement root, out int files, out List<string> statuses)
    {
        files = 0;
        statuses = [];
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("files", out var entries) || entries.ValueKind != JsonValueKind.Object) return false;
        foreach (var entry in entries.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object || !entry.Value.TryGetProperty("mutants", out var mutants) || mutants.ValueKind != JsonValueKind.Array) return false;
            files++;
            foreach (var mutant in mutants.EnumerateArray())
            {
                if (mutant.ValueKind != JsonValueKind.Object || !mutant.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String) return false;
                statuses.Add(status.GetString()!);
            }
        }
        return true;
    }

    internal static int Runtime(string root, TextWriter errors)
    {
        var folder = Path.Combine(root, "StrykerOutput");
        var reports = Directory.Exists(folder) ? Directory.GetFiles(folder, "mutation-report.json", SearchOption.AllDirectories).Where(p => Path.GetFileName(Path.GetDirectoryName(p)) == "reports").ToArray() : [];
        if (reports.Length != 1) return Refuse($"Expected one Runtime mutation report, found {reports.Length}");
        List<string> statuses;
        try
        {
            using var data = JsonDocument.Parse(File.ReadAllText(reports[0]));
            if (!TryRead(data.RootElement, out _, out statuses)) return Refuse("The Runtime mutation report is malformed: invalid report shape");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Refuse("The Runtime mutation report is malformed: invalid JSON or unreadable file");
        }
        var reason = Policy.ReportFault(statuses.All(Policy.Complete), statuses.Count, statuses.Count(Policy.Scored));
        return reason switch
        {
            "empty" => Refuse("The Runtime mutation report contains no mutants"),
            "incomplete" => Refuse("The Runtime mutation report contains incomplete statuses: [" + string.Join(", ", statuses.Where(s => !Policy.Complete(s)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(s => "'" + s + "'")) + "]"),
            "unscored" => Refuse("The Runtime mutation report contains no scored mutants"),
            "" => 0,
            _ => throw new InvalidOperationException(reason),
        };
        int Refuse(string message) { errors.WriteLine(message); return 1; }
    }

}
