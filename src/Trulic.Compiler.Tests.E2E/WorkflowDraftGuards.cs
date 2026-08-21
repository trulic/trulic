using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Reads the GitHub workflows and reports every pull-request workflow that can
/// still spend runner minutes it does not owe. Backs the CI gate in
/// <see cref="WorkflowDraftGuardTests"/>.
/// </summary>
/// <remarks>
/// <para>Three rules, all derived from the files.</para>
/// <list type="number">
/// <item>Every job in a pull-request workflow carries the draft guard, so a
/// draft pull request starts nothing.</item>
/// <item>Every such workflow lists <c>ready_for_review</c> among its activity
/// types, so marking a draft ready starts the run the guard deferred.</item>
/// <item>Every such workflow declares a per-ref concurrency group that cancels
/// in progress, so a superseded head stops instead of finishing.</item>
/// </list>
/// <para>
/// <b>Rules 1 and 2 are one mitigation, and either alone is worse than
/// neither.</b> The guard with the default activity types is the dangerous
/// half: <c>ready_for_review</c> is not a default, so the run the guard defers
/// is never started by anything, and a pull request reaches review with no CI
/// at all. The gate therefore refuses to accept either half on its own.
/// </para>
/// <para>
/// The guard reads <c>false</c> on a push too, and that is why the jobs stay
/// live outside pull requests. GitHub coerces both sides of <c>==</c> to a
/// number when their types differ, and casts <c>null</c> and <c>false</c> alike
/// to <c>0</c>. On a push there is no <c>pull_request</c> object, so the guard
/// compares <c>0 == 0</c> and the job runs.
/// </para>
/// <para>
/// Every expression is compared as exact literal text, against a named set of
/// spellings. A condition outside that set is refused and reported, never
/// interpreted. A gate that guessed at an expression would credit a job whose
/// guard does not hold, and a wrong credit here stops CI everywhere without
/// saying so. Reading an expression properly needs #833.
/// </para>
/// <para>
/// The detector is the one place that leans the other way. Deciding whether a
/// workflow runs on pull requests must never under-detect, because a workflow
/// the gate drops is a workflow with no gate. So an <c>on:</c> block in a shape
/// this reader cannot classify is reported rather than skipped. That is the
/// opposite lean from <see cref="WorkflowCrashDumps"/>, whose detector must
/// tolerate hidden commands; here nothing is hidden, so nothing is excused.
/// </para>
/// </remarks>
internal static class WorkflowDraftGuards
{
    /// <summary>
    /// Stands in for a value that is present and unreadable. It can never equal
    /// a real activity type, a real condition or a real group, so a shape the
    /// reader does not understand is refused rather than matched.
    /// </summary>
    private const string UnknownMarker = "\u0002";

    /// <summary>The activity type that starts the run the draft guard defers.</summary>
    private const string ReadyForReview = "ready_for_review";

    /// <summary>
    /// The triggers that fire on a pull request. Both carry
    /// <c>github.event.pull_request</c>, so both can start a run on a draft.
    /// </summary>
    /// <remarks>
    /// <c>pull_request_target</c> is here even though this repo declares none.
    /// A gate that only knows the triggers already committed is a gate that a
    /// new workflow walks past.
    /// </remarks>
    private static readonly HashSet<string> PullRequestTriggers = new(StringComparer.Ordinal)
    {
        "pull_request",
        "pull_request_target",
    };

    /// <summary>
    /// The conditions that skip a draft pull request, each matched whole.
    /// </summary>
    /// <remarks>
    /// A condition the gate cannot classify exactly is one it cannot vouch for,
    /// so it is refused rather than read. A second clause is refused too: the
    /// gate cannot tell whether <c>A &amp;&amp; B</c> still skips a draft
    /// without evaluating it, and evaluating expressions needs #833.
    /// </remarks>
    private static readonly HashSet<string> DraftGuards = new(StringComparer.Ordinal)
    {
        "github.event.pull_request.draft == false",
        "${{ github.event.pull_request.draft == false }}",
    };

    /// <summary>
    /// The one concurrency group the gate reads: this workflow, on this ref.
    /// </summary>
    /// <remarks>
    /// Narrower than per-ref shares a group across workflows, so one workflow's
    /// new head cancels another's. Wider than per-ref — a constant, or a group
    /// keyed on the run id — either cancels an unrelated branch or cancels
    /// nothing. Only this shape cancels exactly the superseded head.
    /// </remarks>
    private const string ConcurrencyGroupShape =
        @"^\$\{\{\s*github\.workflow\s*\}\}-\$\{\{\s*github\.ref\s*\}\}$";

    /// <summary>
    /// Reports one line for each fault in a pull-request workflow. An empty
    /// string means every such workflow starts nothing on a draft, resumes when
    /// the draft is marked ready, and cancels a superseded head.
    /// </summary>
    public static string UnguardedJobReport(IEnumerable<(string Workflow, string Yaml)> workflows)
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

            lines.AddRange(Faults(workflow).Select(fault => name + " " + fault));
        }

        return string.Join("\n", lines);
    }

    /// <summary>
    /// Names each job the gate checks, as <c>&lt;workflow&gt; job '&lt;name&gt;'</c>.
    /// An empty result means the gate asserts nothing, so callers must refuse it.
    /// </summary>
    public static IReadOnlyList<string> GuardedJobs(IEnumerable<(string Workflow, string Yaml)> workflows) =>
        workflows
            .SelectMany(entry => Workflow.Parse(entry.Yaml) is { Triggers.Count: > 0 } workflow
                ? workflow.Jobs.Select(job => Name(entry.Workflow, job))
                : [])
            .ToList();

    /// <summary>
    /// Reports whether the workflow fires on a pull request. Backs the
    /// per-workflow guard against a gate that quietly stops checking.
    /// A mention in a comment is not a trigger, so the parsed mapping decides.
    /// </summary>
    public static bool RunsOnPullRequests(string yaml) => Workflow.Parse(yaml).Triggers.Count > 0;

    /// <summary>
    /// Names every job the workflow declares, in file order.
    /// </summary>
    public static IReadOnlyList<string> JobNames(string yaml) =>
        Workflow.Parse(yaml).Jobs.Select(job => job.Name).ToList();

    /// <summary>
    /// Every key the pull-request triggers declare, tagged by the trigger that
    /// declares it. The keys come from the committed workflows, not from this
    /// reader, so a key the reader never mentions still appears.
    /// </summary>
    /// <remarks>
    /// The completeness check over this reader's own members cannot see a key
    /// the reader never reads. No mention, no member, and so no missing row.
    /// This is the other side of that comparison, and it comes from the files.
    /// A key that narrows when a workflow fires — <c>paths</c>, say — changes
    /// what the gate is claiming, and has to be answered rather than absorbed.
    /// </remarks>
    public static IReadOnlyList<string> KeysOnPullRequestTriggers(
        IEnumerable<(string Workflow, string Yaml)> workflows) =>
        workflows
            .SelectMany(entry => Workflow.Parse(entry.Yaml).Triggers)
            .SelectMany(trigger => trigger.Keys.Select(key => trigger.Name + ":" + key))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

    private static string Name(string workflow, Job job) => workflow + " job '" + job.Name + "'";

    /// <summary>
    /// Names what a pull-request workflow misses. A workflow with no
    /// pull-request trigger is not this gate's subject and reports nothing.
    /// </summary>
    private static List<string> Faults(Workflow workflow)
    {
        var faults = new List<string>();
        if (workflow.Triggers.Count == 0)
        {
            return faults;
        }

        faults.AddRange(workflow.Triggers.SelectMany(TriggerFaults));
        faults.AddRange(ConcurrencyFaults(workflow.Concurrency));

        // A workflow whose jobs cannot be read has no job the gate can credit.
        // Reporting that is the only honest answer, because the alternative is
        // an empty job list that passes every job-level rule vacuously.
        if (workflow.Jobs.Count == 0)
        {
            faults.Add("declares no job the gate can read, so the draft guard cannot be checked");
        }

        faults.AddRange(workflow.Jobs.SelectMany(JobFaults));

        return faults;
    }

    /// <summary>
    /// Names what a trigger misses. The activity types decide whether the run
    /// the draft guard defers is ever started.
    /// </summary>
    private static IEnumerable<string> TriggerFaults(Trigger trigger)
    {
        if (trigger.Unreadable is not null)
        {
            yield return "declares `on: " + trigger.Name + "` as " + trigger.Unreadable
                + ", so the gate cannot read its activity types";
            yield break;
        }

        if (trigger.Types is null)
        {
            yield return "declares `on: " + trigger.Name + "` with no `types`, so it keeps "
                + "GitHub's defaults (opened, synchronize, reopened) and never fires when a "
                + "draft is marked ready. Add `types: [opened, synchronize, reopened, "
                + ReadyForReview + "]`";
            yield break;
        }

        if (!trigger.Types.Contains(ReadyForReview, StringComparer.Ordinal))
        {
            yield return "lists `on: " + trigger.Name + "` types [" + string.Join(", ", trigger.Types)
                + "], and " + ReadyForReview + " is not among them, so marking a draft ready "
                + "fires nothing and the guarded jobs never run";
        }
    }

    /// <summary>
    /// Names what the concurrency block misses. Both the group and the cancel
    /// switch are read as exact text; either one wrong keeps the waste.
    /// </summary>
    private static IEnumerable<string> ConcurrencyFaults(Concurrency? concurrency)
    {
        if (concurrency is null)
        {
            yield return "declares no `concurrency` block, so a superseded head runs to "
                + "completion beside the head that replaced it";
            yield break;
        }

        if (concurrency.Group is null
            || !Regex.IsMatch(concurrency.Group, ConcurrencyGroupShape))
        {
            yield return "declares a `concurrency.group` the gate does not read, so it cannot "
                + "tell which runs it cancels. Write it exactly as "
                + "`${{ github.workflow }}-${{ github.ref }}`";
        }

        if (!IsTrue(concurrency.CancelInProgress))
        {
            yield return "does not set `concurrency.cancel-in-progress: true`, so a superseded "
                + "head queues behind its replacement instead of stopping";
        }
    }

    /// <summary>
    /// Names what a job misses. Every job in a pull-request workflow is the
    /// subject, including one that only gathers other jobs' results.
    /// </summary>
    /// <remarks>
    /// A job that only waits on others would already skip when they skip, so
    /// its own guard changes no run. It is still required, because that reason
    /// is a fact about today's <c>needs</c> graph rather than about the job,
    /// and the gate must not depend on a graph it does not read.
    /// </remarks>
    private static IEnumerable<string> JobFaults(Job job)
    {
        if (!job.IsMapping)
        {
            yield return "job '" + job.Name + "' is not a mapping, so the gate cannot read its "
                + "condition";
            yield break;
        }

        if (job.If is null)
        {
            yield return "job '" + job.Name + "' carries no draft guard, so it runs the full "
                + "matrix on a draft pull request. Add "
                + "`if: github.event.pull_request.draft == false`";
            yield break;
        }

        if (!DraftGuards.Contains(job.If.Trim()))
        {
            yield return "job '" + job.Name + "' carries a condition the gate cannot vouch for: `"
                + OneLine(job.If) + "`. The gate reads only "
                + "`github.event.pull_request.draft == false`, with or without `${{ }}`";
        }
    }

    /// <summary>
    /// Reads a switch that must be on. Only the literal <c>true</c> counts, so
    /// an expression the gate cannot evaluate is refused rather than credited.
    /// </summary>
    private static bool IsTrue(string? value) =>
        value is not null && value.Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>The first line of a message, so one fault is one report line.</summary>
    private static string OneLine(string message) =>
        Regex.Replace(message, @"\s+", " ").Trim();

    private sealed record Job(string Name, string? If, bool IsMapping);

    private sealed record Trigger(
        string Name,
        IReadOnlyList<string>? Types,
        string? Unreadable,
        List<string> Keys);

    private sealed record Concurrency(string? Group, string? CancelInProgress);

    private sealed record Workflow(
        List<Trigger> Triggers,
        Concurrency? Concurrency,
        List<Job> Jobs,
        string? Unreadable)
    {
        /// <summary>
        /// Reads a workflow with a real YAML parser. Comments, quoting, key
        /// order, flow style and block scalars are its problem.
        /// </summary>
        /// <remarks>
        /// The <c>on</c> key is read as the two-letter string it is written as.
        /// YAML 1.1 resolves a bare <c>on</c> to a boolean, and a reader that
        /// let that happen would find no trigger in any file here and pass
        /// every workflow vacuously. The representation model keeps the scalar
        /// text, and <see cref="OnBlock"/> is where that is pinned.
        /// </remarks>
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
                return new Workflow([], null, [], OneLine(error.Message));
            }

            var root = stream.Documents.Count > 0
                ? stream.Documents[0].RootNode as YamlMappingNode
                : null;

            if (root is null)
            {
                return new Workflow([], null, [], null);
            }

            return new Workflow(
                ReadTriggers(root),
                ReadConcurrency(root),
                ReadJobs(root),
                null);
        }

        /// <summary>
        /// The <c>on:</c> node, whatever shape it has. Absent gives
        /// <c>null</c>, which is a workflow that fires on nothing.
        /// </summary>
        private static YamlNode? OnBlock(YamlMappingNode root) =>
            root.Children.TryGetValue(new YamlScalarNode("on"), out var node) ? node : null;

        /// <summary>
        /// Every pull-request trigger the workflow declares. A trigger written
        /// in a shape that carries no activity types is still returned, marked
        /// unreadable or type-less, because dropping it would drop the gate.
        /// </summary>
        /// <remarks>
        /// GitHub allows three shapes for <c>on:</c>. A mapping names each
        /// trigger and can configure it. A sequence and a bare scalar name
        /// triggers and configure nothing, so both take the default activity
        /// types, which is a real answer rather than a refusal.
        /// </remarks>
        private static List<Trigger> ReadTriggers(YamlMappingNode root)
        {
            var triggers = new List<Trigger>();

            switch (OnBlock(root))
            {
                case YamlMappingNode mapping:
                    foreach (var (key, node) in Entries(mapping))
                    {
                        if (PullRequestTriggers.Contains(key))
                        {
                            triggers.Add(ReadTrigger(key, node));
                        }
                    }

                    break;

                case YamlSequenceNode sequence:
                    triggers.AddRange(sequence.Children
                        .OfType<YamlScalarNode>()
                        .Where(entry => entry.Value is not null && PullRequestTriggers.Contains(entry.Value))
                        .Select(entry => new Trigger(entry.Value!, null, null, [])));
                    break;

                case YamlScalarNode { Value: not null } scalar
                    when PullRequestTriggers.Contains(scalar.Value):
                    triggers.Add(new Trigger(scalar.Value, null, null, []));
                    break;

                default:
                    break;
            }

            return triggers;
        }

        /// <summary>
        /// Reads one trigger's configuration. A mapping gives its keys and its
        /// activity types. An empty value takes the defaults. Any other shape
        /// is refused, and named in the report.
        /// </summary>
        private static Trigger ReadTrigger(string name, YamlNode node) => node switch
        {
            YamlMappingNode mapping => new Trigger(
                name,
                ReadTypes(mapping),
                null,
                Entries(mapping).Select(entry => entry.Key).ToList()),

            // `pull_request:` with nothing under it is the default configuration.
            YamlScalarNode { Value: null or "" } => new Trigger(name, null, null, []),

            YamlScalarNode => new Trigger(name, null, "a scalar", []),
            YamlSequenceNode => new Trigger(name, null, "a sequence", []),
            _ => new Trigger(name, null, "a shape the gate does not read", []),
        };

        /// <summary>
        /// The activity types a trigger lists. <c>null</c> means the key is
        /// absent, so GitHub's defaults apply. A present key in a shape the
        /// reader cannot parse keeps the unknown marker rather than dropping
        /// out, so it can never be mistaken for the listed type.
        /// </summary>
        private static List<string>? ReadTypes(YamlMappingNode trigger)
        {
            if (!trigger.Children.TryGetValue(new YamlScalarNode("types"), out var node))
            {
                return null;
            }

            return node switch
            {
                YamlSequenceNode sequence => sequence.Children
                    .Select(entry => entry is YamlScalarNode { Value: not null } scalar
                        ? scalar.Value
                        : UnknownMarker)
                    .ToList(),
                YamlScalarNode { Value: not null } scalar => new List<string> { scalar.Value },
                _ => new List<string> { UnknownMarker },
            };
        }

        /// <summary>
        /// Reads the workflow-level <c>concurrency</c> block. A shorthand
        /// scalar sets only the group, which leaves the cancel switch off.
        /// </summary>
        private static Concurrency? ReadConcurrency(YamlMappingNode root)
        {
            if (!root.Children.TryGetValue(new YamlScalarNode("concurrency"), out var node))
            {
                return null;
            }

            return node switch
            {
                YamlMappingNode mapping => new Concurrency(
                    Scalar(mapping, "group"),
                    Scalar(mapping, "cancel-in-progress")),
                YamlScalarNode { Value: not null } scalar => new Concurrency(scalar.Value, null),
                _ => new Concurrency(UnknownMarker, null),
            };
        }

        /// <summary>
        /// Every job the workflow declares, in file order. A job whose value is
        /// not a mapping is kept and marked, never dropped.
        /// </summary>
        private static List<Job> ReadJobs(YamlMappingNode root)
        {
            var jobs = new List<Job>();
            if (!root.Children.TryGetValue(new YamlScalarNode("jobs"), out var node)
                || node is not YamlMappingNode mapping)
            {
                return jobs;
            }

            foreach (var (key, value) in Entries(mapping))
            {
                jobs.Add(value is YamlMappingNode job
                    ? new Job(key, Scalar(job, "if"), true)
                    : new Job(key, null, false));
            }

            return jobs;
        }

        /// <summary>
        /// Reads the value under a key. A scalar gives its text. Any other
        /// shape gives the unknown marker, never null.
        /// </summary>
        /// <remarks>
        /// Null means the key is absent. A present key the reader cannot parse
        /// must not look like a missing one. The gate would otherwise guess.
        /// </remarks>
        private static string? Scalar(YamlMappingNode node, string key)
        {
            if (!node.Children.TryGetValue(new YamlScalarNode(key), out var child))
            {
                return null;
            }

            return child is YamlScalarNode { Value: not null } scalar ? scalar.Value : UnknownMarker;
        }

        private static IEnumerable<(string Key, YamlNode Node)> Entries(YamlMappingNode node) =>
            node.Children
                .Where(entry => entry.Key is YamlScalarNode { Value: not null })
                .Select(entry => (((YamlScalarNode)entry.Key).Value!, entry.Value));
    }
}
