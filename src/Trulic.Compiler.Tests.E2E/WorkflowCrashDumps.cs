using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Reads a GitHub workflow. Reports each job that runs <c>dotnet test</c> under
/// an enabled crash-dump setting but cannot produce a dump.
/// The dump setting has workflow scope, so each such job needs the mitigation.
/// Backs the CI gate in <see cref="WorkflowCrashDumpTests"/>.
/// </summary>
/// <remarks>
/// The reader sees only the commands a step spells out. A composite action
/// (<c>uses: ./.github/actions/test</c>) hides its commands. A script file
/// (<c>run: ./scripts/test.sh</c>) hides them too. Both stay outside the gate,
/// because both also hide the command from every human reader.
/// </remarks>
internal static class WorkflowCrashDumps
{
    private const string EnableKey = "DOTNET_DbgEnableMiniDump";
    private const string DumpNameKey = "DOTNET_DbgMiniDumpName";
    private const string RootMarker = "\u0001";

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

            foreach (var job in Jobs(yaml))
            {
                var faults = Faults(job, directory);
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
                .Where(job => FirstTestStep(job) >= 0)
                .Select(job => entry.Workflow + " job '" + job.Name + "'"))
            .ToList();

    /// <summary>
    /// Names every job the workflow declares, in file order. Pins the parse, so
    /// a job the reader drops cannot hide behind a rule that still passes.
    /// </summary>
    public static IReadOnlyList<string> JobNames(string yaml) =>
        Jobs(yaml).Select(job => job.Name).ToList();

    /// <summary>
    /// Reads the directory the crash-dump file name points at, relative to the
    /// workspace. Returns <c>null</c> when the workflow keeps crash dumps off.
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

        var segments = StripWorkspacePrefix(name).Path
            .Split('/', '\\')
            .Where(segment => segment.Length > 0)
            .ToList();

        return segments.Count >= 2 ? string.Join("/", segments[..^1]) : null;
    }

    /// <summary>
    /// Names what a job misses. Both checks are reachability, not presence.
    /// The create must run before the first test step.
    /// The upload must run after the last test step.
    /// </summary>
    private static List<string> Faults(Job job, string directory)
    {
        var firstTest = FirstTestStep(job);
        if (firstTest < 0)
        {
            return [];
        }

        var lastTest = LastTestStep(job);
        var faults = new List<string>();

        var creates = job.Steps
            .Take(firstTest)
            .Any(step => CreatesDumpDirectory(step, directory, job.WorkingDirectory));

        if (!creates)
        {
            faults.Add("it does not create " + directory + "/ unconditionally before the first test step");
        }

        var uploads = job.Steps
            .Skip(lastTest + 1)
            .Any(step => UploadsDumps(step, directory));

        if (!uploads)
        {
            faults.Add("it does not upload " + directory + "/ after the last test step, on failure");
        }

        return faults;
    }

    private static int FirstTestStep(Job job) =>
        job.Steps.FindIndex(RunsDotnetTest);

    private static int LastTestStep(Job job) =>
        job.Steps.FindLastIndex(RunsDotnetTest);

    /// <summary>
    /// A backslash continuation splits one command over two lines, so the lines
    /// join before the match. A commented-out command still counts: it adds a
    /// job to the gate, which fails loud rather than silent.
    /// </summary>
    private static bool RunsDotnetTest(Step step) =>
        step.Run is not null
        && Regex.IsMatch(JoinContinuations(step.Run), @"\bdotnet\s+test\b");

    /// <summary>
    /// A create counts only when it always runs, and only when it lands where
    /// the dump path points. A step condition or a working directory moves it.
    /// </summary>
    private static bool CreatesDumpDirectory(Step step, string directory, string? jobWorkingDirectory)
    {
        if (step.Run is null || step.If is not null)
        {
            return false;
        }

        // A workspace reference carries spaces, so it becomes a marker before the
        // arguments split. Quoting must not hide a rooted path.
        var script = Regex.Replace(
            JoinContinuations(WithoutShellComments(step.Run)),
            @"\$\{\{[^}]*\}\}|\$\{?GITHUB_WORKSPACE\}?",
            RootMarker);

        var workingDirectory = step.WorkingDirectory ?? jobWorkingDirectory;

        foreach (Match command in Regex.Matches(script, @"\bmkdir\b([^\r\n;&|]*)"))
        {
            foreach (var word in command.Groups[1].Value.Split(' ', '\t', StringSplitOptions.RemoveEmptyEntries))
            {
                if (word.StartsWith('-'))
                {
                    continue;
                }

                var argument = word.Replace("\"", "", StringComparison.Ordinal)
                    .Replace("'", "", StringComparison.Ordinal);

                var rooted = argument.StartsWith(RootMarker, StringComparison.Ordinal);
                var path = rooted ? argument[RootMarker.Length..] : argument;

                if (!Normalize(path).Equals(directory, StringComparison.Ordinal))
                {
                    continue;
                }

                if (rooted || IsWorkspaceRoot(workingDirectory))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool UploadsDumps(Step step, string directory) =>
        step.Uses is not null
        && step.Uses.StartsWith("actions/upload-artifact", StringComparison.Ordinal)
        && RunsAfterAFailedStep(step.If)
        && step.Path is not null
        && Regex.IsMatch(
            step.Path,
            @"(^|[\s/])" + Regex.Escape(directory) + @"(?![\w.\-])",
            RegexOptions.Multiline);

    /// <summary>
    /// A step with no condition is skipped once an earlier step failed, so an
    /// upload needs one. These are the spellings that survive a failure.
    /// </summary>
    private static bool RunsAfterAFailedStep(string? condition)
    {
        if (condition is null)
        {
            return false;
        }

        var expression = Regex.Replace(condition, @"\$\{\{|\}\}", " ");

        return expression.Contains("failure()", StringComparison.Ordinal)
            || expression.Contains("always()", StringComparison.Ordinal)
            || Regex.IsMatch(expression, @"!\s*cancelled\s*\(\s*\)")
            || Regex.IsMatch(expression, @"cancelled\s*\(\s*\)\s*==\s*false");
    }

    private static bool IsWorkspaceRoot(string? workingDirectory) =>
        workingDirectory is null
        || Normalize(StripWorkspacePrefix(workingDirectory).Path).Length == 0;

    /// <summary>
    /// Removes a workspace prefix and reports whether one was there. A rooted
    /// path ignores the working directory; a relative path does not.
    /// </summary>
    private static (string Path, bool Rooted) StripWorkspacePrefix(string value)
    {
        var rooted = false;
        var path = Regex.Replace(value, @"\$\{\{[^}]*\}\}|\$\{?GITHUB_WORKSPACE\}?", match =>
        {
            rooted = true;
            return "";
        });

        return (path, rooted);
    }

    private static string Normalize(string path)
    {
        var trimmed = path.Trim().Replace('\\', '/');
        while (trimmed.StartsWith("./", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..];
        }

        return trimmed.Trim('/').TrimEnd('.');
    }

    private static string JoinContinuations(string script) =>
        Regex.Replace(script, @"\\[ \t]*\r?\n[ \t]*", " ");

    private static string WithoutShellComments(string script) =>
        string.Join("\n", Lines(script).Select(line => StripComment(line)));

    /// <summary>
    /// Cuts a line at the comment marker. A <c>#</c> inside quotes stays.
    /// A <c>#</c> joined to the word before it stays too. YAML and sh agree here.
    /// </summary>
    private static string StripComment(string line)
    {
        var quote = '\0';

        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];

            if (quote != '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (character is '\'' or '"')
            {
                quote = character;
                continue;
            }

            if (character == '#' && (index == 0 || char.IsWhiteSpace(line[index - 1])))
            {
                return line[..index].TrimEnd();
            }
        }

        return line;
    }

    private sealed record Step(string? Uses, string? If, string? Run, string? Path, string? WorkingDirectory);

    private sealed record Job(string Name, List<Step> Steps, string? WorkingDirectory);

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
                && Key(lines[index]).Equals("jobs:", StringComparison.Ordinal),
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
            .Where(index => Indent(lines[index]) == jobIndent && JobName(lines[index]) is not null)
            .ToList();

        var jobs = new List<Job>();
        for (var job = 0; job < jobLines.Count; job++)
        {
            var bodyStart = jobLines[job] + 1;
            var bodyEnd = job + 1 < jobLines.Count ? jobLines[job + 1] : end;
            var stepsKey = StepsKey(lines, structural, bodyStart, bodyEnd);
            var beforeSteps = stepsKey < 0 ? bodyEnd : stepsKey;

            jobs.Add(new Job(
                JobName(lines[jobLines[job]])!,
                Steps(lines, structural, stepsKey, bodyEnd),
                Scalar(lines[bodyStart..beforeSteps], StructuralLines(lines[bodyStart..beforeSteps]), "working-directory")));
        }

        return jobs;
    }

    /// <summary>
    /// Reads the job name a line claims, or <c>null</c> when it claims none. A
    /// quoted name counts, because YAML reads it as the same key.
    /// </summary>
    private static string? JobName(string line)
    {
        var key = Key(line);
        if (!key.EndsWith(':') || key.Length < 2)
        {
            return null;
        }

        var name = Unquote(key[..^1].Trim());

        return name.Length > 0 && !name.Contains(':', StringComparison.Ordinal) ? name : null;
    }

    private static int StepsKey(string[] lines, bool[] structural, int start, int end) =>
        Enumerable.Range(start, end - start).FirstOrDefault(
            index => structural[index] && Key(lines[index]).Equals("steps:", StringComparison.Ordinal),
            -1);

    /// <summary>
    /// Reads the step list of one job, in order. Each list item keeps its own
    /// lines, so a key is only ever read from the step that carries it.
    /// </summary>
    private static List<Step> Steps(string[] lines, bool[] structural, int stepsKey, int end)
    {
        if (stepsKey < 0)
        {
            return [];
        }

        var stepsEnd = Enumerable.Range(stepsKey + 1, end - stepsKey - 1).FirstOrDefault(
            index => structural[index] && Indent(lines[index]) <= Indent(lines[stepsKey]),
            end);

        var items = Enumerable.Range(stepsKey + 1, stepsEnd - stepsKey - 1)
            .Where(index => structural[index] && IsListItem(lines[index]))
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
            var body = StepBody(lines[itemStart..itemEnd], itemIndent);
            var bodyStructural = StructuralLines(body);

            steps.Add(new Step(
                Scalar(body, bodyStructural, "uses"),
                Scalar(body, bodyStructural, "if"),
                Scalar(body, bodyStructural, "run"),
                Scalar(body, bodyStructural, "path"),
                Scalar(body, bodyStructural, "working-directory")));
        }

        return steps;
    }

    private static bool IsListItem(string line)
    {
        var trimmed = Key(line);

        return trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.Equals("-", StringComparison.Ordinal);
    }

    /// <summary>
    /// Rewrites a list item as a plain mapping at one indent. A bare dash keeps
    /// its keys on the lines below. A flow mapping becomes one key per line.
    /// </summary>
    private static string[] StepBody(string[] item, int itemIndent)
    {
        var body = (string[])item.Clone();
        var margin = new string(' ', itemIndent + 2);
        var head = Key(body[0]);

        if (head.Equals("-", StringComparison.Ordinal))
        {
            body[0] = "";
            return body;
        }

        var afterDash = head[2..].Trim();
        if (afterDash.StartsWith('{'))
        {
            return FlowMapping(afterDash, margin).Concat(body[1..]).ToArray();
        }

        body[0] = margin + afterDash;

        return body;
    }

    /// <summary>
    /// Turns <c>{ name: a, run: b }</c> into one line for each pair. A comma
    /// inside quotes or inside a nested brace does not split a pair.
    /// </summary>
    private static string[] FlowMapping(string flow, string margin)
    {
        var inner = flow.Trim()[1..];
        if (inner.EndsWith('}'))
        {
            inner = inner[..^1];
        }

        var pairs = new List<string>();
        var current = new StringBuilder();
        var quote = '\0';
        var depth = 0;

        foreach (var character in inner)
        {
            if (quote != '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                }
            }
            else if (character is '\'' or '"')
            {
                quote = character;
            }
            else if (character is '{' or '[')
            {
                depth++;
            }
            else if (character is '}' or ']')
            {
                depth--;
            }
            else if (character == ',' && depth == 0)
            {
                pairs.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(character);
        }

        pairs.Add(current.ToString());

        return pairs
            .Select(pair => pair.Trim())
            .Where(pair => pair.Length > 0)
            .Select(pair => margin + pair)
            .ToArray();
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

            var trimmed = Key(lines[index]);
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

    /// <summary>
    /// The content of a structural line, less any trailing comment. A trailing
    /// comment on a key line is legal YAML and must not hide the key.
    /// </summary>
    private static string Key(string line) => StripComment(line).Trim();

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
    /// Marks the lines that carry mapping keys. A blank line and a comment line
    /// are not structural. A line inside a block scalar is not structural either.
    /// Shell text and prose thus never become a key.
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

            var key = Key(lines[index]);
            var colon = key.IndexOf(':', StringComparison.Ordinal);
            if (colon >= 0 && IsBlockIndicator(key[(colon + 1)..].Trim()))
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
            .Select(file => (Path.GetFileName(file), File.ReadAllText(file, Encoding.UTF8)))
            .ToList();
}
