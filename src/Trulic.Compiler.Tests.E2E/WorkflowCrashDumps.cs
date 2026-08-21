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
/// <b>The gate checks that a create and an upload exist in the right order. It
/// does not check where the create lands.</b> Every path is compared as exact
/// literal text. A path needing resolution is refused and reported, never
/// resolved. Verifying the location needs a real shell reader, and that is
/// tracked separately.
/// </para>
/// <para>
/// The reader sees only the commands a step spells out. A composite action
/// (<c>uses: ./.github/actions/test</c>) hides its commands. A script file
/// (<c>run: ./scripts/test.sh</c>) hides them too. A job that calls a reusable
/// workflow carries no steps of its own. All three stay outside the gate,
/// because all three hide the command from every human reader. A called
/// workflow in this directory is still gated as its own file.
/// </para>
/// <para>
/// One reader is still a pattern: the <c>dotnet test</c> match that selects
/// which jobs to gate. Every other reader classifies, and a classifier that
/// cannot decide exactly refuses, because a false report is loud. A detector
/// cannot use that rule. Refusing an ambiguous job would fire on every job
/// that calls a script, including the many that run no tests. Under-detection
/// drops a job, and over-detection gates one that then fails loudly. Neither
/// can credit a job as covered, which is why the rule does not reach here.
/// </para>
/// </remarks>
internal static class WorkflowCrashDumps
{
    private const string EnableKey = "DOTNET_DbgEnableMiniDump";
    private const string DumpNameKey = "DOTNET_DbgMiniDumpName";
    private const string UploadAction = "actions/upload-artifact";
    private const string UnknownMarker = "\u0002";

    /// <summary>
    /// The one dump-name spelling the gate reads: the workspace, then one plain
    /// directory segment, then a file name.
    /// </summary>
    /// <remarks>
    /// Any other spelling is refused. An absolute path, a nested directory, or
    /// an expression the gate cannot resolve all fall outside this shape.
    /// </remarks>
    private const string DumpNameShape =
        @"^\$\{\{\s*github\.workspace\s*\}\}/([A-Za-z0-9_.\-]+)/[^/\\]+$";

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
                        + " does not name a directory the gate can read"));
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
    /// Reads the directory the crash-dump file name points at. Returns
    /// <c>null</c> when crash dumps are off, or when the name has another shape.
    /// </summary>
    public static string? DumpDirectory(string yaml)
    {
        var workflow = Workflow.Parse(yaml);

        return workflow.CrashDumpsEnabled ? workflow.DumpDirectory : null;
    }

    /// <summary>
    /// Names what a job misses. Both checks are order, not presence.
    /// The create must run before the first test step.
    /// The upload must run after the last test step.
    /// </summary>
    private static List<string> Faults(Job job, Workflow workflow)
    {
        var directory = workflow.DumpDirectory!;
        var faults = new List<string>();

        // A default working directory moves the create somewhere the gate
        // cannot follow, so it is reported rather than resolved.
        if (workflow.WorkingDirectory is not null || job.WorkingDirectory is not null)
        {
            faults.Add("a default working directory is set, so the create cannot be read");
        }
        // A container option can move the working directory the same way.
        else if (job.ContainerOptions is not null)
        {
            faults.Add("a container option can move the working directory, so the create cannot be read");
        }
        else if (!job.Steps.Take(job.FirstTestStep).Any(step => Creates(step, directory)))
        {
            faults.Add("no step before the first test step runs exactly `mkdir -p " + directory + "`");
        }

        if (!job.Steps.Skip(job.LastTestStep + 1).Any(step => Uploads(step, directory)))
        {
            faults.Add("it does not upload " + directory + "/ after the last test step, on failure");
        }

        return faults;
    }

    /// <summary>
    /// A create counts when the step runs exactly the one command. That step
    /// must carry no condition and no working directory of its own.
    /// </summary>
    /// <remarks>
    /// The whole script must equal the command. Containment would count a
    /// mention inside a quoted string. Reading through quoting is resolution,
    /// and this gate does not resolve.
    /// </remarks>
    private static bool Creates(Step step, string directory) =>
        step.If is null
        && step.WorkingDirectory is null
        && step.Run is not null
        && step.Run.Trim().Equals("mkdir -p " + directory, StringComparison.Ordinal);

    /// <summary>
    /// The action must be this one, at any version. A longer name is a
    /// different action, so a prefix is not enough.
    /// </summary>
    private static bool IsTheUploadAction(string? uses) =>
        uses is not null
        && (uses.Equals(UploadAction, StringComparison.Ordinal)
            || uses.StartsWith(UploadAction + "@", StringComparison.Ordinal));

    /// <summary>
    /// An upload counts when it names the directory as a whole literal line,
    /// under a condition that survives a failure.
    /// </summary>
    private static bool Uploads(Step step, string directory) =>
        IsTheUploadAction(step.Uses)
        && RunsAfterAFailedStep(step.If)
        && step.Path is not null
        && step.Path.Split('\n')
            .Select(line => line.Trim())
            .Any(line => line.Equals(directory, StringComparison.Ordinal)
                || line.Equals(directory + "/**", StringComparison.Ordinal));

    /// <summary>
    /// The conditions the gate vouches for, each matched whole.
    /// </summary>
    /// <remarks>
    /// A condition the gate cannot classify exactly is one it cannot vouch for,
    /// so it is refused rather than read. A whitespace or bracket variant is
    /// therefore refused too. Reading an expression properly needs #833.
    /// </remarks>
    private static readonly HashSet<string> ConditionsThatSurviveAFailure = new(StringComparer.Ordinal)
    {
        "failure()",
        "always()",
        "!cancelled()",
        "${{ failure() }}",
        "${{ always() }}",
        "${{ !cancelled() }}",
    };

    /// <summary>
    /// A step with no condition is skipped once an earlier step failed, so an
    /// upload needs one the gate recognises.
    /// </summary>
    private static bool RunsAfterAFailedStep(string? condition) =>
        condition is not null && ConditionsThatSurviveAFailure.Contains(condition.Trim());

    /// <summary>
    /// A backslash continuation splits one command over two lines, so the lines
    /// join before the match. A commented-out command still counts: it adds a
    /// job to the gate, which fails loud rather than silent.
    /// </summary>
    private static bool RunsDotnetTest(string? script) =>
        script is not null && Regex.IsMatch(JoinContinuations(script), @"\bdotnet\s+test\b");

    private static string JoinContinuations(string script) =>
        Regex.Replace(script, @"\\[ \t]*\r?\n[ \t]*", " ");

    private sealed record Step(string? Uses, string? If, string? Run, string? Path, string? WorkingDirectory);

    private sealed record Job(
        string Name,
        List<Step> Steps,
        string? WorkingDirectory,
        string? ContainerOptions)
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
            var enabled = enable is not null
                && !enable.Equals("0", StringComparison.Ordinal)
                && !enable.Equals("false", StringComparison.OrdinalIgnoreCase);

            var jobs = new List<Job>();
            foreach (var (key, node) in Entries(Map(root, "jobs")))
            {
                if (node is YamlMappingNode job)
                {
                    jobs.Add(new Job(
                        key,
                        ReadSteps(job),
                        DefaultWorkingDirectory(job),
                        ContainerOptions(job)));
                }
            }

            return new Workflow(
                enabled,
                DirectoryOf(Scalar(env, DumpNameKey)),
                DefaultWorkingDirectory(root),
                jobs,
                null,
                enable is not null);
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

        /// <summary>
        /// Reads <c>container.options</c>. A docker option can move the working
        /// directory, so the gate cannot follow where the create goes.
        /// </summary>
        /// <remarks>
        /// Presence is the whole test. Reading the option text to find
        /// <c>--workdir</c> would be resolution, and this gate does not
        /// resolve. A container with no options keeps the workspace that
        /// GitHub mounts, so it stays inside the gate.
        /// </remarks>
        private static string? ContainerOptions(YamlMappingNode node) =>
            Scalar(Map(node, "container"), "options");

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
        /// The directory segment of the dump file name, or <c>null</c> when the
        /// name has any other shape.
        /// </summary>
        private static string? DirectoryOf(string? dumpName)
        {
            if (dumpName is null)
            {
                return null;
            }

            var match = Regex.Match(dumpName, DumpNameShape);
            if (!match.Success)
            {
                return null;
            }

            var directory = match.Groups[1].Value;

            return directory.Trim('.').Length == 0 ? null : directory;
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
