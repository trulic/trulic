using System.Text.Json;
using Trulic.Cli.InspectionPolicy;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.HostTesting;

namespace Trulic.Cli.Inspection;

internal sealed record ComparedStep(string? Rule, string Result, string[]? Compared = null, string[]? Ignored = null,
    string? Difference = null, string? Guide = null, string? Match = null);
internal sealed record TestCase(int Number, string Result, ComparedStep[] Steps);
internal sealed record TestObservation(string Status, string? Test = null, string? ApplicationRevision = null,
    string? DomainRevision = null, TestCase[]? Cases = null);

internal sealed record HostObservations(TestObservation[] Reports)
{
    public string Scope { get; } = "Only the steps and fields this test compared. A host test cannot establish production use or prove a rule.";

    internal static HostObservations Read(string[] paths, HostScope host, HostCalls calls, SourceMap map,
        TrulicRoot root, Target? selected)
    {
        if (paths.Length == 0) return new([new("absent")]);
        var guide = GuideEvidence.Read(root, map.Docs);
        var declarations = map.Declarations.Where(d => d.Target.Kind == "transition").ToDictionary(d => d.Target);
        var links = new Dictionary<Target, string?>();
        return new([.. paths.Select(ReadFile)]);

        TestObservation ReadFile(string path)
        {
            try
            {
                using var stream = File.OpenRead(Path.GetFullPath(path, CommandInput.StartDirectory));
                var report = JsonSerializer.Deserialize<HostTestRecord>(stream, HostTestRecord.Json);
                if (report is null || !Valid(report)) return new("unavailable");
                return Match(report);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return new("absent");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
            {
                return new("unavailable");
            }
        }

        TestObservation Match(HostTestRecord record)
        {
            var revision = Digest.OfParts(record.Application);
            var targets = record.Cases.SelectMany(c => c.Steps).Select(s => s.Command).OfType<RecordedCommand>()
                .Select(TargetOf).Distinct().ToArray();
            var match = InspectionPolicyFunctions.MatchOf(revision == host.ApplicationRevision, targets.Length > 0,
                targets.All(t => declarations.TryGetValue(t, out var item) && calls.Implements(item, record.Domain)));
            var result = new TestObservation(DocJson.NameOf(match), record.Test, revision, record.Domain);
            if (match is HostMatch.StaleApplication or HostMatch.StaleRule) return result;
            var cases = new List<TestCase>();
            foreach (var (index, item) in record.Cases.Index())
            {
                if (selected is not null && match == HostMatch.Current &&
                    !item.Steps.Any(s => s.Command is { } command && Includes(selected, TargetOf(command)))) continue;
                cases.Add(new(index + 1, DocJson.NameOf(item.Result),
                    [.. item.Steps.Select(Project)]));
            }
            return cases.Count == 0 ? result with { Status = "absent" } : result with { Cases = [.. cases] };
        }

        ComparedStep Project(RecordedStep step)
        {
            var result = DocJson.NameOf(step.Result);
            var compared = step.Result is Verdict.Agrees or Verdict.Differs;
            if (step.Command is null)
                return new(null, result, compared ? step.Compared : null, compared ? step.Ignored : null,
                    step.Difference, Match: "unresolved");
            var target = TargetOf(step.Command);
            if (!compared) return new(target.Selector, result);
            if (!links.TryGetValue(target, out var link))
            {
                var item = declarations[target];
                var module = map.Docs.Modules.Single(m => m.Name == target.Module);
                var rule = new CurrentRule(item, module, map.Declarations);
                links[target] = link = guide.Link(item, rule.Anchor(target, module));
            }
            return new(target.Selector, result, step.Compared, step.Ignored, step.Difference, link);
        }
    }

    private static Target TargetOf(RecordedCommand command) => new(command.Module, "transition", command.Owner, command.Key);

    private static bool Includes(Target selected, Target target) =>
        selected == target || (selected.Module == target.Module && (selected.Kind == "module" ||
            selected.Kind is "entity" or "shape" or "union" && selected.Key == target.Owner));

    private static bool Valid(HostTestRecord report)
    {
        static bool DigestOfFile(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
        static bool Name(string? name) => !string.IsNullOrEmpty(name) &&
            (char.IsLetter(name[0]) || name[0] == '_') &&
            name.All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '+');
        const string caseOnly = " (case only)";
        static bool Part(string? part) => part is "rejection details" or "rejection name" ||
            Name(part?.EndsWith(caseOnly, StringComparison.Ordinal) == true ? part[..^caseOnly.Length] : part);

        static bool Difference(string part)
        {
            if (!part.StartsWith("events[", StringComparison.Ordinal)) return Part(part);
            var end = part.IndexOf(']');
            return end > 7 && part[7..end].All(char.IsAsciiDigit) &&
                (end + 1 == part.Length || part[end + 1] == '.' && Name(part[(end + 2)..]));
        }

        if (report.Version != 1 || !HostTestRecord.IsTestName(report.Test) || report.Application.Length == 0 ||
            !report.Application.All(DigestOfFile) || !report.Application.Contains(report.Domain) || report.Cases.Length == 0)
            return false;
        foreach (var item in report.Cases)
        {
            if (item is null || item.Steps.Length == 0) return false;
            var stopped = false;
            var result = Verdict.Agrees;
            foreach (var step in item.Steps)
            {
                if (step is null || (stopped && step.Result != Verdict.NotRun) ||
                    !step.Compared.All(Part) || !step.Ignored.All(Part) ||
                    step.Compared.Intersect(step.Ignored).Any() ||
                    (step.Result == Verdict.Differs) != (step.Difference is not null) ||
                    step.Difference is not null && !Difference(step.Difference) ||
                    (step.Result is Verdict.Agrees or Verdict.Differs) != (step.Compared.Length > 0)) return false;
                if (stopped) continue;
                result = step.Result;
                stopped = result != Verdict.Agrees;
            }
            if (result != item.Result && !(result == Verdict.NotRun && item.Result == Verdict.NoVerdict)) return false;
        }
        return true;
    }
}
