using System.Text.Json;
using System.Text.Json.Nodes;

static class Retention
{
    public static void Write(string root)
    {
        var retained = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !new[] { "summary.md", "summary.json", "omitted.tsv" }.Contains(Path.GetRelativePath(root, f)))
            .Order(StringComparer.Ordinal).Select(f => new { file = Path.GetRelativePath(root, f).Replace('\\', '/'), bytes = new FileInfo(f).Length }).ToArray();
        var omittedPath = Path.Combine(root, "omitted.tsv");
        var omitted = File.Exists(omittedPath) ? File.ReadAllLines(omittedPath).Select(l => l.Split('\t', 2)).Select(p => new { file = p[1], bytes = long.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture) }).ToArray() : [];
        var jsonPath = Path.Combine(root, "summary.json");
        var json = JsonNode.Parse(File.ReadAllText(jsonPath))!.AsObject();
        json["retention"] = JsonSerializer.SerializeToNode(new { retained, omitted });
        File.WriteAllText(jsonPath, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var line = $"Retained evidence: {retained.Length} files, {retained.Sum(f => f.bytes)} bytes; omitted: {omitted.Length} files, {omitted.Sum(f => f.bytes)} bytes. Generated summaries and omission ledger excluded.";
        File.AppendAllLines(Path.Combine(root, "summary.md"), [line]);
        var summary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
        if (!string.IsNullOrEmpty(summary)) File.AppendAllLines(summary, File.ReadAllLines(Path.Combine(root, "summary.md")));
    }
}
