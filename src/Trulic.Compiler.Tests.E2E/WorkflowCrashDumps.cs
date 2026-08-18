using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Reads a GitHub workflow and reports every job that runs <c>dotnet test</c>
/// under an enabled crash-dump setting but cannot produce a dump.
/// The dump setting has workflow scope, so each such job needs the mitigation.
/// Backs the CI gate in <see cref="WorkflowCrashDumpTests"/>.
/// </summary>
internal static class WorkflowCrashDumps
{
    private const string EnableKey = "DOTNET_DbgEnableMiniDump";
    private const string DumpNameKey = "DOTNET_DbgMiniDumpName";

    /// <summary>
    /// Reports one line for each job that runs <c>dotnet test</c> and misses the
    /// crash-dump mitigation. An empty string means every such job carries it.
    /// A workflow that does not enable crash dumps contributes no line.
    /// </summary>
    public static string UncoveredJobReport(IEnumerable<(string Workflow, string Yaml)> workflows)
    {
        var lines = new List<string>();

        foreach (var (workflow, yaml) in workflows)
        {
            var directory = DumpDirectory(yaml);
            if (directory is null)
            {
                continue;
            }

            foreach (var job in Jobs(yaml).Where(RunsDotnetTest))
            {
                var faults = new List<string>();
                if (!job.Steps.Any(step => CreatesDirectory(step, directory)))
                {
                    faults.Add("it does not create " + directory + "/");
                }

                if (!job.Steps.Any(step => UploadsOnFailure(step, directory)))
                {
                    faults.Add("it does not upload " + directory + "/ on failure");
                }

                if (faults.Count > 0)
                {
                    lines.Add(
                        workflow + " job '" + job.Name + "' runs `dotnet test`, but "
                        + string.Join(" and ", faults));
                }
            }
        }

        return string.Join("\n", lines);
    }

    /// <summary>
    /// Names each job the gate covers, as <c>&lt;workflow&gt; job '&lt;name&gt;'</c>.
    /// An empty result means the gate asserts nothing, so callers must refuse it.
    /// </summary>
    public static IReadOnlyList<string> GatedJobs(IEnumerable<(string Workflow, string Yaml)> workflows) =>
        workflows
            .Where(entry => DumpDirectory(entry.Yaml) is not null)
            .SelectMany(entry => Jobs(entry.Yaml)
                .Where(RunsDotnetTest)
                .Select(job => entry.Workflow + " job '" + job.Name + "'"))
            .ToList();

    /// <summary>
    /// Reads the directory the crash-dump file name points at, or <c>null</c>
    /// when the workflow keeps crash dumps off. The value carries a workflow
    /// expression and a file name, so only the last directory segment is kept.
    /// </summary>
    public static string? DumpDirectory(string yaml)
    {
        var lines = Lines(yaml);
        var structural = StructuralLines(lines);

        var enabled = Scalar(lines, structural, EnableKey);
        if (enabled is null
            || enabled.Equals("0", StringComparison.Ordinal)
            || enabled.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var name = Scalar(lines, structural, DumpNameKey);
        if (name is null)
        {
            return null;
        }

        var withoutExpressions = Regex.Replace(name, @"\$\{\{[^}]*\}\}", "");
        var segments = withoutExpressions
            .Split('/', '\\')
            .Where(segment => segment.Length > 0)
            .ToList();

        return segments.Count >= 2 ? segments[^2] : null;
    }

    private static bool RunsDotnetTest(Job job) =>
        job.Steps.Any(step =>
            step.Run is not null
            && Regex.IsMatch(step.Run, @"\bdotnet\s+test\b"));

    private static bool CreatesDirectory(Step step, string directory) =>
        step.Run is not null
        && Regex.IsMatch(step.Run, @"\bmkdir\b[^\r\n]*[\s/]" + Regex.Escape(directory) + @"(?![\w.\-])");

    private static bool UploadsOnFailure(Step step, string directory) =>
        step.Uses is not null
        && step.Uses.StartsWith("actions/upload-artifact", StringComparison.Ordinal)
        && step.If is not null
        && (step.If.Contains("failure()", StringComparison.Ordinal)
            || step.If.Contains("always()", StringComparison.Ordinal))
        && step.Path is not null
        && Regex.IsMatch(step.Path, @"(^|[\s/])" + Regex.Escape(directory) + @"(?![\w.\-])", RegexOptions.Multiline);

    private sealed record Step(string? Uses, string? If, string? Run, string? Path);

    private sealed record Job(string Name, IReadOnlyList<Step> Steps);

    /// <summary>
    /// Reads each job under the top-level <c>jobs:</c> key, with its steps.
    /// The job indent comes from the file, so no column is written down here.
    /// </summary>
    private static List<Job> Jobs(string yaml)
    {
        var lines = Lines(yaml);
        var structural = StructuralLines(lines);

        var jobsKey = Enumerable.Range(0, lines.Length).FirstOrDefault(
            index => structural[index] && Indent(lines[index]) == 0
                && lines[index].Trim().Equals("jobs:", StringComparison.Ordinal),
            -1);

        if (jobsKey < 0)
        {
            return [];
        }

        var end = Enumerable.Range(jobsKey + 1, lines.Length - jobsKey - 1).FirstOrDefault(
            index => structural[index] && Indent(lines[index]) == 0,
            lines.Length);

        var starts = Enumerable.Range(jobsKey + 1, end - jobsKey - 1)
            .Where(index => structural[index])
            .ToList();

        if (starts.Count == 0)
        {
            return [];
        }

        var jobIndent = Indent(lines[starts[0]]);
        var jobLines = starts
            .Where(index => Indent(lines[index]) == jobIndent
                && Regex.IsMatch(lines[index].Trim(), @"^[A-Za-z0-9_.\-]+:$"))
            .ToList();

        var jobs = new List<Job>();
        for (var job = 0; job < jobLines.Count; job++)
        {
            var bodyStart = jobLines[job] + 1;
            var bodyEnd = job + 1 < jobLines.Count ? jobLines[job + 1] : end;
            var name = lines[jobLines[job]].Trim().TrimEnd(':');
            jobs.Add(new Job(name, Steps(lines, structural, bodyStart, bodyEnd)));
        }

        return jobs;
    }

    /// <summary>
    /// Reads the step list of one job. Each list item keeps its own lines, so a
    /// key is only ever read from the step that carries it.
    /// </summary>
    private static List<Step> Steps(string[] lines, bool[] structural, int start, int end)
    {
        var stepsKey = Enumerable.Range(start, end - start).FirstOrDefault(
            index => structural[index] && lines[index].Trim().Equals("steps:", StringComparison.Ordinal),
            -1);

        if (stepsKey < 0)
        {
            return [];
        }

        var stepsEnd = Enumerable.Range(stepsKey + 1, end - stepsKey - 1).FirstOrDefault(
            index => structural[index] && Indent(lines[index]) <= Indent(lines[stepsKey]),
            end);

        var items = Enumerable.Range(stepsKey + 1, stepsEnd - stepsKey - 1)
            .Where(index => structural[index] && lines[index].TrimStart().StartsWith("- ", StringComparison.Ordinal))
            .ToList();

        if (items.Count == 0)
        {
            return [];
        }

        var itemIndent = Indent(lines[items[0]]);
        items = items.Where(index => Indent(lines[index]) == itemIndent).ToList();

        var steps = new List<Step>();
        for (var item = 0; item < items.Count; item++)
        {
            var itemStart = items[item];
            var itemEnd = item + 1 < items.Count ? items[item + 1] : stepsEnd;

            var body = lines[itemStart..itemEnd].ToArray();
            body[0] = new string(' ', itemIndent + 2) + body[0].TrimStart()[2..];
            var bodyStructural = StructuralLines(body);

            steps.Add(new Step(
                Scalar(body, bodyStructural, "uses"),
                Scalar(body, bodyStructural, "if"),
                Scalar(body, bodyStructural, "run"),
                Scalar(body, bodyStructural, "path")));
        }

        return steps;
    }

    /// <summary>
    /// Reads the value of the first structural line that carries the key.
    /// A <c>|</c> or <c>&gt;</c> value pulls in the indented lines below it.
    /// </summary>
    private static string? Scalar(string[] lines, bool[] structural, string key)
    {
        for (var index = 0; index < lines.Length; index++)
        {
            if (!structural[index])
            {
                continue;
            }

            var trimmed = lines[index].Trim();
            if (!trimmed.StartsWith(key + ":", StringComparison.Ordinal))
            {
                continue;
            }

            var value = trimmed[(key.Length + 1)..].Trim();
            if (!IsBlockIndicator(value))
            {
                return Unquote(value);
            }

            var keyIndent = Indent(lines[index]);
            var block = new List<string>();
            for (var below = index + 1; below < lines.Length; below++)
            {
                if (lines[below].Trim().Length == 0)
                {
                    block.Add("");
                    continue;
                }

                if (Indent(lines[below]) <= keyIndent)
                {
                    break;
                }

                block.Add(lines[below].TrimStart());
            }

            return string.Join("\n", block).Trim();
        }

        return null;
    }

    private static bool IsBlockIndicator(string value) =>
        value is "|" or "|-" or "|+" or ">" or ">-" or ">+";

    private static string Unquote(string value)
    {
        if (value.Length >= 2
            && ((value[0] == '\'' && value[^1] == '\'') || (value[0] == '"' && value[^1] == '"')))
        {
            return value[1..^1];
        }

        return value;
    }

    /// <summary>
    /// Marks the lines that carry mapping keys. A blank line, a comment line,
    /// and every line inside a block scalar are not structural, so shell text
    /// and prose can never be read as a key.
    /// </summary>
    private static bool[] StructuralLines(string[] lines)
    {
        var structural = new bool[lines.Length];
        var blockIndent = -1;

        for (var index = 0; index < lines.Length; index++)
        {
            var trimmed = lines[index].TrimStart();
            var indent = Indent(lines[index]);

            if (blockIndent >= 0)
            {
                if (trimmed.Length == 0 || indent > blockIndent)
                {
                    continue;
                }

                blockIndent = -1;
            }

            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            structural[index] = true;

            var colon = trimmed.IndexOf(':', StringComparison.Ordinal);
            if (colon >= 0 && IsBlockIndicator(trimmed[(colon + 1)..].Trim()))
            {
                blockIndent = indent;
            }
        }

        return structural;
    }

    private static int Indent(string line) => line.Length - line.TrimStart().Length;

    private static string[] Lines(string yaml) =>
        yaml.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    /// <summary>
    /// Reads every workflow file in <c>.github/workflows/</c> under the repo root.
    /// </summary>
    public static IReadOnlyList<(string Workflow, string Yaml)> ReadWorkflows(string repoRoot) =>
        Directory
            .EnumerateFiles(Path.Combine(repoRoot, ".github", "workflows"))
            .Where(file => Path.GetExtension(file) is ".yml" or ".yaml")
            .OrderBy(file => file, StringComparer.Ordinal)
            .Select(file => (Path.GetFileName(file), File.ReadAllText(file, System.Text.Encoding.UTF8)))
            .ToList();
}
