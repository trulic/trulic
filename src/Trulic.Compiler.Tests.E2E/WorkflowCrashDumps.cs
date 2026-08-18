using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Reads the GitHub workflows and reports every job that runs <c>dotnet test</c>
/// but cannot produce a crash dump. Backs the CI gate in
/// <see cref="WorkflowCrashDumpTests"/>.
/// </summary>
/// <remarks>
/// <para>Three rules, all derived from the files.</para>
/// <list type="number">
/// <item>A workflow with a <c>dotnet test</c> job must enable crash dumps.</item>
/// <item>Each such job must create the dump directory before its first test
/// step.</item>
/// <item>Each such job must upload that directory after its last test step.</item>
/// </list>
/// <para>
/// The reader sees only the commands a step spells out. A composite action
/// (<c>uses: ./.github/actions/test</c>) hides its commands. A script file
/// (<c>run: ./scripts/test.sh</c>) hides them too. A job that calls a reusable
/// workflow carries no steps of its own. All three stay outside the gate,
/// because all three hide the command from every human reader. A called
/// workflow in this directory is still gated as its own file.
/// </para>
/// </remarks>
internal static class WorkflowCrashDumps
{
    private const string EnableKey = "DOTNET_DbgEnableMiniDump";
    private const string DumpNameKey = "DOTNET_DbgMiniDumpName";
    private const string RootMarker = "\u0001";
    private const string UnknownMarker = "\u0002";

    /// <summary>
    /// The workspace, and only the workspace. Each form must end at a path
    /// separator, at whitespace, at a quote, or at the end of the value.
    /// </summary>
    /// <remarks>
    /// Joining without a separator names a different directory. The shell
    /// expands <c>${GITHUB_WORKSPACE}dumps</c> to a sibling of the workspace,
    /// not to a child of it.
    /// </remarks>
    /// <remarks>
    /// A workflow context is case-insensitive, so that form carries
    /// <c>(?i:...)</c>. A shell variable name is case-sensitive, so the other
    /// two forms do not.
    /// </remarks>
    private const string WorkspaceReference =
        @"(?:(?i:\$\{\{\s*github\.workspace\s*\}\})"
        + @"|\$\{GITHUB_WORKSPACE\}"
        + @"|\$GITHUB_WORKSPACE)"
        + @"(?![A-Za-z0-9_])(?=[/\\\s""']|$)";

    /// <summary>
    /// Any workflow expression, including the workspace one. The body is lazy
    /// over every character, so an inner brace cannot end the match early.
    /// A value split across lines still matches, which <c>.</c> would not.
    /// </summary>
    private const string AnyExpression = @"\$\{\{[\s\S]*?\}\}";

    /// <summary>
    /// Reports one line for each job that runs <c>dotnet test</c> and cannot
    /// produce a dump. An empty string means every such job can.
    /// </summary>
    public static string UncoveredJobReport(IEnumerable<(string Workflow, string Yaml)> workflows)
    {
        var lines = new List<string>();

        foreach (var (name, yaml) in workflows)
        {
            var workflow = Workflow.Parse(yaml);
            if (workflow.Unreadable is not null)
            {
                lines.Add(name + " cannot be read as YAML: " + workflow.Unreadable);
                continue;
            }

            var jobs = workflow.Jobs.Where(job => job.FirstTestStep >= 0).ToList();
            if (jobs.Count == 0)
            {
                continue;
            }

            if (!workflow.CrashDumpsEnabled)
            {
                lines.AddRange(jobs.Select(job =>
                    Name(name, job) + " runs `dotnet test`, but the workflow does not enable crash dumps"));
                continue;
            }

            if (workflow.DumpDirectory is null)
            {
                lines.AddRange(jobs.Select(job =>
                    Name(name, job) + " runs `dotnet test`, but " + DumpNameKey
                    + " does not resolve to a directory"));
                continue;
            }

            foreach (var job in jobs)
            {
                var faults = Faults(job, workflow);
                if (faults.Count > 0)
                {
                    lines.Add(Name(name, job) + " runs `dotnet test`, but " + string.Join(" and ", faults));
                }
            }
        }

        return string.Join("\n", lines);
    }

    private static string Name(string workflow, Job job) => workflow + " job '" + job.Name + "'";

    /// <summary>
    /// Names each job the gate checks, as <c>&lt;workflow&gt; job '&lt;name&gt;'</c>.
    /// An empty result means the gate asserts nothing, so callers must refuse it.
    /// </summary>
    public static IReadOnlyList<string> GatedJobs(IEnumerable<(string Workflow, string Yaml)> workflows) =>
        workflows
            .SelectMany(entry => Workflow.Parse(entry.Yaml).Jobs
                .Where(job => job.FirstTestStep >= 0)
                .Select(job => Name(entry.Workflow, job)))
            .ToList();

    /// <summary>
    /// Reports whether the env mapping carries the crash-dump switch. Backs the
    /// per-workflow guard against a gate that quietly stops checking.
    /// A mention in a comment is not a setting, so the parsed mapping decides.
    /// </summary>
    public static bool NamesTheCrashDumpSwitch(string yaml) =>
        Workflow.Parse(yaml).NamesTheSwitch;

    /// <summary>
    /// Names every job the workflow declares, in file order.
    /// </summary>
    public static IReadOnlyList<string> JobNames(string yaml) =>
        Workflow.Parse(yaml).Jobs.Select(job => job.Name).ToList();

    /// <summary>
    /// Reads the directory the crash-dump file name points at, relative to the
    /// workspace. Returns <c>null</c> when crash dumps are off.
    /// </summary>
    public static string? DumpDirectory(string yaml)
    {
        var workflow = Workflow.Parse(yaml);

        return workflow.CrashDumpsEnabled ? workflow.DumpDirectory : null;
    }

    /// <summary>
    /// Names what a job misses. Both checks are reachability, not presence.
    /// The create must run before the first test step.
    /// The upload must run after the last test step.
    /// </summary>
    private static List<string> Faults(Job job, Workflow workflow)
    {
        var directory = workflow.DumpDirectory!;
        var faults = new List<string>();

        if (!Creates(job, workflow))
        {
            faults.Add("it does not create " + directory + "/ unconditionally before the first test step");
        }

        var uploads = job.Steps
            .Skip(job.LastTestStep + 1)
            .Any(step => UploadsDumps(step, directory));

        if (!uploads)
        {
            faults.Add("it does not upload " + directory + "/ after the last test step, on failure");
        }

        return faults;
    }

    /// <summary>
    /// A create counts when it always runs, and when it lands where the dump
    /// path points. A create earlier in the first test step's own script also
    /// counts. That step must carry no condition of its own.
    /// </summary>
    /// <remarks>
    /// The check is positional, not an execution check. It reads where the
    /// create sits, not whether the shell reaches it. A create behind an
    /// <c>if</c>, behind a <c>false &amp;&amp;</c>, or after an <c>exit</c>,
    /// still counts.
    /// </remarks>
    private static bool Creates(Job job, Workflow workflow)
    {
        var earlier = job.Steps.Take(job.FirstTestStep);
        if (earlier.Any(step => step.If is null && CreatesIn(step.Run, step, job, workflow)))
        {
            return true;
        }

        // A conditional test step may skip while a later test step still runs.
        // Its create cannot cover the job.
        var test = job.Steps[job.FirstTestStep];

        return test.If is null && CreatesIn(BeforeTheTest(test.Run), test, job, workflow);
    }

    /// <summary>
    /// The part of a script before its first <c>dotnet test</c>. Shell comments
    /// go first, so a comment naming the command cannot cut the part short.
    /// </summary>
    private static string? BeforeTheTest(string? script)
    {
        if (script is null)
        {
            return null;
        }

        var joined = JoinContinuations(WithoutShellComments(script));
        var match = Regex.Match(joined, @"\bdotnet\s+test\b");

        return match.Success ? joined[..match.Index] : null;
    }

    private static bool CreatesIn(string? script, Step step, Job job, Workflow workflow)
    {
        if (script is null)
        {
            return false;
        }

        // An expression carries spaces, so each becomes a marker before the
        // arguments split. Quoting must not hide a rooted path, and an unknown
        // expression must not read as one.
        var resolved = Regex.Replace(
            JoinContinuations(WithoutShellComments(script)),
            WorkspaceReference,
            RootMarker);

        var text = Regex.Replace(resolved, AnyExpression, UnknownMarker);

        var workingDirectory = step.WorkingDirectory ?? job.WorkingDirectory ?? workflow.WorkingDirectory;

        foreach (Match command in Regex.Matches(text, @"\bmkdir\b([^\r\n;&|]*)"))
        {
            foreach (var word in command.Groups[1].Value.Split(' ', '\t', StringSplitOptions.RemoveEmptyEntries))
            {
                if (word.StartsWith('-'))
                {
                    continue;
                }

                var argument = word.Replace("\"", "", StringComparison.Ordinal)
                    .Replace("'", "", StringComparison.Ordinal);

                if (argument.Contains(UnknownMarker, StringComparison.Ordinal))
                {
                    continue;
                }

                var rooted = argument.StartsWith(RootMarker, StringComparison.Ordinal);
                var path = rooted ? argument[RootMarker.Length..] : argument;

                if (!Normalize(path).Equals(workflow.DumpDirectory, StringComparison.Ordinal))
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
        && step.Path.Split('\n').Any(line => NamesTheDumpDirectory(line, directory));

    /// <summary>
    /// Reports whether one upload path names the dump directory at the
    /// workspace root. It runs through the normalizer the create side uses.
    /// </summary>
    /// <remarks>
    /// A path that ascends, or that sits under another directory, names a
    /// different place. <c>../dumps</c> and <c>sub/dumps</c> are not the dump
    /// directory, and neither is <c>**/dumps</c>.
    /// </remarks>
    private static bool NamesTheDumpDirectory(string line, string directory)
    {
        var text = Regex.Replace(line.Trim(), WorkspaceReference, "");
        if (Regex.IsMatch(text, AnyExpression))
        {
            return false;
        }

        var normalized = Normalize(text);

        return normalized.Equals(directory, StringComparison.Ordinal)
            || normalized.StartsWith(directory + "/", StringComparison.Ordinal);
    }

    /// <summary>
    /// A step with no condition is skipped once an earlier step failed, so an
    /// upload needs one. A negated call is not the call: <c>!failure()</c> is
    /// exactly the condition that skips the upload when a dump exists.
    /// </summary>
    private static bool RunsAfterAFailedStep(string? condition)
    {
        if (condition is null)
        {
            return false;
        }

        var expression = Regex.Replace(condition, @"\$\{\{|\}\}", " ");

        return Calls(expression, "failure")
            || Calls(expression, "always")
            || Negates(expression, "cancelled");
    }

    /// <summary>
    /// Reports a call to the named function that no <c>!</c> negates, and that
    /// no <c>== false</c> follows.
    /// </summary>
    private static bool Calls(string expression, string function) =>
        Regex.IsMatch(expression, @"(?<![!\w])" + function + @"\s*\(\s*\)(?!\s*==\s*(?i:false))");

    private static bool Negates(string expression, string function) =>
        Regex.IsMatch(expression, @"!\s*" + function + @"\s*\(\s*\)")
        || Regex.IsMatch(expression, function + @"\s*\(\s*\)\s*==\s*(?i:false)");

    /// <summary>
    /// Reports whether a working directory resolves to the workspace root.
    /// An unresolved expression is refused, because the gate cannot prove where
    /// it lands. Every caller asking that question comes through here.
    /// </summary>
    private static bool IsWorkspaceRoot(string? workingDirectory)
    {
        if (workingDirectory is null)
        {
            return true;
        }

        var text = Regex.Replace(workingDirectory, WorkspaceReference, "");

        return !Regex.IsMatch(text, AnyExpression) && Normalize(text).Length == 0;
    }

    /// <summary>
    /// Resolves a path to its workspace-relative form. Only <c>.</c> and
    /// <c>..</c> carry meaning. A <c>.</c> segment drops, and a <c>..</c>
    /// segment ascends.
    /// </summary>
    /// <remarks>
    /// An empty result means the workspace root, so an ascent must never
    /// produce one. A bare <c>..</c> stays <c>..</c>, which no dump directory
    /// can equal, and which is not the root.
    /// </remarks>
    private static string Normalize(string path)
    {
        var segments = new List<string>();

        foreach (var segment in path.Trim().Replace('\\', '/').Split('/'))
        {
            if (segment.Length == 0 || segment.Equals(".", StringComparison.Ordinal))
            {
                continue;
            }

            if (segment.Equals("..", StringComparison.Ordinal)
                && segments.Count > 0
                && !segments[^1].Equals("..", StringComparison.Ordinal))
            {
                segments.RemoveAt(segments.Count - 1);
                continue;
            }

            segments.Add(segment);
        }

        return string.Join("/", segments);
    }

    private static string JoinContinuations(string script) =>
        Regex.Replace(script, @"\\[ \t]*\r?\n[ \t]*", " ");

    private static string WithoutShellComments(string script) =>
        string.Join(
            "\n",
            script.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(StripShellComment));

    /// <summary>
    /// Cuts a shell line at the comment marker. A <c>#</c> inside quotes stays.
    /// A <c>#</c> joined to the word before it stays too.
    /// </summary>
    private static string StripShellComment(string line)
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

    /// <summary>
    /// A backslash continuation splits one command over two lines, so the lines
    /// join before the match. A commented-out command still counts: it adds a
    /// job to the gate, which fails loud rather than silent.
    /// </summary>
    private static bool RunsDotnetTest(string? script) =>
        script is not null && Regex.IsMatch(JoinContinuations(script), @"\bdotnet\s+test\b");

    private sealed record Step(string? Uses, string? If, string? Run, string? Path, string? WorkingDirectory);

    private sealed record Job(string Name, List<Step> Steps, string? WorkingDirectory)
    {
        public int FirstTestStep { get; } = Steps.FindIndex(step => RunsDotnetTest(step.Run));

        public int LastTestStep { get; } = Steps.FindLastIndex(step => RunsDotnetTest(step.Run));
    }

    private sealed record Workflow(
        bool CrashDumpsEnabled,
        string? DumpDirectory,
        string? WorkingDirectory,
        List<Job> Jobs,
        string? Unreadable,
        bool NamesTheSwitch)
    {
        /// <summary>
        /// Reads a workflow with a real YAML parser. Comments, quoting, key
        /// order, flow style and block scalars are its problem.
        /// </summary>
        public static Workflow Parse(string yaml)
        {
            var stream = new YamlStream();
            try
            {
                stream.Load(new StringReader(yaml));
            }
            catch (YamlException error)
            {
                // A stack trace is not a refusal. The gate must name the file.
                return new Workflow(false, null, null, [], OneLine(error.Message), false);
            }

            var root = stream.Documents.Count > 0
                ? stream.Documents[0].RootNode as YamlMappingNode
                : null;

            if (root is null)
            {
                return new Workflow(false, null, null, [], null, false);
            }

            var env = Map(root, "env");
            var enable = Scalar(env, EnableKey);
            var namesTheSwitch = enable is not null;
            var enabled = enable is not null
                && !enable.Equals("0", StringComparison.Ordinal)
                && !enable.Equals("false", StringComparison.OrdinalIgnoreCase);

            var jobs = new List<Job>();
            foreach (var (key, node) in Entries(Map(root, "jobs")))
            {
                if (node is YamlMappingNode job)
                {
                    jobs.Add(new Job(key, ReadSteps(job), DefaultWorkingDirectory(job)));
                }
            }

            return new Workflow(
                enabled,
                DirectoryOf(Scalar(env, DumpNameKey)),
                DefaultWorkingDirectory(root),
                jobs,
                null,
                namesTheSwitch);
        }

        /// <summary>The first line of a parser message, for one report line.</summary>
        private static string OneLine(string message) =>
            message.Replace("\r", " ", StringComparison.Ordinal)
                .Replace("\n", " ", StringComparison.Ordinal)
                .Trim();

        /// <summary>
        /// Reads <c>defaults.run.working-directory</c>. GitHub allows it at the
        /// workflow, the job and the step, and the nearest one wins.
        /// </summary>
        private static string? DefaultWorkingDirectory(YamlMappingNode node) =>
            Scalar(Map(Map(node, "defaults"), "run"), "working-directory");

        private static List<Step> ReadSteps(YamlMappingNode job)
        {
            var steps = new List<Step>();
            if (job.Children.TryGetValue(new YamlScalarNode("steps"), out var node)
                && node is YamlSequenceNode sequence)
            {
                steps.AddRange(sequence.Children.OfType<YamlMappingNode>().Select(entry => new Step(
                    Scalar(entry, "uses"),
                    Scalar(entry, "if"),
                    Scalar(entry, "run"),
                    Scalar(Map(entry, "with"), "path"),
                    Scalar(entry, "working-directory"))));
            }

            return steps;
        }

        /// <summary>
        /// The directory part of the dump file name, relative to the workspace.
        /// </summary>
        private static string? DirectoryOf(string? dumpName)
        {
            if (dumpName is null)
            {
                return null;
            }

            var resolved = Regex.Replace(dumpName, WorkspaceReference, "");
            if (Regex.IsMatch(resolved, AnyExpression))
            {
                return null;
            }

            var segments = resolved
                .Split('/', '\\')
                .Where(segment => segment.Length > 0 && !segment.Equals(".", StringComparison.Ordinal))
                .ToList();

            // Both sides of the comparison run through one normalizer. A dot
            // segment then cannot make two spellings of one path differ.
            return segments.Count >= 2 ? Normalize(string.Join("/", segments[..^1])) : null;
        }

        private static YamlMappingNode? Map(YamlMappingNode? node, string key) =>
            node is not null && node.Children.TryGetValue(new YamlScalarNode(key), out var child)
                ? child as YamlMappingNode
                : null;

        /// <summary>
        /// Reads the value under a key. A scalar gives its text. A sequence
        /// gives one line for each entry, which is how an upload path is often
        /// written. Any other shape gives the unknown marker, never null.
        /// </summary>
        /// <remarks>
        /// Null means the key is absent. A present key the reader cannot parse
        /// must not look like a missing one. The gate would otherwise guess.
        /// </remarks>
        private static string? Scalar(YamlMappingNode? node, string key)
        {
            if (node is null || !node.Children.TryGetValue(new YamlScalarNode(key), out var child))
            {
                return null;
            }

            return child switch
            {
                YamlScalarNode scalar => scalar.Value ?? UnknownMarker,
                YamlSequenceNode sequence => Lines(sequence),
                _ => UnknownMarker,
            };
        }

        /// <summary>
        /// One line for each scalar entry. A non-scalar entry adds the unknown
        /// marker, so a sequence the reader only partly understands still says so.
        /// </summary>
        private static string Lines(YamlSequenceNode sequence) =>
            string.Join(
                "\n",
                sequence.Children.Select(entry =>
                    entry is YamlScalarNode { Value: not null } scalar ? scalar.Value : UnknownMarker));

        private static IEnumerable<(string Key, YamlNode Node)> Entries(YamlMappingNode? node) =>
            node is null
                ? []
                : node.Children
                    .Where(entry => entry.Key is YamlScalarNode { Value: not null })
                    .Select(entry => (((YamlScalarNode)entry.Key).Value!, entry.Value));
    }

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
