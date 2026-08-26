using System.Collections.Frozen;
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
/// <b>A job is credited only on keys the gate has classified.</b> Any other key
/// on the job, on one of its steps, or on its container refuses the job, and
/// the refusal names every one of them. The set is
/// <see cref="RecognizedKeys"/>, and it is narrower than the workflow schema
/// rather than a copy of it, so a key nobody has read about stops the gate
/// instead of falling through it.
/// </para>
/// <para>
/// That reaches keys, and only keys. What a value says is the separate question
/// the rules above answer, at the shapes they state: a <c>run:</c> script is
/// matched as literal text, and <c>with:</c> is read for <c>path</c> alone.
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
    /// Every key the gated jobs, their containers and their steps declare,
    /// tagged by the scope that declares it. The keys come from the committed
    /// workflows, not from this reader, so a key the reader never mentions
    /// still appears.
    /// </summary>
    /// <remarks>
    /// The completeness check over this reader's own members cannot see a key
    /// the reader never reads. No mention, no member, and so no missing row.
    /// This is the other side of that comparison, and it comes from the files.
    /// <para>
    /// Every job the gate judges is here, not only the jobs under a workflow
    /// that enables crash dumps. A job that enables them itself is judged the
    /// same way, so reading its keys at workflow scope alone would hide every
    /// key it declares.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> KeysOnGatedJobs(
        IEnumerable<(string Workflow, string Yaml)> workflows) =>
        KeysByGatedJob(workflows)
            .SelectMany(entry => entry.Keys)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// The same keys, kept per job rather than merged. A caller asking whether
    /// the reader still reads a job must ask it of that job: a union over
    /// several is non-empty while one of them is dark.
    /// </summary>
    public static IReadOnlyList<(string Job, IReadOnlyList<string> Keys)> KeysByGatedJob(
        IEnumerable<(string Workflow, string Yaml)> workflows) =>
        workflows
            .SelectMany(entry => Workflow.Parse(entry.Yaml).Jobs
                .Where(job => job.FirstTestStep >= 0)
                .Select(job => (Name(entry.Workflow, job), (IReadOnlyList<string>)SurfaceKeys(job))))
            .ToList();

    /// <summary>
    /// Every key one job declares, tagged by the surface that declares it: the
    /// job, its container, and each of its steps.
    /// </summary>
    private static List<string> SurfaceKeys(Job job) =>
        job.Keys
            .Select(key => "job:" + key)
            .Concat(job.ContainerKeys.Select(key => "container:" + key))
            .Concat(job.Steps.SelectMany(step => step.Keys.Select(key => "step:" + key)))
            .ToList();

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
    /// <remarks>
    /// The switch and the dump name are read at the scope that declares them.
    /// GitHub lets a step, a job and a workflow each set an env value, and the
    /// closest one wins. A scope this reader cannot resolve is refused. No job
    /// is credited on a setting the gate did not read.
    /// </remarks>
    private static List<string> Faults(Job job, Workflow workflow)
    {
        var faults = new List<string>();
        var testSteps = job.Steps.Where(step => RunsDotnetTest(step.Run)).ToList();

        // A key outside the proven set could do anything, including move the
        // dump. Falling through it would credit the job on what it did not read.
        var unclassified = Unclassified(job);
        if (unclassified.Count > 0)
        {
            faults.Add("it declares " + string.Join(", ", unclassified)
                + ", which the gate has never classified, so the job cannot be credited. "
                + "Read each one in WorkflowCrashDumps.RecognizedKeys, or say there why it "
                + "cannot move the dump");
            return faults;
        }

        // Every scope must be readable before any of them can be resolved.
        if (workflow.Env is null || job.Env is null || testSteps.Any(step => step.Env is null))
        {
            faults.Add("an env block cannot be read, "
                + "so the crash-dump setting cannot be resolved");
            return faults;
        }

        // A step can write a fourth scope while the job runs, and it then wins
        // over all three written here. Reading it needs a shell, not a parser.
        if (job.Steps.Take(job.LastTestStep).Any(WritesToGithubEnv))
        {
            faults.Add("a step writes to GITHUB_ENV before the tests, "
                + "so the crash-dump setting cannot be read");
            return faults;
        }

        // A dump the job never writes cannot be captured by any later step.
        // The report names the scope that decided, which is the one to edit.
        var dark = testSteps
            .Where(step => !IsEnabled(Effective(EnableKey, step, job, workflow)))
            .ToList();

        if (dark.Count > 0)
        {
            var closerThanTheWorkflow = dark.Any(step =>
                AtScope(step.Env!, EnableKey) is not null
                || AtScope(job.Env!, EnableKey) is not null);

            faults.Add(closerThanTheWorkflow
                ? "crash dumps are disabled at the job or the step, "
                    + "so a crash there writes no dump"
                : "the workflow does not enable crash dumps");
            return faults;
        }

        var directories = testSteps
            .Select(step => Workflow.DirectoryOf(Effective(DumpNameKey, step, job, workflow)))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (directories.Any(directory => directory is null))
        {
            faults.Add(DumpNameKey + " does not name a directory the gate can read");
            return faults;
        }

        // A step that continues on error keeps the job green, so `failure()`
        // is false and an upload guarded by it never runs.
        var continues = testSteps.Any(ContinuesOnError);

        // A default working directory moves the create somewhere the gate
        // cannot follow, so it is reported rather than resolved.
        if (workflow.WorkingDirectory is not null || job.WorkingDirectory is not null)
        {
            faults.Add("a default working directory is set, so the create cannot be read");
        }
        else
        {
            faults.AddRange(directories
                .Where(directory => !job.Steps.Take(job.FirstTestStep)
                    .Any(step => Creates(step, directory!)))
                .Select(directory =>
                    "no step before the first test step runs exactly `mkdir -p " + directory + "`"));
        }

        foreach (var directory in directories)
        {
            var after = job.Steps.Skip(job.LastTestStep + 1).ToList();
            if (after.Any(step => Uploads(step, directory!, continues)))
            {
                continue;
            }

            faults.Add(continues && after.Any(step => Uploads(step, directory!, false))
                ? "the test step continues on error, so the upload must run under "
                    + "`always()` or `!cancelled()`"
                : "it does not upload " + directory + "/ after the last test step, on failure");
        }

        return faults;
    }

    /// <summary>
    /// The value of an env key at the scope that wins. GitHub lets the step,
    /// the job and the workflow each set one, and the closest wins.
    /// </summary>
    private static string? Effective(string key, Step step, Job job, Workflow workflow) =>
        AtScope(step.Env!, key) ?? AtScope(job.Env!, key) ?? AtScope(workflow.Env!, key);

    /// <summary>
    /// A step that writes <c>GITHUB_ENV</c> sets a scope for every later step.
    /// That scope wins over all three the gate reads. The name is matched
    /// anywhere in the script, because any mention means the gate cannot tell.
    /// </summary>
    private static bool WritesToGithubEnv(Step step) =>
        step.Run is not null && step.Run.Contains("GITHUB_ENV", StringComparison.Ordinal);

    /// <summary>
    /// Every key the gate has classified, at the three surfaces it reads: the
    /// job, its steps, and the job's container. The value says what the gate
    /// does about that key.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A key outside this set refuses the job. The gate holds no copy of the
    /// workflow schema and needs none, because it does not have to know what an
    /// unclassified key means. It has to know it never classified it.
    /// </para>
    /// <para>
    /// A key enters by being read here, or by reaching a committed gated job
    /// and being dismissed with the reason it cannot move the dump. The
    /// container surface is the exception, and the only one: no committed job
    /// declares a container, so its three keys are dismissed on this reader's
    /// own reasoning and no file keeps them. The set is narrower than the
    /// workflow schema, and a key added there later stops the gate rather than
    /// passing through it.
    /// </para>
    /// </remarks>
    public static readonly FrozenDictionary<string, Disposition> RecognizedKeys =
        new Dictionary<string, Disposition>(StringComparer.Ordinal)
        {
            ["job:container"] = Read("a container key that can move the workspace is refused"),
            ["job:defaults"] = Read("a default working directory is refused"),
            ["job:env"] = Read("the switch and the dump name at job scope"),
            ["job:if"] = Dismissed("skips the whole job (a draft pull request, or an event "
                + "the job does not run on); a job that does not run writes no dump, so "
                + "this cannot move one"),
            ["job:permissions"] = Dismissed("grants token scopes, and moves no file"),
            ["job:runs-on"] = Dismissed(
                "picks the runner; the create is read as literal text, never run (#833)"),
            ["job:steps"] = Read("the steps are the gate's subject"),
            ["job:strategy"] = Dismissed("expands the matrix; each cell runs these same steps"),
            ["step:continue-on-error"] = Read("a step that continues on error keeps the job green"),
            ["step:env"] = Read("the dump name and the switch are read at this scope"),
            ["step:id"] = Dismissed("names the step for a later reference"),
            ["step:if"] = Read("the upload condition, and the create must carry none"),
            ["step:name"] = Dismissed("display only"),
            ["step:run"] = Read("the create command, and the `dotnet test` match"),
            ["step:timeout-minutes"] = Dismissed(
                "marks the step failed on timeout, which `failure()` covers"),
            ["step:uses"] = Read("the upload action"),
            ["step:with"] = Read("the upload path"),
            ["step:working-directory"] = Read("refused, because the create cannot be followed"),
            ["container:credentials"] = Dismissed("authenticates the image pull, and mounts nothing"),
            ["container:env"] = Dismissed(
                "sets env inside the container, and the three scopes above override it"),
            ["container:image"] = Dismissed("names the image, and mounts nothing"),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// What the gate does about one key. <c>Read</c> says this reader reads it.
    /// Otherwise the reason says why the key cannot move the dump.
    /// </summary>
    /// <remarks>
    /// The two are separate fields because they are separate facts. Carrying
    /// the category inside the reason would make a reworded sentence
    /// reclassify the key.
    /// </remarks>
    public sealed record Disposition(bool ReadByTheGate, string Reason);

    private static Disposition Read(string reason) => new(true, reason);

    private static Disposition Dismissed(string reason) => new(false, reason);

    /// <summary>
    /// Every key a gated job declares that the gate has never classified, at
    /// all three surfaces, tagged by the one that declares it.
    /// </summary>
    /// <remarks>
    /// All of them, not the first: a report that named one key at a time would
    /// send whoever reads it back for another round.
    /// </remarks>
    private static List<string> Unclassified(Job job) =>
        SurfaceKeys(job)
            .Where(key => !RecognizedKeys.ContainsKey(key))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

    private static string? AtScope(Dictionary<string, string> env, string key) =>
        env.TryGetValue(key, out var value) ? value : null;

    /// <summary>
    /// Reads the crash-dump switch. An absent key is off, because nothing
    /// turned it on. A value the gate cannot read counts as on, so the job
    /// is checked rather than dropped.
    /// </summary>
    /// <remarks>
    /// An empty value is off. The runtime reads an empty variable as unset, so
    /// a crash writes no dump. That is a different answer from a shape the
    /// reader cannot parse, and the unknown marker keeps the two apart.
    /// </remarks>
    private static bool IsEnabled(string? value) =>
        value is not null
        && value.Length > 0
        && !value.Equals("0", StringComparison.Ordinal)
        && !value.Equals("false", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads <c>continue-on-error</c> on a step. Only the literal <c>false</c>
    /// keeps the ordinary failure path, so a value the gate cannot read counts
    /// as continuing. That refuses more rather than less.
    /// </summary>
    private static bool ContinuesOnError(Step step) =>
        step.ContinueOnError is not null
        && !step.ContinueOnError.Equals("false", StringComparison.OrdinalIgnoreCase);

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
    private static bool Uploads(Step step, string directory, bool withoutAFailure) =>
        IsTheUploadAction(step.Uses)
        && (withoutAFailure ? RunsWithoutAFailure(step.If) : RunsAfterAFailedStep(step.If))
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
    /// The conditions that still run when nothing failed. A test step that
    /// continues on error keeps the job green, so only these reach the upload.
    /// </summary>
    private static readonly HashSet<string> ConditionsThatRunWithoutAFailure = new(StringComparer.Ordinal)
    {
        "always()",
        "!cancelled()",
        "${{ always() }}",
        "${{ !cancelled() }}",
    };

    /// <summary>
    /// A step with no condition is skipped once an earlier step failed, so an
    /// upload needs one the gate recognises.
    /// </summary>
    private static bool RunsAfterAFailedStep(string? condition) =>
        condition is not null && ConditionsThatSurviveAFailure.Contains(condition.Trim());

    private static bool RunsWithoutAFailure(string? condition) =>
        condition is not null && ConditionsThatRunWithoutAFailure.Contains(condition.Trim());

    /// <summary>
    /// A backslash continuation splits one command over two lines, so the lines
    /// join before the match. A commented-out command still counts: it adds a
    /// job to the gate, which fails loud rather than silent.
    /// </summary>
    private static bool RunsDotnetTest(string? script) =>
        script is not null && Regex.IsMatch(JoinContinuations(script), @"\bdotnet\s+test\b");

    private static string JoinContinuations(string script) =>
        Regex.Replace(script, @"\\[ \t]*\r?\n[ \t]*", " ");

    private sealed record Step(
        string? Uses,
        string? If,
        string? Run,
        string? Path,
        string? WorkingDirectory,
        string? ContinueOnError,
        Dictionary<string, string>? Env,
        List<string> Keys);

    private sealed record Job(
        string Name,
        List<Step> Steps,
        string? WorkingDirectory,
        List<string> ContainerKeys,
        Dictionary<string, string>? Env,
        List<string> Keys)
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
        bool NamesTheSwitch,
        Dictionary<string, string>? Env)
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
                return new Workflow(false, null, null, [], OneLine(error.Message), false, []);
            }

            var root = stream.Documents.Count > 0
                ? stream.Documents[0].RootNode as YamlMappingNode
                : null;

            if (root is null)
            {
                return new Workflow(false, null, null, [], null, false, []);
            }

            var env = EnvMap(root);
            var enable = env is not null && env.TryGetValue(EnableKey, out var value) ? value : null;

            var jobs = new List<Job>();
            foreach (var (key, node) in Entries(Map(root, "jobs")))
            {
                if (node is YamlMappingNode job)
                {
                    jobs.Add(new Job(
                        key,
                        ReadSteps(job),
                        DefaultWorkingDirectory(job),
                        ContainerKeysOf(job),
                        EnvMap(job),
                        KeysOf(job)));
                }
            }

            return new Workflow(
                IsEnabled(enable),
                DirectoryOf(env is not null && env.TryGetValue(DumpNameKey, out var name) ? name : null),
                DefaultWorkingDirectory(root),
                jobs,
                null,
                enable is not null,
                env);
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

        /// <summary>Every key a mapping declares, in file order.</summary>
        private static List<string> KeysOf(YamlMappingNode node) =>
            Entries(node).Select(entry => entry.Key).ToList();

        /// <summary>
        /// Reads the <c>env</c> mapping a node declares. An absent block gives
        /// an empty map. A value the reader cannot parse keeps the unknown
        /// marker, rather than dropping out.
        /// </summary>
        /// <remarks>
        /// A key that is present but unreadable must not look like a key that
        /// is absent. One means the gate cannot tell. The other means nothing
        /// set it, and only that one is safe to treat as a default.
        /// </remarks>
        private static Dictionary<string, string>? EnvMap(YamlMappingNode node)
        {
            if (!node.Children.TryGetValue(new YamlScalarNode("env"), out var child))
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }

            if (child is not YamlMappingNode mapping)
            {
                return null;
            }

            var env = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in Entries(mapping))
            {
                env[key] = value is YamlScalarNode { Value: not null } scalar
                    ? scalar.Value
                    : UnknownMarker;
            }

            return env;
        }

        /// <summary>Every key the job's <c>container</c> declares, in file order.</summary>
        /// <remarks>
        /// A container key outside the proven set can move the workspace mount,
        /// so the job is refused. Presence is the whole test: reading a docker
        /// option to find <c>--workdir</c>, or a volume to find the workspace,
        /// would be resolution, and this gate does not resolve.
        /// </remarks>
        private static List<string> ContainerKeysOf(YamlMappingNode node) =>
            Entries(Map(node, "container")).Select(entry => entry.Key).ToList();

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
                    Scalar(entry, "working-directory"),
                    Scalar(entry, "continue-on-error"),
                    EnvMap(entry),
                    KeysOf(entry))));
            }

            return steps;
        }

        /// <summary>
        /// The directory segment of the dump file name, or <c>null</c> when the
        /// name has any other shape.
        /// </summary>
        public static string? DirectoryOf(string? dumpName)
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
