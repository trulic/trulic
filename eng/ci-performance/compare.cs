using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

if (args.Length != 2)
    throw new ArgumentException("Supply baseline and candidate TRX directories.");
var baseline = Read(args[0]);
var candidate = Read(args[1]);
Console.WriteLine(JsonSerializer.Serialize(new Comparison(baseline, candidate), ComparisonJson.Default.Comparison));
if (!baseline.Select(r => (r.TestId, r.Identity, r.Outcome)).SequenceEqual(candidate.Select(r => (r.TestId, r.Identity, r.Outcome))))
    throw new InvalidOperationException("Executed test populations or outcomes differ; timing comparison is invalid.");

static Row[] Read(string directory)
{
    var files = Directory.GetFiles(directory, "*.trx", SearchOption.AllDirectories);
    if (files.Length == 0)
        throw new InvalidOperationException($"No TRX: {directory}; counts are unknown.");
    return files.SelectMany(file =>
    {
        var doc = XDocument.Load(file);
        XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
        var definitions = doc.Descendants(ns + "UnitTest").ToDictionary(
            e => (string)e.Attribute("id")!,
            e => (string?)e.Element(ns + "TestMethod")?.Attribute("className")
                ?? throw new InvalidOperationException("Missing test identity."));
        var results = doc.Descendants(ns + "UnitTestResult").Select(e => new Row(
            (string)e.Attribute("testId")!,
            definitions[(string)e.Attribute("testId")!] + ":" + (string)e.Attribute("testName")!,
            (string?)e.Attribute("outcome") ?? throw new InvalidOperationException("Missing outcome."),
            e.Attribute("duration") is { } duration ? TimeSpan.Parse(duration.Value, CultureInfo.InvariantCulture).TotalSeconds : null)).ToArray();
        var summary = doc.Descendants(ns + "ResultSummary").Single();
        var counters = summary.Elements(ns + "Counters").Single();
        if (results.Length == 0 || results.Any(r => r.Outcome is not ("Passed" or "Failed" or "NotExecuted")))
            throw new InvalidOperationException("Empty or unsupported TRX population.");
        var passed = results.Count(r => r.Outcome == "Passed");
        var failed = results.Count(r => r.Outcome == "Failed");
        var skipped = results.Count(r => r.Outcome == "NotExecuted");
        if ((string?)summary.Attribute("outcome") != (failed == 0 ? "Completed" : "Failed"))
            throw new InvalidOperationException("Incomplete or inconsistent TRX summary.");
        var expected = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["total"] = results.Length, ["executed"] = passed + failed,
            ["passed"] = passed, ["failed"] = failed, ["notExecuted"] = skipped
        };
        foreach (var (name, count) in expected)
            if ((int?)counters.Attribute(name) != count)
                throw new InvalidOperationException($"Missing or inconsistent TRX counter: {name}.");
        foreach (var attribute in counters.Attributes())
        {
            if (expected.ContainsKey(attribute.Name.LocalName) && attribute.Name.Namespace == XNamespace.None)
                continue;
            if (attribute.Name.Namespace != XNamespace.None || attribute.Name.LocalName is not
                ("error" or "timeout" or "aborted" or "inconclusive" or "passedButRunAborted" or
                 "notRunnable" or "disconnected" or "warning" or "completed" or "inProgress" or "pending") ||
                (int)attribute != 0)
                throw new InvalidOperationException($"Unsupported TRX counter: {attribute.Name}.");
        }
        return results;
    }).OrderBy(r => r.TestId, StringComparer.Ordinal).ThenBy(r => r.Identity, StringComparer.Ordinal).ThenBy(r => r.Outcome, StringComparer.Ordinal).ToArray();
}

record Row(string TestId, string Identity, string Outcome, double? Seconds);
record Comparison(Row[] Baseline, Row[] Candidate);
[JsonSerializable(typeof(Comparison))]
partial class ComparisonJson : JsonSerializerContext;
